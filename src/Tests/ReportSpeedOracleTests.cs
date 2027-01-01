using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Madara.Service;
using Madara.Service.Handlers;
using Newtonsoft.Json.Linq;
using Xunit;

namespace Madara.Tests
{
    /// <summary>
    /// QP-12 and QP-13: the year reports and the cheque list were made faster. Their figures must equal those worked out
    /// the old way (<see cref="OldProfit"/>) over bills with returns, free units, cancelled bills and credit notes,
    /// rows with no cost of their own, equal largest lines and days at the edges of months and years.
    /// </summary>
    public sealed class ReportSpeedOracleTests : IDisposable
    {
        private const int Items = 14;
        private readonly TestService _t = new TestService();
        public void Dispose() => _t.Dispose();

        private static string Iso(DateTime d) => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        private static string Utc(DateTime local) => local.ToUniversalTime().ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);

        private static IEnumerable<DateTime> EdgeDays()
        {
            var today = DateTime.Today;
            var month = new DateTime(today.Year, today.Month, 1);
            var year = new DateTime(today.Year, 1, 1);
            return new[] { today, month, month.AddDays(-1), month.AddMonths(-1), year, year.AddDays(-1), today.AddDays(-364), today.AddDays(-365),
                           today.AddDays(-398), today.AddDays(-399), today.AddDays(-400) }
                .Concat(Enumerable.Range(1, 40).Select(i => today.AddDays(-i * 9)));
        }

