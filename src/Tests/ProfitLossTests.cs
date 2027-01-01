using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using Madara.Service;
using Newtonsoft.Json.Linq;
using Xunit;
using static Madara.Tests.TestService;

namespace Madara.Tests
{
    /// <summary>US-25: the statement reconciles with the bills, returns and received costs it is made from.</summary>
    public sealed class ProfitLossTests : IDisposable
    {
        private readonly TestService _t = new TestService();
        public void Dispose() => _t.Dispose();

        private JObject Get(string path)
        {
            var r = _t.Login("owner").Get(path);
            Assert.True(r.Status == 200, r.Status + " " + r.Body);
            return r.Body;
        }

        private JObject Sell(Session till, long discount, params object[] lines)
        {
            var slip = _t.Login("assistant", "A1").Ok("slips", new { lines });
            long due = lines.Sum(l => { var j = JObject.FromObject(l); return (long)j["qty"] * (long)j["unit_price_cents"]; }) - discount;
            return till.Ok("bills", new
            {
                slip_id = (int)slip["id"], type = "retail",
                discount_type = discount > 0 ? "fixed" : null, discount_value = discount, discount_reason = discount > 0 ? "test" : null,
                override_username = discount > 0 ? "owner" : null, override_pin = discount > 0 ? Pins["owner"] : null,
                payments = new[] { new { method = "cash", amount_cents = due } }
            });
        }

        // what the database itself says, worked out without the report's code
        private const string Live = "FROM bills b WHERE b.status<>'cancelled'";
        private const string Returns = "FROM credit_notes c LEFT JOIN bills b ON b.id=c.original_bill_id WHERE c.status<>'cancelled' AND COALESCE(b.status,'')<>'cancelled'";

        private void Reconciles(JObject p, long sales, long cost)
        {
            Assert.Equal(sales, (long)p["total_sales_cents"]);
            Assert.Equal((long)p["total_sales_cents"] - (long)p["returns_cents"], (long)p["net_sales_cents"]);
            Assert.Equal(cost, (long)p["cost_cents"]);
            Assert.Equal((long)p["net_sales_cents"] - ((long)p["cost_cents"] - (long)p["returned_cost_cents"]), (long)p["gross_profit_cents"]);
            Assert.Equal(p["expenses"].Sum(e => (long)e["amount_cents"]), (long)p["expenses_cents"]);
            Assert.Equal((long)p["gross_profit_cents"] - (long)p["expenses_cents"], (long)p["net_profit_cents"]);
        }

