using System;
using System.Globalization;
using System.Linq;
using Newtonsoft.Json.Linq;
using Xunit;
using static Madara.Tests.TestService;

namespace Madara.Tests
{
    public sealed class ProfitTests : IDisposable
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

        /// <summary>A second batch of an item, received at another cost.</summary>
        private (int Item, int Batch) Receive(int item, long cost, long price)
        {
            var owner = _t.Login("owner", "SEED");
            var grn = owner.Ok("grns", new
            {
                supplier_id = (int)owner.Get("suppliers").Body["suppliers"][0]["id"], invoice_no = "N" + item, invoice_date = Date(0),
                invoice_gross_cents = 10 * cost, invoice_discount_cents = 0, invoice_total_cents = 10 * cost,
                lines = new[] { new { item_id = item, batch_no = "SECOND", expiry_date = Date(400), ordered_qty = 10, received_qty = 10,
                                      free_qty = 0, unit_cost_cents = cost, selling_price_cents = price, wholesale_price_cents = price } }
            });
            owner.Ok($"grns/{grn["id"]}/confirm");
            return (item, (int)_t.Count($"SELECT id FROM batches WHERE item_id={item} AND batch_no='SECOND'"));
        }

        private void Refund(JObject bill, (int Item, int Batch) s, long price, bool restock)
            => _t.Login("cashier", "C1").Ok("credit-notes", new
            {
                original_bill_id = (int)bill["id"], reason = "returned",
                lines = new[] { new { item_id = s.Item, batch_id = s.Batch, qty = 1, unit_price_cents = price, return_stock = restock } }
            });

        private static string Figures(JToken p)
            => $"{p["sales_cents"]}/{p["cost_cents"]}/{p["profit_cents"]}/{(string)p["margin_bps"] ?? "-"}";

        private static string Row(JToken r) => $"{r["code"]}:{r["net_cents"]}/{r["cost_cents"]}/{r["profit_cents"]}/{(string)r["margin_bps"]}";

        private void Backdate(JObject bill, int days)
            => _t.Sql($"UPDATE bills SET paid_at=datetime('now','-{days} days') WHERE id={bill["id"]}");

        [Fact]
        public void Profit_with_mixed_batch_costs_discount_remainder_returns_and_cancellation()
        {
            var first = _t.Stock(qty: 10, price: 2500, cost: 2000);
            var b = _t.Stock(qty: 10, price: 3333, cost: 1500);
            var second = Receive(first.Item, cost: 1000, price: 2500);
            var till = _t.Till("C1");

            // gross 8333, discount 100: shares 30, 30 and 39 rounded down, the odd cent on the largest line
            var bill = Sell(till, 100, Line(first), Line(second), Line(b, 1, 3333));
            Backdate(bill, 10);
            var cancelled = Sell(till, 0, Line(first, 2));
            _t.Login("owner").Ok($"bills/{cancelled["id"]}/cancel", new { reason = "mistake", return_to_stock = true });

            string then = $"?from={Date(-10)}&to={Date(-10)}", all = $"?from={Date(-10)}&to={Date(0)}";
            var report = Get("reports/sales" + then);
            Assert.Equal("8233/4500/3733/4534", Figures(report["totals"]["profit"]));
            Assert.Equal(8233, (long)report["totals"]["net_cents"]);
            Assert.Equal("8233/4500/3733/4534", Figures(report["staff"][0]["profit"]));
            Assert.Equal("Medicine 1:4940/3000/1940/3927,Medicine 2:3293/1500/1793/5445",
                string.Join(",", report["top_items"].Select(i => $"{i["name"]}:{Figures(i["profit"])}")));
            Assert.Equal("Medicine 1,Medicine 2", string.Join(",", report["top_profit_items"].Select(i => (string)i["name"])));
            var medicines = Get("reports/medicines" + then + "&sort=profit");
            Assert.Equal("IT1:4940/3000/1940/3927,IT2:3293/1500/1793/5445", string.Join(",", medicines["items"].Select(Row)));
            Assert.Equal("8233/4500/3733/4534",
                $"{medicines["totals"]["net_cents"]}/{medicines["totals"]["cost_cents"]}/{medicines["totals"]["profit_cents"]}/{medicines["totals"]["margin_bps"]}");

            // returned today: one put back into stock (its cost comes back), one thrown away (it stays a cost)
            Refund(bill, b, 3333, restock: true);
            Refund(bill, first, 2500, restock: false);

            Assert.Equal("8233/4500/3733/4534", Figures(Get("reports/sales" + then)["totals"]["profit"]));
            var today = Get("reports/sales")["totals"];
            Assert.Equal("-5833/-1500/-4333/-", Figures(today["profit"]));
            var whole = Get("reports/sales" + all);
            Assert.Equal("2400/3000/-600/-2500", Figures(whole["totals"]["profit"]));
            Assert.Equal("8233/4500/3733/4534", Figures(whole["series"].First["profit"]));
            Assert.Equal("-5833/-1500/-4333/-", Figures(whole["series"].Last["profit"]));
            // net sales keep the cancelled bill, as before; profit does not
            Assert.Equal(13233, (long)whole["totals"]["net_cents"]);

            var after = Get("reports/medicines" + all + "&sort=profit");
            Assert.Equal("IT2:-40/0/-40/,IT1:2440/3000/-560/-2295", string.Join(",", after["items"].Select(Row)));
            Assert.Equal(-600, (long)after["totals"]["profit_cents"]);
            Assert.Equal(2400, after["series"].Sum(x => (long)x["net_cents"]));
        }