        private void Seed() => _t.Sql(c =>
        {
            var random = new Random(13);
            using (var tx = c.BeginTransaction())
            {
                c.Exec("INSERT INTO slips(id,slip_no,status,created_by,expires_at) VALUES(1,'S','paid',1,datetime('now'))");
                for (int i = 1; i <= Items; i++)
                {
                    c.Exec($"INSERT INTO items(id,code,name) VALUES({i},'C{i}','Med {i:D2}')");
                    // every third batch holds free units, which cost nothing when sold
                    c.Exec($@"INSERT INTO batches(id,item_id,batch_no,expiry_date,received_qty,remaining_qty,free_qty,cost_cents)
                              VALUES({i},{i},'B','{TestService.Date(300)}',100000,{(i % 3 == 0 ? 10 : 500)},{(i % 3 == 0 ? 8 : 0)},{50 + i * 61})");
                }
                int bill = 0, line = 0, note = 0;
                foreach (var day in EdgeDays())
                    foreach (int second in new[] { 0, 43200, 86399 })
                    {
                        bill++;
                        var lines = Enumerable.Range(0, 1 + random.Next(4))
                            .Select(_ => (Item: 1 + random.Next(Items), Qty: 1 + random.Next(4), Price: 100 + random.Next(900))).ToList();
                        if (bill % 5 == 0) lines.Add(lines[0]);                          // equal lines: which is the largest
                        long gross = lines.Sum(l => (long)l.Qty * l.Price);
                        long discount = bill % 4 == 0 ? 0 : bill % 13 == 0 ? gross : 1 + random.Next((int)gross / 2);
                        string status = bill % 11 == 0 ? "cancelled" : "paid", at = Utc(day.AddSeconds(second));
                        c.Exec($@"INSERT INTO bills(id,bill_no,slip_id,type,status,cashier_id,gross_cents,net_cents,paid_cents,paid_at)
                                  VALUES({bill},'B{bill}',1,'{(bill % 6 == 0 ? "wholesale" : "normal")}','{status}',{1 + bill % 3},{gross},{gross - discount},{gross - discount},'{at}')");
                        c.Exec($"INSERT INTO bill_payments(bill_id,method,amount_cents) VALUES({bill},'{(bill % 4 == 0 ? "card" : "cash")}',{gross - discount})");
                        foreach (var l in lines)
                            c.Exec($"INSERT INTO bill_lines(id,bill_id,item_id,batch_id,qty,unit_price_cents,line_total_cents) VALUES({++line},{bill},{l.Item},{l.Item},{l.Qty},{l.Price},{(long)l.Qty * l.Price})");
                        if (bill % 7 != 0) continue;
                        var back = lines[0];
                        c.Exec($@"INSERT INTO credit_notes(id,cn_no,original_bill_id,reason,status,total_cents,issued_by,issued_at)
                                  VALUES({++note},'CN{note}',{bill},'test','{(note % 5 == 0 ? "cancelled" : "open")}',{back.Price},1,'{Utc(day.AddHours(12))}')");
                        c.Exec($"INSERT INTO credit_note_lines(credit_note_id,item_id,batch_id,qty,unit_price_cents,return_stock) VALUES({note},{back.Item},{back.Item},1,{back.Price},{note % 2})");
                    }
                c.Exec("UPDATE bill_lines SET cost_cents=NULL WHERE id%17=0");      // as on lines sold before costs were recorded
                tx.Commit();
            }
            return 0;
        });

        private (List<Profit.Line> Sold, List<Profit.Back> Back) Old(DateTime from, DateTime to, int user = 0, string method = "", string type = "")
        {
            var p = new (string, object)[] { ("@from", Iso(from)), ("@to", Iso(to)), ("@user", user), ("@method", method), ("@type", type) };
            return _t.Sql(c => (OldProfit.Sold(c, p), Profit.Returned(c, p)));
        }

        private static string Words(Madara.Shared.ProfitFigures f) => $"{f.SalesCents}|{f.CostCents}|{f.ProfitCents}|{f.MarginBps}";
        private static string Words(JToken f) => $"{f["sales_cents"]}|{f["cost_cents"]}|{f["profit_cents"]}|{(int?)f["margin_bps"]}";
        private static JToken F(JToken o, string name) => ((JObject)o).GetValue(name, StringComparison.OrdinalIgnoreCase);

        [Theory]
        [InlineData(399, 0, "day", "")]
        [InlineData(364, 0, "week", "")]
        [InlineData(399, 0, "month", "")]
        [InlineData(30, 0, "day", "&user_id=2")]
        [InlineData(399, 0, "month", "&method=card")]
        [InlineData(399, 0, "month", "&sale_type=wholesale")]
        [InlineData(0, 0, "day", "")]
        [InlineData(365, 365, "day", "")]
        public void The_sales_report_and_profit_and_loss_equal_the_old_way(int fromBack, int toBack, string group, string filter)
        {
            Seed();
            DateTime from = DateTime.Today.AddDays(-fromBack), to = DateTime.Today.AddDays(-toBack);
            string Value(string name) => filter.StartsWith($"&{name}=") ? filter.Split('=')[1] : "";
            var (sold, back) = Old(from, to, Value("user_id") == "" ? 0 : int.Parse(Value("user_id")), Value("method"), Value("sale_type"));
            var owner = _t.Login("owner", "O1");
            var reply = owner.Get($"reports/sales?from={Iso(from)}&to={Iso(to)}&group={group}{filter}");
            Assert.Equal(200, reply.Status);
            var body = reply.Body;
            if (fromBack > 300) Assert.NotEmpty(sold);

            Assert.Equal(Words(Profit.Figures(sold, back)), Words(F(F(body, "totals"), "profit")));
            string Start(string day) => SalesReportHandler.BucketStart(DateTime.ParseExact(day, "yyyy-MM-dd", CultureInfo.InvariantCulture), group);
            foreach (var bucket in F(body, "series"))
                Assert.Equal(Words(Profit.Figures(sold.Where(l => Start(l.Day) == (string)F(bucket, "start")), back.Where(r => Start(r.Day) == (string)F(bucket, "start")))),
                             Words(F(bucket, "profit")));
            foreach (var staff in F(body, "staff"))
                Assert.Equal(Words(Profit.Figures(sold.Where(l => l.User == (int)F(staff, "user_id")), back.Where(r => r.User == (int)F(staff, "user_id")))),
                             Words(F(staff, "profit")));

            var items = sold.GroupBy(l => l.Item).Select(g => (Item: g.Key, Qty: g.Sum(l => l.Qty), Gross: g.Sum(l => l.Gross),
                                                               Profit: Profit.Figures(g, back.Where(r => r.Item == g.Key)))).ToList();
            List<string> Top(IEnumerable<(int Item, long Qty, long Gross, Madara.Shared.ProfitFigures Profit)> rows)
                => rows.Take(10).Select(i => $"{i.Item}|Med {i.Item:D2}|{i.Qty}|{i.Gross}|{Words(i.Profit)}").ToList();
            List<string> Shown(string name) => F(body, name).Select(i => $"{F(i, "item_id")}|{F(i, "name")}|{F(i, "qty")}|{F(i, "sales_cents")}|{Words(F(i, "profit"))}").ToList();
            Assert.Equal(Top(items.OrderByDescending(i => i.Profit.SalesCents).ThenByDescending(i => i.Qty).ThenBy(i => i.Item)), Shown("top_items"));
            Assert.Equal(Top(items.OrderByDescending(i => i.Profit.ProfitCents).ThenByDescending(i => i.Profit.SalesCents).ThenBy(i => i.Item)), Shown("top_profit_items"));

            // profit and loss takes the dates only
            if (filter != "") return;
            var pl = owner.Get($"reports/profit-loss?from={Iso(from)}&to={Iso(to)}").Body;
            Assert.Equal((sold.Sum(l => l.Net), back.Sum(r => r.Refund), sold.Sum(l => l.Cost), back.Sum(r => r.Cost)),
                         ((long)pl["total_sales_cents"], (long)pl["returns_cents"], (long)pl["cost_cents"], (long)pl["returned_cost_cents"]));
        }

        [Fact]
        public void Sales_below_cost_are_the_same_bills_as_the_old_way()
        {
            Seed();
            DateTime from = DateTime.Today.AddDays(-399), to = DateTime.Today;
            var (sold, _) = Old(from, to);
            var expected = sold.Where(l => l.Net < l.Cost).GroupBy(l => l.Bill)
                .Select(g => $"B{g.Key}|{g.Sum(l => l.Cost - l.Net)}|{string.Join(", ", g.Select(l => $"Med {l.Item:D2}").Distinct())}")
                .OrderBy(x => x, StringComparer.Ordinal).ToList();
            Assert.NotEmpty(expected);
            var body = _t.Login("owner", "O1").Get($"reports/exceptions?from={Iso(from)}&to={Iso(to)}").Body;
            var shown = F(body, "rows").Where(r => (string)F(r, "type") == "below_cost")
                .Select(r => $"{F(r, "reference")}|{F(r, "amount_cents")}|{F(r, "details")}").OrderBy(x => x, StringComparer.Ordinal).ToList();
            Assert.Equal(expected, shown);
        }

        /// <summary>Cheques of all three kinds of record, some of cancelled bills, with and without dates.</summary>
        private void SeedCheques()
        {
            Seed();
            _t.Sql(@"WITH RECURSIVE n(i) AS (SELECT 1 UNION ALL SELECT i+1 FROM n WHERE i<60)
                     INSERT INTO cheques(direction,source_type,source_id,cheque_no,due_date,amount_cents,status,created_by)
                     SELECT CASE WHEN i%2 THEN 'received' ELSE 'given' END, 'manual', NULL, 'H'||i,
                            CASE WHEN i%7=0 THEN NULL ELSE date('now','localtime',(i%20-10)||' days') END, 1000+i,
                            CASE i%5 WHEN 0 THEN 'cleared' WHEN 1 THEN 'deposited' WHEN 2 THEN 'cancelled' ELSE 'pending' END, 1 FROM n;
                     UPDATE bill_payments SET method='cheque', reference='Q'||bill_id WHERE bill_id%2=1;");
        }

        [Theory]
        [InlineData("")]
        [InlineData("direction=received")]
        [InlineData("direction=given&status=pending")]
        [InlineData("status=cleared")]
        [InlineData("due_days=0")]
        [InlineData("due_days=5&direction=received")]
        public void Cheque_pages_make_up_the_whole_list_and_their_totals_are_over_all_of_it(string filter)
        {
            SeedCheques();
            var owner = _t.Login("owner", "O1");
            var all = owner.Get("cheques?" + filter).Body;               // no limit: everything, as before
            var rows = all["cheques"].Select(c => c.ToString()).ToList();
            var open = all["cheques"].Where(c => ((string)c["status"] == "pending" || (string)c["status"] == "deposited") && !((bool?)c["bill_cancelled"] ?? false)).ToList();
            long received = open.Where(c => (string)c["direction"] == "received").Sum(c => (long)c["amount_cents"]);
            long given = open.Where(c => (string)c["direction"] == "given").Sum(c => (long)c["amount_cents"]);
            Assert.Equal((received, given, rows.Count), ((long)all["received_cents"], (long)all["given_cents"], (int)all["total"]));
            if (filter == "") Assert.Contains(all["cheques"], c => (bool?)c["bill_cancelled"] == true);

            var paged = new List<string>();
            for (int offset = 0; offset == 0 || offset < rows.Count; offset += 7)
            {
                var page = owner.Get($"cheques?{filter}&limit=7&offset={offset}").Body;
                Assert.Equal((received, given, rows.Count, offset), ((long)page["received_cents"], (long)page["given_cents"], (int)page["total"], (int)page["offset"]));
                Assert.InRange(page["cheques"].Count(), 0, 7);
                paged.AddRange(page["cheques"].Select(c => c.ToString()));
            }
            Assert.Equal(rows, paged);
        }

        [Fact]
        public void Open_cheques_come_before_years_of_cleared_ones_and_a_new_one_can_be_asked_for()
        {
            _t.Sql(@"WITH RECURSIVE n(i) AS (SELECT 1 UNION ALL SELECT i+1 FROM n WHERE i<600)
                     INSERT INTO cheques(direction,source_type,cheque_no,due_date,amount_cents,status,created_by)
                     SELECT 'received','manual','OLD'||i, date('2020-01-01','+'||i||' days'), 100, 'cleared', 1 FROM n;
                     INSERT INTO cheques(direction,source_type,cheque_no,due_date,amount_cents,status,created_by)
                     VALUES('received','manual','NONE',NULL,7,'pending',1), ('given','manual','DEP',date('now'),11,'deposited',1),
                           ('received','manual','NOW',date('now'),5,'pending',1);");
            var owner = _t.Login("owner", "O1");
            var first = owner.Get("cheques?limit=500").Body;
            Assert.Equal("DEP,NOW,NONE,OLD1", string.Join(",", first["cheques"].Take(4).Select(c => (string)c["cheque_no"])));
            Assert.Equal((12L, 11L, 603, 3), ((long)first["received_cents"], (long)first["given_cents"], (int)first["total"], (int)first["open"]));

            // the newest old one is last of all, so on the second page
            long last = _t.Count("SELECT id FROM cheques WHERE cheque_no='OLD600'");
            var page = owner.Get($"cheques?limit=500&show={last}").Body;
            Assert.Equal(500, (int)page["offset"]);
            Assert.Contains(page["cheques"], c => (string)c["cheque_no"] == "OLD600");
            // one the filters leave out changes nothing
            Assert.Equal(0, (int)owner.Get($"cheques?limit=500&status=pending&show={last}").Body["offset"]);
            Assert.Equal(400, owner.Get($"cheques?show={last}").Status);
        }

        [Theory]
        [InlineData("limit=0")]
        [InlineData("limit=2001")]
        [InlineData("limit=x")]
        [InlineData("limit=5&offset=-1")]
        [InlineData("offset=5")]
        public void Cheque_paging_refuses_nonsense(string query)
            => Assert.Equal(400, _t.Login("owner", "O1").Get("cheques?" + query).Status);
    }
}
