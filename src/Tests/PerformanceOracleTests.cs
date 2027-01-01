using System;
using System.Collections.Generic;
using System.Data.SQLite;
using System.Globalization;
using System.Linq;
using Madara.Service;
using Newtonsoft.Json.Linq;
using Xunit;

namespace Madara.Tests
{
    /// <summary>
    /// QP-5: the dashboard, daily summary and bills list gained paid_at bounds. The queries as they were before are
    /// kept here and run beside the endpoints. Both sides take "local day" from SQLite, so any time zone will do.
    /// </summary>
    public sealed class PerformanceOracleTests : IDisposable
    {
        private readonly TestService _t = new TestService();
        public void Dispose() => _t.Dispose();

        private static string Day(int back) => TestService.Date(-back);

        private static JToken F(JToken o, string name) => ((JObject)o).GetValue(name, StringComparison.OrdinalIgnoreCase);

        /// <summary>Bills at both ends of the days that matter: today, yesterday, week[0], the 30-day edge and beyond.</summary>
        private void Seed() => _t.Sql(c =>
        {
            c.Exec("INSERT INTO slips(id,slip_no,status,created_by,expires_at) VALUES(1,'S','paid',1,datetime('now'))");
            for (int i = 1; i <= 8; i++)
            {
                c.Exec($"INSERT INTO items(id,code,name) VALUES({i},'C{i}','Med {i}')");
                c.Exec($@"INSERT INTO batches(id,item_id,batch_no,expiry_date,received_qty,remaining_qty,free_qty,cost_cents)
                          VALUES({i},{i},'B','{TestService.Date(300)}',1000,500,{(i == 1 ? 100 : 0)},70)");
            }
            int n = 0;
            void Bill(DateTime local, int item, int qty, long price, string status = "paid")
            {
                n++;
                long gross = qty * price, discount = n % 3 == 0 ? Math.Min(gross, 7) : 0, change = n % 4;
                string at = local.ToUniversalTime().ToString(n % 2 == 0 ? "yyyy-MM-dd HH:mm:ss" : "yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);
                c.Exec($@"INSERT INTO bills(id,bill_no,slip_id,type,status,cashier_id,gross_cents,net_cents,paid_cents,change_cents,paid_at)
                          VALUES({n},'BL{n}',1,'normal','{status}',1,{gross},{gross - discount},{gross - discount + change},{change},'{at}')");
                c.Exec($"INSERT INTO bill_lines(bill_id,item_id,batch_id,qty,unit_price_cents,line_total_cents) VALUES({n},{item},{item},{qty},{price},{gross})");
                c.Exec($"INSERT INTO bill_payments(bill_id,method,amount_cents) VALUES({n},'{(n % 5 == 0 ? "card" : "cash")}',{gross - discount + change})");
            }
            var today = DateTime.Today;
            foreach (int back in new[] { 0, 1, 6, 7, 29, 30, 400 })
                foreach (var second in new[] { -1, 0, 30, 43200, 86399 })
                    Bill(today.AddDays(-back).AddSeconds(second), 1 + n % 5, 1 + n % 3, 100 + n);
            Bill(today.AddHours(12), 6, 50, 0);                          // free units: nothing charged
            Bill(today.AddHours(12), 2, 900, 10, "cancelled");
            Bill(today.AddDays(-29).AddHours(12), 7, 500, 1);            // the first day of the 30
            Bill(today.AddDays(-30).AddHours(12), 8, 800, 1);            // the day before it
            foreach (var (bill, back) in new[] { (1, 0), (8, 1), (12, 6) })     // returns
                c.Exec($@"INSERT INTO credit_notes(cn_no,original_bill_id,reason,total_cents,issued_by,issued_at)
                          VALUES('CN{bill}',{bill},'test',{40 + bill},1,'{today.AddDays(-back).AddHours(12).ToUniversalTime():yyyy-MM-dd HH:mm:ss}')");
            return 0;
        });

        private List<string> Old(string query, params (string, object)[] p) => _t.Sql(c =>
        {
            var rows = new List<string>();
            using (var cmd = c.CreateCommand())
            {
                cmd.CommandText = query;
                foreach (var (name, value) in p) cmd.Parameters.AddWithValue(name, value);
                using (var r = cmd.ExecuteReader())
                    while (r.Read())
                        rows.Add(string.Join("|", Enumerable.Range(0, r.FieldCount).Select(i => Convert.ToString(r.GetValue(i), CultureInfo.InvariantCulture))));
            }
            return rows;
        });

        private const string OldCash = @"SELECT p.method, SUM(p.amount_cents)
                 - CASE WHEN p.method='cash' THEN COALESCE((SELECT SUM(change_cents) FROM bills WHERE date(paid_at,'localtime')=@d),0) ELSE 0 END
            FROM bill_payments p JOIN bills b ON b.id=p.bill_id WHERE date(b.paid_at,'localtime')=@d GROUP BY p.method ";

        [Theory]
        [InlineData(false)]   // nothing sold at all
        [InlineData(true)]
        public void The_dashboard_equals_the_queries_without_the_bounds(bool sold)
        {
            if (sold) Seed();
            var board = _t.Login("owner", "O1").Get("reports/dashboard").Body;

            var days = Old(@"SELECT date(paid_at,'localtime'), COUNT(*), SUM(net_cents) FROM bills
                             WHERE date(paid_at,'localtime') >= @from GROUP BY 1", ("@from", Day(6)))
                       .Select(x => x.Split('|')).ToDictionary(x => x[0]);
            var expected = Enumerable.Range(0, 7).Select(i => Day(6 - i))
                .Select(d => days.TryGetValue(d, out var x) ? $"{d}|{x[1]}|{x[2]}" : $"{d}|0|0").ToList();
            Assert.Equal(expected, F(board, "week").Select(x => $"{F(x, "date")}|{F(x, "bills")}|{F(x, "net_cents")}").ToList());
            if (sold) Assert.NotEqual(Day(6) + "|0|0", expected[0]);          // week[0] really holds sales

            Assert.Equal(Old(OldCash + "ORDER BY 2 DESC", ("@d", Day(0))),
                         F(board, "methods").Select(x => $"{F(x, "name")}|{F(x, "value")}").ToList());

            var top = Old(@"SELECT i.name, SUM(l.qty) FROM bill_lines l JOIN bills b ON b.id=l.bill_id JOIN items i ON i.id=l.item_id
                            WHERE b.status<>'cancelled' AND date(b.paid_at,'localtime') >= @from
                            GROUP BY l.item_id ORDER BY 2 DESC, i.name LIMIT 5", ("@from", Day(29)));
            Assert.Equal(top, F(board, "top_items").Select(x => $"{F(x, "name")}|{F(x, "value")}").ToList());
            if (!sold) return;
            Assert.Contains(top, x => x.StartsWith("Med 7|"));
            Assert.DoesNotContain(top, x => x.StartsWith("Med 8|"));
        }

        [Theory]
        [InlineData(0)]
        [InlineData(1)]
        [InlineData(6)]
        [InlineData(29)]
        [InlineData(150)]     // an empty day
        public void The_daily_summary_equals_the_queries_without_the_bounds(int back)
        {
            Seed();
            string day = Day(back);
            var reply = _t.Login("owner", "O1").Get("reports/daily-summary?date=" + day).Body;
            var totals = Old(@"SELECT COUNT(*), COALESCE(SUM(gross_cents),0), COALESCE(SUM(gross_cents-net_cents),0), COALESCE(SUM(net_cents),0)
                               FROM bills WHERE date(paid_at,'localtime')=@d", ("@d", day)).Single();
            Assert.Equal(totals, $"{reply["bills_count"]}|{reply["gross_cents"]}|{reply["discount_cents"]}|{reply["net_cents"]}");
            Assert.Equal(Old(OldCash + "ORDER BY p.method", ("@d", day)),
                         reply["by_payment_method"].Select(x => $"{x["method"]}|{x["amount_cents"]}").ToList());
        }

        [Theory]
        [InlineData("0", "0", "")]
        [InlineData("6", "0", "")]
        [InlineData("29", "1", "paid")]
        [InlineData("400", "0", "cancelled")]
        [InlineData("200", "100", "")]              // an empty period
        [InlineData("6", "9999-12-31", "")]         // "up to the end of time" (date() has nothing after 9999)
        [InlineData("6", "9999-12-30", "")]
        [InlineData("6", "9999-12-29", "")]
        public void The_bills_list_equals_the_query_without_the_bounds(string fromBack, string toBack, string status)
        {
            Seed();
            string from = Day(int.Parse(fromBack)), to = toBack.Length > 4 ? toBack : Day(int.Parse(toBack));
            var reply = _t.Login("cashier", "C1").Get($"bills?from={from}&to={to}&status={status}").Body;
            var p = new (string, object)[] { ("@from", from), ("@to", to), ("@status", status) };
            var ids = Old(@"SELECT b.id FROM bills b JOIN users u ON u.id=b.cashier_id WHERE date(b.paid_at,'localtime') BETWEEN @from AND @to
                            AND (@status='' OR b.status=@status) ORDER BY b.id DESC LIMIT 200", p);
            Assert.Equal(ids, F(reply, "bills").Select(x => (string)F(x, "id").ToString()).ToList());
            var counts = Old("SELECT status, COUNT(*) FROM bills WHERE date(paid_at,'localtime') BETWEEN @from AND @to GROUP BY status", p);
            Assert.Equal(counts.OrderBy(x => x), ((JObject)F(reply, "counts")).Properties().Select(x => $"{x.Name}|{x.Value}").OrderBy(x => x));
            if (to.StartsWith("9999")) Assert.NotEmpty(ids);
        }
    }
}