        [Fact]
        public void The_statement_matches_the_bills_returns_received_costs_and_drawer_expenses()
        {
            var a = _t.Stock(qty: 10, price: 2500, cost: 2000);
            var b = _t.Stock(qty: 10, price: 3333, cost: 1500);
            var till = _t.Till("C1");
            var first = Sell(till, 100, Line(a, 3), Line(b, 2, 3333));
            var cancelled = Sell(till, 0, Line(a, 2));
            _t.Login("owner").Ok($"bills/{cancelled["id"]}/cancel", new { reason = "mistake", return_to_stock = true });
            foreach (var (s, price, restock) in new[] { (a, 2500L, true), (b, 3333L, false) })
                till.Ok("credit-notes", new
                {
                    original_bill_id = (int)first["id"], reason = "returned",
                    lines = new[] { new { item_id = s.Item, batch_id = s.Batch, qty = 1, unit_price_cents = price, return_stock = restock } }
                });
            int shift = (int)till.Get("shifts/current").Body["id"];
            foreach (var (type, cents, reason) in new[] { ("expense", 700L, "Tea"), ("petty", 300L, "tea"), ("expense", 1000L, "Cleaning"),
                                                          ("paid_out", 5000L, "Owner took"), ("paid_in", 900L, "Change float") })
                till.Ok($"shifts/{shift}/cash-movements", new { type, amount_cents = cents, reason });

            var p = Get("reports/profit-loss");
            long sales = _t.Count("SELECT SUM(net_cents) " + Live);
            // the cost of what left the shelf, from the goods received lines: units gone x their invoice cost
            long cost = _t.Count(@"SELECT SUM((g.received_qty - x.remaining_qty) * g.unit_cost_cents)
                                   FROM batches x JOIN grn_lines g ON g.grn_id=x.grn_id AND g.item_id=x.item_id")
                        + 2000;       // the unit returned to stock is still in the cost of sales, and comes off below
            Assert.Equal(3 * 2000 + 2 * 1500, cost);
            Reconciles(p, sales, cost);
            Assert.Equal(_t.Count("SELECT SUM(c.total_cents) " + Returns), (long)p["returns_cents"]);
            Assert.Equal(2000, (long)p["returned_cost_cents"]);
            Assert.Equal("Cleaning:1000,Tea:1000", string.Join(",", p["expenses"].Select(e => $"{e["reason"]}:{e["amount_cents"]}")), ignoreCase: true);
            var profit = Get("reports/sales")["totals"]["profit"];
            Assert.Equal((long)profit["profit_cents"], (long)p["gross_profit_cents"]);
            Assert.Equal((long)profit["sales_cents"], (long)p["net_sales_cents"]);
        }

        [Fact]
        public void A_cash_refund_is_not_counted_again_as_an_expense()
        {
            var a = _t.Stock(qty: 10);
            var till = _t.Till("C1");
            var bill = Sell(till, 0, Line(a, 2));
            var note = till.Ok("credit-notes", new
            {
                original_bill_id = (int)bill["id"], reason = "returned",
                lines = new[] { new { item_id = a.Item, batch_id = a.Batch, qty = 1, unit_price_cents = 2500, return_stock = true } }
            });
            till.Ok($"credit-notes/{note["id"]}/refunds", new { amount_cents = 2500, request_id = Guid.NewGuid() });
            var p = Get("reports/profit-loss");
            Assert.Equal(2500, (long)p["returns_cents"]);
            Assert.Equal(0, (long)p["expenses_cents"]);
        }

        [Fact]
        public void Only_the_owner_reads_it_and_bad_dates_are_refused()
        {
            foreach (var role in new[] { "cashier", "pharmacist", "assistant", "preparer" })
            {
                var r = _t.Login(role, "X1").Get("reports/profit-loss");
                Assert.Equal(403, r.Status);
                Assert.DoesNotContain("profit", r.Body.ToString());
            }
            var owner = _t.Login("owner");
            Assert.Equal(400, owner.Get("reports/profit-loss?from=yesterday").Status);
            Assert.Equal(400, owner.Get($"reports/profit-loss?from={Date(0)}&to={Date(-1)}").Status);
            var empty = Get($"reports/profit-loss?from={Date(-30)}&to={Date(-30)}");
            Reconciles(empty, 0, 0);
            Assert.Equal(0, (long)empty["net_profit_cents"]);
        }

        [Fact]
        public void On_90_days_of_sample_data_it_matches_the_profit_report_and_the_database()
        {
            string dir = Path.Combine(_t.DataDir, "demo");
            _t.Stop();                              // the service keeps one database at a time
            DemoData.Seed(dir, 90);
            var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            string url = $"http://localhost:{((IPEndPoint)listener.LocalEndpoint).Port}";
            listener.Stop();
            using (var host = new ServiceHost())
            {
                host.Start(dir, url + "/", workers: false);
                var owner = new Session(url, "T1");
                owner.Token = (string)owner.Ok("auth/login", new { username = "owner", pin = "1111", station = "T1" })["token"];
                string range = $"?from={Date(-89)}&to={Date(0)}";
                var watch = System.Diagnostics.Stopwatch.StartNew();
                var p = (JObject)owner.Get("reports/profit-loss" + range).Body;
                Assert.InRange(watch.ElapsedMilliseconds, 0, 1000);
                long sales, cost;
                using (var conn = Db.Open())
                {
                    sales = conn.Long("SELECT COALESCE(SUM(net_cents),0) " + Live);
                    cost = conn.Long("SELECT SUM((l.qty-l.free_qty)*t.cost_cents) FROM bill_lines l JOIN bills b ON b.id=l.bill_id JOIN batches t ON t.id=l.batch_id WHERE b.status<>'cancelled'");
                    Assert.Equal(conn.Long("SELECT COALESCE(SUM(c.total_cents),0) " + Returns), (long)p["returns_cents"]);
                }
                Assert.True(sales > 0);
                Reconciles(p, sales, cost);
                var profit = owner.Get("reports/sales" + range).Body["totals"]["profit"];
                Assert.Equal((long)profit["profit_cents"], (long)p["gross_profit_cents"]);

                watch.Restart();
                Assert.Equal(200, owner.Get("reports/exceptions" + range).Status);
                Assert.InRange(watch.ElapsedMilliseconds, 0, 3000);
            }
        }
    }
}
