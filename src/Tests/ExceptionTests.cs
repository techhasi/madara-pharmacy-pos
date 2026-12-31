using System;
using System.Linq;
using Newtonsoft.Json.Linq;
using Xunit;
using static Madara.Tests.TestService;

namespace Madara.Tests
{
    /// <summary>US-31: each kind of exception shows once, with who did it, and ordinary sales do not.</summary>
    public sealed class ExceptionTests : IDisposable
    {
        private readonly TestService _t = new TestService();
        public void Dispose() => _t.Dispose();

        private JArray Rows(string query = "")
        {
            var r = _t.Login("owner").Get("reports/exceptions" + query);
            Assert.True(r.Status == 200, r.Status + " " + r.Body);
            return (JArray)r.Body["rows"];
        }

        private JObject Sell(Session till, (int, int) s, long price = 2500, int qty = 1, long discount = 0)
        {
            var slip = _t.Login("assistant", "A1").Ok("slips", new { lines = new[] { Line(s, qty, price) } });
            return till.Ok("bills", new
            {
                slip_id = (int)slip["id"], type = "retail", discount_type = discount > 0 ? "fixed" : null, discount_value = discount,
                discount_reason = discount > 0 ? "regular" : null,
                override_username = discount > 0 ? "owner" : null, override_pin = discount > 0 ? Pins["owner"] : null,
                payments = Cash(price * qty - discount)
            });
        }

        [Fact]
        public void Every_kind_is_listed_and_can_be_filtered_by_type_and_user()
        {
            var good = _t.Stock(qty: 30);
            var cheap = _t.Stock(qty: 10, price: 1500, cost: 2000);
            var till = _t.Till("C1");
            var owner = _t.Login("owner");

            Sell(till, good);                                                   // nothing to report
            Assert.Empty(Rows());

            var cancelled = Sell(till, good);
            owner.Ok($"bills/{cancelled["id"]}/cancel", new { reason = "wrong item", return_to_stock = true });
            Sell(till, good, qty: 4, discount: 2000);                           // 20%, over the 5% limit
            Sell(till, cheap, price: 1500);
            // a GRN line that sells under its printed retail, and at a new price
            int supplier = (int)owner.Get("suppliers").Body["suppliers"][0]["id"];
            var grn = owner.Ok("grns", new
            {
                supplier_id = supplier, invoice_no = "MRP1", invoice_date = Date(0),
                invoice_gross_cents = 2000, invoice_discount_cents = 0, invoice_total_cents = 2000,
                lines = new[] { new { item_id = good.Item, batch_no = "NEW", expiry_date = Date(400), ordered_qty = 1, received_qty = 1, free_qty = 0,
                                      unit_cost_cents = 2000, selling_price_cents = 2700, wholesale_price_cents = 2700, retail_price_cents = 3000, retail_per_unit = true } }
            });
            owner.Ok($"grns/{grn["id"]}/confirm");
            owner.Ok("stock-adjustments", new { lines = new[] { new { batch_id = good.Batch, reason = "damaged", qty_change = -2 } } });
            _t.Login("owner", "C1").Ok("credit-notes", new
            {
                reason = "no receipt", lines = new[] { new { item_id = good.Item, batch_id = good.Batch, qty = 1, unit_price_cents = 2500, return_stock = false } }
            });
            // cash goes back only against a bill (OQ-242)
            var billed = Sell(till, good, price: 2700);            // the delivery above raised it
            var back = till.Ok("credit-notes", new
            {
                original_bill_id = (int)billed["id"], reason = "back",
                lines = new[] { new { item_id = good.Item, batch_id = good.Batch, qty = 1, unit_price_cents = 2700, return_stock = false } }
            });
            till.Ok($"credit-notes/{back["id"]}/refunds", new { amount_cents = 1000, request_id = Guid.NewGuid() });
            var slip = _t.Login("assistant", "A1").Ok("slips", new { lines = new[] { Line(good, 1, 2700) } });
            till.Ok($"slips/{slip["id"]}/cancel", new { reason = "changed mind" });
            Assert.Equal(403, _t.Login("cashier", "C1").Get("reports/sales").Status);
            for (int i = 0; i < 5; i++) _t.Anonymous("Z9").Post("auth/login", new { username = "preparer", pin = "0000", station = "Z9" });
            till.Ok($"shifts/{till.Get("shifts/current").Body["id"]}/close", new { counted_cash_cents = 1, notes = "short" });

            var rows = Rows();
            string Of(string type) => string.Join(" | ", rows.Where(r => (string)r["type"] == type)
                .Select(r => $"{(string)r["user"]} {(string)r["reference"]} {(string)r["details"]} {(string)r["amount_cents"]}"));
            foreach (var type in new[] { "cancelled_bill", "discount_override", "below_cost", "off_mrp", "price_change", "stock_adjustment",
                                         "return_without_bill", "cash_refund", "void_sale", "denied", "lockout", "cash_difference" })
                Assert.True(rows.Count(r => (string)r["type"] == type) == 1, type + " in " + rows);
            Assert.Equal($"owner {cancelled["bill_no"]} wrong item 2500", Of("cancelled_bill"));
            Assert.Contains("[approved by owner] 2000", Of("discount_override"));
            Assert.StartsWith("cashier ", Of("below_cost"));
            Assert.EndsWith("Medicine 2 500", Of("below_cost"));
            Assert.Contains("sells at 27.00, printed retail 30.00", Of("off_mrp"));
            Assert.Contains("selling 25.00 to 27.00", Of("price_change"));
            Assert.Contains("damaged, -2 units", Of("stock_adjustment"));
            Assert.EndsWith("no receipt 2500", Of("return_without_bill"));
            Assert.EndsWith(" 1000", Of("cash_refund"));
            Assert.Contains("cancelled before payment 2700", Of("void_sale"));
            Assert.Contains("GET /api/v1/reports/sales (403)", Of("denied"));
            Assert.StartsWith("preparer Z9", Of("lockout"));
            Assert.Contains("short", Of("cash_difference"));
            var times = rows.Select(r => ((string)r["at"]).Replace('T', ' ')).ToList();
            Assert.Equal(times.OrderByDescending(x => x, StringComparer.Ordinal), times);

            var one = Assert.Single(Rows("?type=lockout"));
            Assert.Equal("Login locked out", (string)one["label"]);
            var mine = Rows("?user_id=" + till.UserId);
            Assert.NotEmpty(mine);
            Assert.All(mine, r => Assert.Equal(till.UserId, (int)r["user_id"]));
            Assert.Empty(Rows($"?from={Date(-3)}&to={Date(-1)}"));
        }

        [Fact]
        public void Only_the_owner_reads_it()
        {
            foreach (var role in new[] { "cashier", "pharmacist", "assistant", "preparer" })
                Assert.Equal(403, _t.Login(role, "X1").Get("reports/exceptions").Status);
            Assert.Equal(400, _t.Login("owner").Get("reports/exceptions?type=nothing").Status);
            Assert.Equal(400, _t.Login("owner").Get("reports/exceptions?from=x").Status);
        }
    }
}
