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
    /// QP-9: the medicine report now adds up undiscounted bills in the database. Its figures must equal those of
    /// reading every line, which is the oracle here (<see cref="Profit.Sold"/> and <see cref="Profit.Returned"/>).
    /// </summary>
    public sealed class MedicineReportEqualityTests : IDisposable
    {
        private const int Items = 40, Bills = 300, Days = 24;
        private readonly TestService _t = new TestService();
        public void Dispose() => _t.Dispose();

        private static string Iso(DateTime d) => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        private static string Utc(DateTime local) => local.ToUniversalTime().ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);

        private void Seed()
        {
            var random = new Random(9);
            var costs = new long[Items + 1];
            _t.Sql(c =>
            {
                using (var tx = c.BeginTransaction())
                {
                    c.Exec("INSERT INTO slips(id,slip_no,status,created_by,expires_at) VALUES(1,'S','paid',1,datetime('now'))");
                    for (int i = 1; i <= Items; i++)
                    {
                        costs[i] = 1 + random.Next(900);
                        // the last five are never sold; some of the sold ones are no longer on sale
                        c.Exec($"INSERT INTO items(id,code,name,manufacturer,active) VALUES({i},'C{i}','Med {i}','maker{i % 3}',{(i % 7 == 0 ? 0 : 1)})");
                        c.Exec($"INSERT INTO batches(id,item_id,batch_no,expiry_date,received_qty,remaining_qty,cost_cents) VALUES({i},{i},'B','{TestService.Date(300)}',1000,500,{costs[i]})");
                    }
                    int line = 0, note = 0;
                    for (int b = 1; b <= Bills; b++)
                    {
                        var lines = Enumerable.Range(0, 1 + random.Next(4))
                            .Select(_ => (Item: 1 + random.Next(Items - 5), Qty: 1 + random.Next(5), Price: 1 + random.Next(1500))).ToList();
                        long gross = lines.Sum(l => (long)l.Qty * l.Price), discount = b % 2 == 0 ? random.Next((int)Math.Min(gross, 500) + 1) : 0;
                        var paid = DateTime.Today.AddDays(-random.Next(Days)).AddSeconds(random.Next(86400));
                        string status = b % 11 == 0 ? "cancelled" : "paid";
                        c.Exec($@"INSERT INTO bills(id,bill_no,slip_id,type,status,cashier_id,gross_cents,net_cents,paid_cents,paid_at)
                                  VALUES({b},'B{b}',1,'{(b % 5 == 0 ? "wholesale" : "normal")}','{status}',{1 + b % 3},{gross},{gross - discount},{gross - discount},'{Utc(paid)}')");
                        c.Exec($"INSERT INTO bill_payments(bill_id,method,amount_cents) VALUES({b},'{(b % 4 == 0 ? "card" : "cash")}',{gross - discount})");
                        foreach (var l in lines)
                            c.Exec($"INSERT INTO bill_lines(id,bill_id,item_id,batch_id,qty,unit_price_cents,line_total_cents) VALUES({++line},{b},{l.Item},{l.Item},{l.Qty},{l.Price},{(long)l.Qty * l.Price})");
                        if (b % 9 != 0) continue;
                        var back = lines[0];
                        c.Exec($@"INSERT INTO credit_notes(id,cn_no,original_bill_id,reason,total_cents,issued_by,issued_at)
                                  VALUES({++note},'CN{note}',{b},'test',{back.Price},1,'{Utc(DateTime.Today.AddDays(-random.Next(Days)).AddHours(12))}')");
                        c.Exec($"INSERT INTO credit_note_lines(credit_note_id,item_id,batch_id,qty,unit_price_cents,return_stock) VALUES({note},{back.Item},{back.Item},1,{back.Price},{b % 2})");
                    }
                    tx.Commit();
                }
                return 0;
            });
        }

        private class Figures
        {
            public long Qty, Net, Cost, Returned;
            public readonly HashSet<long> Bills = new HashSet<long>();
        }

        [Theory]
        [InlineData("")]
        [InlineData("group=week")]
        [InlineData("group=month&sort=profit")]
        [InlineData("user_id=2")]
        [InlineData("method=card")]
        [InlineData("sale_type=wholesale&sort=net")]
        [InlineData("q=Med+1")]
        [InlineData("manufacturer=maker1&sort=name")]
        [InlineData("moving=selling")]
        [InlineData("moving=not_selling")]
        [InlineData("limit=5&offset=5")]
        [InlineData("offset=1000")]                       // an empty page
        [InlineData("q=nothing-is-called-this")]          // no medicine at all
        [InlineData("format=pivot")]
        [InlineData("format=pivot&group=week&q=Med+2")]
        public void Figures_equal_those_of_reading_every_line(string filter)
        {
            Seed();
            var query = filter.Split(new[] { '&' }, StringSplitOptions.RemoveEmptyEntries).Select(x => x.Split('='))
                              .ToDictionary(x => x[0], x => x[1].Replace('+', ' '));
            string Q(string name) => query.TryGetValue(name, out var v) ? v : "";
            DateTime from = DateTime.Today.AddDays(-15), to = DateTime.Today;
            var reply = _t.Login("owner", "O1").Get($"reports/medicines?from={Iso(from)}&to={Iso(to)}&{filter}");
            Assert.Equal(200, reply.Status);

            var p = new (string, object)[] { ("@from", Iso(from)), ("@to", Iso(to)), ("@user", Q("user_id") == "" ? 0 : int.Parse(Q("user_id"))),
                                             ("@method", Q("method")), ("@type", Q("sale_type")) };
            var (sold, back, items, last) = _t.Sql(c => (
                Profit.Sold(c, "FROM bills b CROSS JOIN bill_lines l ON l.bill_id=b.id JOIN batches t ON t.id=l.batch_id " +
                               "WHERE b.status<>'cancelled' AND " + SalesReportHandler.Filtered, p),
                Profit.Returned(c, p),
                c.Rows("SELECT id, name, manufacturer, active FROM items", r => (Id: r.Int(0), Name: r.Str(1), Maker: r.Str(2), Active: r.Int(3) == 1)),
                c.Rows(@"SELECT l.item_id, date(MAX(datetime(b.paid_at)),'localtime') FROM bill_lines l JOIN bills b ON b.id=l.bill_id
                         WHERE b.status<>'cancelled' GROUP BY 1", r => (Id: r.Int(0), Day: r.Str(1))).ToDictionary(x => x.Id, x => x.Day)));

            var figures = new Dictionary<int, Figures>();
            Figures Of(int id) => figures.TryGetValue(id, out var f) ? f : figures[id] = new Figures();
            foreach (var l in sold) { var f = Of(l.Item); f.Qty += l.Qty; f.Net += l.Net; f.Cost += l.Cost; f.Bills.Add(l.Bill); }
            foreach (var r in back) { var f = Of(r.Item); f.Returned += r.Qty; f.Net -= r.Refund; f.Cost -= r.Cost; }

            var listed = items.Where(i => i.Name.IndexOf(Q("q"), StringComparison.OrdinalIgnoreCase) >= 0)
                .Where(i => Q("manufacturer") == "" || i.Maker == Q("manufacturer"))
                .Where(i =>
                {
                    figures.TryGetValue(i.Id, out var f);
                    if (f == null && !i.Active) return false;
                    long qty = f?.Qty ?? 0;
                    return Q("moving") == "selling" ? qty > 0 : Q("moving") != "not_selling" || qty == 0 && i.Active;
                }).Select(i => i.Id).ToList();
            var ids = new HashSet<int>(listed);

            string group = Q("group");
            string Start(string day) => SalesReportHandler.BucketStart(DateTime.ParseExact(day, "yyyy-MM-dd", CultureInfo.InvariantCulture), group);
            var series = new Dictionary<(int Item, string Start), (long Qty, long Net)>();
            void Add(int item, string day, long qty, long net)
            {
                series.TryGetValue((item, Start(day)), out var s);
                series[(item, Start(day))] = (s.Qty + qty, s.Net + net);
            }
            foreach (var l in sold) Add(l.Item, l.Day, l.Qty, l.Net);
            foreach (var r in back) Add(r.Item, r.Day, 0, -r.Refund);

            var body = reply.Body;
            if (Q("format") == "pivot")
            {
                var rows = (JArray)body["rows"] ?? (JArray)body["Rows"];
                Assert.Equal(ids.OrderBy(i => i), rows.Select(r => (int)r["item_id"]).OrderBy(i => i));
                var columns = (body["Columns"] ?? body["columns"]).Select(x => (string)x).ToList();
                foreach (var row in rows)
                {
                    int id = (int)row["item_id"];
                    var expected = columns.Select(s => series.TryGetValue((id, s), out var v) ? v.Qty : 0).ToArray();
                    Assert.Equal(expected, (row["Values"] ?? row["values"]).Select(x => (long)x).ToArray());
                }
                return;
            }

            JToken Field(JToken o, string name) => o[name] ?? o[char.ToUpperInvariant(name[0]) + name.Substring(1)];
            var shown = (JArray)Field(body, "items");
            int offset = Q("offset") == "" ? 0 : int.Parse(Q("offset")), limit = Q("limit") == "" ? 500 : int.Parse(Q("limit"));
            Assert.Equal(ids.Count, (int)Field(body, "total"));
            Assert.Equal(Math.Max(0, Math.Min(limit, ids.Count - offset)), shown.Count);
            foreach (var row in shown)
            {
                int id = (int)row["item_id"];
                Assert.Contains(id, ids);
                var f = figures.TryGetValue(id, out var found) ? found : new Figures();
                Assert.Equal((id, f.Qty, f.Net, f.Cost, f.Net - f.Cost, f.Returned, f.Bills.Count),
                             (id, (long)Field(row, "qty"), (long)row["net_cents"], (long)row["cost_cents"], (long)row["profit_cents"],
                              (long)row["returned_qty"], (int)Field(row, "bills")));
                Assert.Equal(last.TryGetValue(id, out var day) ? day : null, (string)row["last_sold"]);
            }

            var totals = Field(body, "totals");
            var all = figures.Where(x => ids.Contains(x.Key)).Select(x => x.Value).ToList();
            Assert.Equal((all.Sum(f => f.Qty), all.Sum(f => f.Net), all.Sum(f => f.Cost), all.Sum(f => f.Net - f.Cost), all.Sum(f => f.Returned)),
                         ((long)Field(totals, "qty"), (long)totals["net_cents"], (long)totals["cost_cents"], (long)totals["profit_cents"], (long)totals["returned_qty"]));
            Assert.Equal(sold.Where(l => ids.Contains(l.Item)).Select(l => l.Bill).Distinct().Count(), (int)Field(totals, "bills"));
            foreach (var bucket in (JArray)Field(body, "series"))
            {
                string start = (string)Field(bucket, "start");
                var values = series.Where(x => x.Key.Start == start && ids.Contains(x.Key.Item)).Select(x => x.Value).ToList();
                Assert.Equal((start, values.Sum(v => v.Qty), values.Sum(v => v.Net)),
                             (start, (long)Field(bucket, "qty"), (long)bucket["net_cents"]));
            }
        }
    }
}
