using System;
using System.Collections.Generic;
using System.Data.SQLite;
using System.Globalization;
using System.Linq;
using Madara.Shared;

namespace Madara.Service.Handlers
{
    /// <summary>Clock in at the counter login, clock out, corrections and hours (US-41, OQ-122).</summary>
    public static class AttendanceHandler
    {
        private const string Now = "strftime('%Y-%m-%dT%H:%M:%fZ','now')";
        private const string LocalFormat = "yyyy-MM-dd HH:mm";

        /// <summary>
        /// A counter login clocks in a person with no open record today. A phone login does not. A problem here is logged
        /// and never stops the login.
        /// </summary>
        internal static void ClockInAtLogin(SQLiteConnection conn, int userId, string station)
        {
            if ((station ?? "").StartsWith("phone-", StringComparison.OrdinalIgnoreCase)) return;
            try
            {
                Db.WithImmediate(conn, () =>
                {
                    string today = Db.Today;
                    if (conn.Long("SELECT COUNT(*) FROM attendance WHERE user_id=@u AND work_date=@d AND clock_out IS NULL", ("@u", userId), ("@d", today)) > 0) return;
                    long id = conn.Insert($"INSERT INTO attendance(user_id,work_date,clock_in,station) VALUES(@u,@d,{Now},@s)",
                        ("@u", userId), ("@d", today), ("@s", station));
                    Audit.Write(conn, userId, "attendance_in", "attendance", id, station: station);
                });
            }
            catch (Exception ex) { Logger.Error("attendance: " + ex.Message); }
        }

        // ── POST /api/v1/attendance/clock-out ────────────────────────────────
        public static object ClockOut(RequestContext rc)
        {
            var info = rc.Auth();
            using (var conn = Db.Open())
            {
                long id = 0;
                Db.WithImmediate(conn, () =>
                {
                    var open = conn.Scalar("SELECT id FROM attendance WHERE user_id=@u AND work_date=@d AND clock_out IS NULL",
                        ("@u", info.UserId), ("@d", Db.Today)) ?? throw new HttpException(409, "you are not clocked in today");
                    id = Convert.ToInt64(open);
                    conn.Exec($"UPDATE attendance SET clock_out={Now} WHERE id=@id", ("@id", id));
                    Audit.Write(conn, info.UserId, "attendance_out", "attendance", id);
                });
                return new { id };
            }
        }

        // ── PUT /api/v1/attendance/{id} ──────────────────────────────────────
        public static object Correct(RequestContext rc)
        {
            var info = rc.Auth("owner");
            int id = rc.RouteId();
            var req = rc.Required<AttendanceCorrection>();
            string reason = req.Reason?.Trim() ?? "";
            if (reason == "") throw new HttpException(400, "give a reason for the correction");

            DateTime Local(string text)
                => DateTime.TryParseExact((text ?? "").Trim(), LocalFormat, CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out var t)
                    ? t : throw new HttpException(400, "times must be yyyy-MM-dd HH:mm");

            DateTime start = Local(req.ClockIn), end = Local(req.ClockOut);
            if (end <= start) throw new HttpException(400, "clock out must be after clock in");
            if (end - start > TimeSpan.FromHours(24)) throw new HttpException(400, "one record cannot be longer than 24 hours");
            if (end > DateTime.Now.AddMinutes(1)) throw new HttpException(400, "clock out cannot be in the future");

            string Utc(DateTime t) => t.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture);
            using (var conn = Db.Open())
            {
                Db.WithImmediate(conn, () =>
                {
                    var before = conn.Rows("SELECT clock_in, clock_out, work_date FROM attendance WHERE id=@id",
                        r => new { clock_in = r.Str(0), clock_out = r.Str(1), work_date = r.Str(2) }, ("@id", id)).FirstOrDefault()
                        ?? throw new HttpException(404, "record not found");
                    string day = start.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                    conn.Exec($@"UPDATE attendance SET work_date=@d, clock_in=@i, clock_out=@o,
                                   corrected_by=@u, corrected_at={Now}, correction_reason=@r WHERE id=@id",
                        ("@d", day), ("@i", Utc(start)), ("@o", Utc(end)), ("@u", info.UserId), ("@r", reason), ("@id", id));
                    Audit.Write(conn, info.UserId, "attendance_correct", "attendance", id, before: before,
                        after: new { clock_in = Utc(start), clock_out = Utc(end), work_date = day, reason });
                });
                return new { id };
            }
        }

