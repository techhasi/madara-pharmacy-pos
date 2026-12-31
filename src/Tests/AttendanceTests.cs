using System;
using System.Globalization;
using System.Linq;
using Newtonsoft.Json.Linq;
using Xunit;

namespace Madara.Tests
{
    public class AttendanceTests : StaffTestBase
    {
        private long Records(string user) => T.Count($"SELECT COUNT(*) FROM attendance a JOIN users u ON u.id=a.user_id WHERE u.username='{user}'");

        private static string Local(int daysFromToday, string time) => TestService.Date(daysFromToday) + " " + time;

        [Fact]
        public void The_first_counter_login_clocks_in_and_a_phone_does_not()
        {
            T.Sql("UPDATE settings SET value='1' WHERE key='phone_access_enabled'");   // phone stations are refused while phone access is off (WP-D)
            T.Login("assistant", "phone-7");
            Assert.Equal(0, Records("assistant"));
            var a = T.Login("assistant", "A1");
            T.Login("assistant", "A2");
            Assert.Equal(1, Records("assistant"));
            var mine = a.Get("attendance").Body;
            Assert.True((bool)mine["clocked_in"]);
            Assert.Null((string)mine["records"][0]["clock_out"]);

            a.Ok("attendance/clock-out");
            var again = a.Post("attendance/clock-out");
            Assert.Equal(409, again.Status);
            Assert.False((bool)a.Get("attendance").Body["clocked_in"]);
            T.Login("assistant", "A1");                       // back after clocking out: a second record
            Assert.Equal(2, Records("assistant"));
            Assert.Equal(2, T.Count("SELECT COUNT(*) FROM audit_log WHERE action='attendance_in' AND ip_or_station<>'phone-7'"));
            Assert.Equal(1, T.Count("SELECT COUNT(*) FROM audit_log WHERE action='attendance_out'"));
        }

        [Fact]
        public void A_record_left_open_is_flagged_and_only_the_owner_corrects_it_with_a_reason()
        {
            var cashier = T.Login("cashier", "C1");
            T.Sql($"UPDATE attendance SET work_date='{TestService.Date(-1)}', clock_in=strftime('%Y-%m-%dT%H:%M:%fZ','now','-30 hours')");
            var owner = T.Login("owner", "O1");
            string range = $"attendance?from={TestService.Date(-1)}&to={TestService.Date(0)}&user_id={cashier.UserId}";
            var open = owner.Get(range).Body["records"].Single();
            Assert.True((bool)open["flagged"]);
            Assert.Equal(0, (int)open["minutes"]);
            Assert.Equal(409, cashier.Post("attendance/clock-out").Status);      // yesterday's is not closed by today's button

            int id = (int)open["id"];
            object Fix(string from, string to, string reason = "forgot") => new { clock_in = from, clock_out = to, reason };
            Assert.Equal(403, Put(cashier, "attendance/" + id, Fix(Local(-1, "08:00"), Local(-1, "17:30"))).Status);
            Assert.Equal(400, Put(owner, "attendance/" + id, Fix(Local(-1, "08:00"), Local(-1, "17:30"), " ")).Status);
            Assert.Equal(400, Put(owner, "attendance/" + id, Fix(Local(-1, "17:00"), Local(-1, "08:00"))).Status);
            Assert.Equal(400, Put(owner, "attendance/" + id, Fix(Local(-1, "08:00"), "17:30")).Status);
            Assert.Equal(400, Put(owner, "attendance/" + id, Fix(Local(1, "08:00"), Local(1, "09:00"))).Status);
            Assert.Equal(404, Put(owner, "attendance/999", Fix(Local(-1, "08:00"), Local(-1, "17:30"))).Status);
            Assert.Equal(200, Put(owner, "attendance/" + id, Fix(Local(-1, "08:00"), Local(-1, "17:30"))).Status);

            var fixedUp = owner.Get(range).Body["records"].Single();
            Assert.False((bool)fixedUp["flagged"]);
            Assert.Equal(570, (int)fixedUp["minutes"]);
            Assert.Equal("owner", (string)fixedUp["corrected_by"]);
            Assert.Equal("forgot", (string)fixedUp["reason"]);
            Assert.Equal(1, T.Count("SELECT COUNT(*) FROM audit_log WHERE action='attendance_correct' AND old_json IS NOT NULL"));
        }

        [Fact]
        public void Hours_are_totalled_per_day_and_month_and_staff_see_only_their_own()
        {
            var cashier = T.Login("cashier", "C1");
            var assistant = T.Login("assistant", "A1");
            T.Sql("DELETE FROM attendance");
            void Worked(int user, string date, string from, string to)
                => T.Sql($"INSERT INTO attendance(user_id,work_date,clock_in,clock_out) VALUES({user},'{date}','{date}T{from}:00.000Z','{date}T{to}:00.000Z')");
            Worked(cashier.UserId, "2026-11-02", "03:00", "07:00");
            Worked(cashier.UserId, "2026-11-02", "08:00", "11:30");
            Worked(cashier.UserId, "2026-11-03", "03:00", "11:00");
            Worked(cashier.UserId, "2026-12-01", "03:00", "04:15");
            Worked(assistant.UserId, "2026-11-02", "03:00", "05:00");

            var report = cashier.Get($"attendance?from=2026-11-01&to=2026-12-31&user_id={assistant.UserId}").Body;
            Assert.All(report["records"], r => Assert.Equal(cashier.UserId, (int)r["user_id"]));
            int Minutes(string list, string period) => (int)report[list].Single(t => (string)t["period"] == period)["minutes"];
            Assert.Equal(450, Minutes("days", "2026-11-02"));
            Assert.Equal(930, Minutes("months", "2026-11"));
            Assert.Equal(75, Minutes("months", "2026-12"));
            Assert.Equal(2, (int)report["months"].Single(t => (string)t["period"] == "2026-11")["days"]);

            var all = T.Login("owner", "O1").Get("attendance?from=2026-11-02&to=2026-11-02").Body;
            Assert.Equal(3, all["records"].Count());
            Assert.Equal(400, cashier.Get("attendance?from=2026-12-31&to=2026-11-01").Status);
            Assert.Equal(400, cashier.Get("attendance?from=1/11/2026").Status);
        }
    }
}