        [Fact]
        public void Only_the_owner_gets_cost_and_profit()
        {
            var a = _t.Stock(qty: 10);
            var bill = Sell(_t.Till("C1"), 0, Line(a));
            foreach (var role in new[] { "cashier", "pharmacist", "assistant", "preparer" })
                foreach (var path in new[] { "reports/sales", "reports/medicines", "reports/medicines?format=pivot" })
                {
                    var r = _t.Login(role, "X1").Get(path);
                    Assert.Equal(403, r.Status);
                    Assert.DoesNotContain("profit", r.Body.ToString());
                }
            var seen = _t.Login("cashier", "C1").Get($"bills/{bill["id"]}").Body.ToString();
            Assert.DoesNotContain("cost", seen);
            Assert.DoesNotContain("profit", seen);
        }

        [Fact]
        public void Sale_type_filter_splits_retail_and_wholesale()
        {
            var a = _t.Stock(qty: 20, price: 2500, cost: 2000);
            var till = _t.Till("C1");
            Sell(till, 0, Line(a, 1));
            var wholesale = Sell(till, 0, Line(a, 4));
            _t.Sql($"UPDATE bills SET type='wholesale' WHERE id={wholesale["id"]}");
            Refund(wholesale, a, 2500, restock: true);

            foreach (var (query, profit, units, returned) in new[]
                     { ("", 2000L, 5L, 1L), ("?sale_type=retail", 500L, 1L, 0L), ("?sale_type=wholesale", 1500L, 4L, 1L) })
            {
                var sales = Get("reports/sales" + query)["totals"];
                Assert.Equal(profit, (long)sales["profit"]["profit_cents"]);
                Assert.Equal(returned * 2500, (long)sales["returns_cents"]);
                var medicines = Get("reports/medicines" + query)["totals"];
                Assert.Equal(units, (long)medicines["qty"]);
                Assert.Equal(profit, (long)medicines["profit_cents"]);
                Assert.Equal(returned, (long)medicines["returned_qty"]);
            }
            Assert.Equal(400, _t.Login("owner").Get("reports/sales?sale_type=normal").Status);
            Assert.Equal(400, _t.Login("owner").Get("reports/medicines?sale_type=x").Status);
        }
    }
}