        // ── POST /api/v1/attendance/{id}/delete ──────────────────────────────
        /// <summary>The record goes; the audit row keeps what it said and why it was removed.</summary>
        public static object Delete(RequestContext rc)
        {
            var info = rc.Auth("owner");
            int id = rc.RouteId();
            string reason = ReversalHandler.Reason(rc);
            using (var conn = Db.Open())
            {
                Db.WithImmediate(conn, () =>
                {
                    var before = conn.Rows("SELECT user_id, work_date, clock_in, clock_out FROM attendance WHERE id=@id",
                        r => new { user_id = r.Int(0), work_date = r.Str(1), clock_in = r.Str(2), clock_out = r.Str(3) }, ("@id", id)).FirstOrDefault()
                        ?? throw new HttpException(404, "record not found");
                    conn.Exec("DELETE FROM attendance WHERE id=@id", ("@id", id));
                    Audit.Write(conn, info.UserId, "attendance_delete", "attendance", id, before: before, after: new { reason });
                });
                return new { id };
            }
        }

        // ── GET /api/v1/attendance?from=&to=&user_id= ────────────────────────
        /// <summary>Everyone sees their own records; the owner sees all.</summary>
        public static object List(RequestContext rc)
        {
            var info = rc.Auth();
            string today = Db.Today;
            string from = rc.Q("from"), to = rc.Q("to");
            if (to == "") to = today;
            if (from == "") from = to.Length >= 7 ? to.Substring(0, 7) + "-01" : to;
            if (!GrnHandler.IsDate(from) || !GrnHandler.IsDate(to)) throw new HttpException(400, "from and to must be yyyy-MM-dd");
            if (string.CompareOrdinal(from, to) > 0) throw new HttpException(400, "from is after to");
            int user = info.HasRole("owner") ? rc.QInt("user_id") : info.UserId;

            var report = new AttendanceReport { From = from, To = to };
            using (var conn = Db.Open())
            {
                report.ClockedIn = conn.Long("SELECT COUNT(*) FROM attendance WHERE user_id=@u AND work_date=@d AND clock_out IS NULL",
                    ("@u", info.UserId), ("@d", today)) > 0;
                report.Records = conn.Rows(@"
                    SELECT a.id, a.user_id, u.display_name, a.work_date, a.clock_in, a.clock_out, c.display_name, a.correction_reason
                    FROM attendance a JOIN users u ON u.id=a.user_id LEFT JOIN users c ON c.id=a.corrected_by
                    WHERE a.work_date BETWEEN @from AND @to AND (@user=0 OR a.user_id=@user)
                    ORDER BY a.work_date DESC, a.clock_in DESC, a.id DESC",
                    r => new AttendanceRecord
                    {
                        Id = r.Int(0), UserId = r.Int(1), Name = r.Str(2), WorkDate = r.Str(3), ClockIn = r.Str(4), ClockOut = r.Str(5),
                        CorrectedBy = r.Str(6), Reason = r.Str(7)
                    }, ("@from", from), ("@to", to), ("@user", user));
            }
            foreach (var a in report.Records)
            {
                a.Flagged = a.ClockOut == null && string.CompareOrdinal(a.WorkDate, today) < 0;
                a.Minutes = a.ClockOut == null ? 0 : Minutes(a.ClockIn, a.ClockOut);
            }
            report.Days = Totals(report.Records, r => r.WorkDate);
            report.Months = Totals(report.Records, r => r.WorkDate.Substring(0, 7));
            return report;
        }

        private static int Minutes(string from, string to)
        {
            DateTime At(string utc) => DateTime.Parse(utc, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal);
            return Math.Max(0, (int)(At(to) - At(from)).TotalMinutes);
        }

        private static List<AttendanceTotal> Totals(List<AttendanceRecord> records, Func<AttendanceRecord, string> period)
            => records.GroupBy(r => (r.UserId, r.Name, Period: period(r)))
                .Select(g => new AttendanceTotal
                {
                    UserId = g.Key.UserId, Name = g.Key.Name, Period = g.Key.Period,
                    Days = g.Select(r => r.WorkDate).Distinct().Count(), Minutes = g.Sum(r => r.Minutes)
                })
                .OrderByDescending(t => t.Period, StringComparer.Ordinal).ThenBy(t => t.Name).ToList();
    }
}
