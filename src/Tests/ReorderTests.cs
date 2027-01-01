using System;
using System.Linq;
using Newtonsoft.Json.Linq;
using Xunit;

namespace Madara.Tests
{
    public sealed class ReorderTests : IDisposable
    {
        private readonly TestService _t = new TestService();
        public void Dispose() => _t.Dispose();

        private void Sell((int Item, int Batch) s, int qty)
        {
            var till = _t.Till();
            var slip = till.Ok("slips", new { lines = new[] { TestService.Line(s, qty) } });
            till.Ok("bills", new { slip_id = (int)slip["id"], type = "retail", payments = TestService.Cash(qty * 2500) });
        }

        private JToken Row(Session s, int item)
            => s.Get("reorder-suggestions").Body["items"].FirstOrDefault(r => (int)r["item_id"] == item);

        [Fact]
        public void Need_follows_sales_minimum_maximum_stock_orders_and_packs()
        {
            var fast = _t.Stock(qty: 100);      // sells 60 in 30 days: 14 days of cover = 28
            var low = _t.Stock(qty: 3);         // no sales, minimum 20
            var capped = _t.Stock(qty: 100);    // sells 90: cover 42, maximum 30
            var quiet = _t.Stock(qty: 50);      // nothing sold, no minimum
            Sell(fast, 60);
            Sell(capped, 90);
            _t.Sql($"UPDATE items SET pack_size=10 WHERE id={fast.Item}");
            _t.Sql($"UPDATE items SET min_stock=20 WHERE id={low.Item}");
            _t.Sql($"UPDATE items SET max_stock=30, pack_size=8 WHERE id={capped.Item}");
            _t.Sql($"UPDATE batches SET remaining_qty=5 WHERE id={fast.Batch}");
            _t.Sql($"UPDATE batches SET remaining_qty=10 WHERE id={capped.Batch}");
            var owner = _t.Login("owner", "O1");

            var r = Row(owner, fast.Item);      // ceil(60*14/30)=28, less 5 = 23, in tens = 30
            Assert.Equal(60, (int)r["sold_qty"]);
            Assert.Equal(23, (int)r["need_qty"]);
            Assert.Equal(3, (int)r["packs"]);
            Assert.Equal(30, (int)r["order_qty"]);
            Assert.Equal(1, (int)r["supplier_id"]);
            Assert.Equal(60000, (long)r["amount_cents"]);
            Assert.Equal(17, (int)Row(owner, low.Item)["need_qty"]);
            r = Row(owner, capped.Item);       // 42 capped to 30, less 10 = 20, in eights = 24
            Assert.Equal(20, (int)r["need_qty"]);
            Assert.Equal(24, (int)r["order_qty"]);
            Assert.Null(Row(owner, quiet.Item));

            // what is already on order (even a draft) is not suggested again
            owner.Ok("purchase-orders", new { supplier_id = 1, lines = new[] { new { item_id = fast.Item, qty = 20 }, new { item_id = low.Item, qty = 17 } } });
            Assert.Equal(3, (int)Row(owner, fast.Item)["need_qty"]);
            Assert.Null(Row(owner, low.Item));
            owner.Ok("purchase-orders/1/cancel");
            Assert.Equal(23, (int)Row(owner, fast.Item)["need_qty"]);
        }

        [Fact]
        public void Returned_units_do_not_count_as_sold()
        {
            var a = _t.Stock(qty: 100);
            var till = _t.Till();
            var slip = till.Ok("slips", new { lines = new[] { TestService.Line(a, 10) } });
            var bill = till.Ok("bills", new { slip_id = (int)slip["id"], type = "retail", payments = TestService.Cash(25000) });
            _t.Sql($"UPDATE items SET min_stock=1 WHERE id={a.Item}");
            _t.Sql($"UPDATE batches SET remaining_qty=0 WHERE id={a.Batch}");
            var owner = _t.Login("owner", "O1");
            void Back(int qty) => till.Ok("credit-notes", new
            {
                original_bill_id = (int)bill["id"], reason = "back",
                lines = new[] { new { item_id = a.Item, batch_id = a.Batch, qty, unit_price_cents = 2500, return_stock = false } }
            });

            Back(3);
            Assert.Equal(7, (int)Row(owner, a.Item)["sold_qty"]);
            Back(7);
            Assert.Equal(0, (int)Row(owner, a.Item)["sold_qty"]);      // still listed for its minimum level
        }

        [Fact]
        public void An_item_sold_and_brought_back_in_full_is_still_non_moving()
        {
            var a = _t.Stock(qty: 10);
            var till = _t.Till();
            var slip = till.Ok("slips", new { lines = new[] { TestService.Line(a, 2) } });
            var bill = till.Ok("bills", new { slip_id = (int)slip["id"], type = "retail", payments = TestService.Cash(5000) });
            var owner = _t.Login("owner", "O1");
            void Back() => till.Ok("credit-notes", new
            {
                original_bill_id = (int)bill["id"], reason = "back",
                lines = new[] { new { item_id = a.Item, batch_id = a.Batch, qty = 1, unit_price_cents = 2500, return_stock = true } }
            });

            Back();
            Assert.Equal(0, (int)owner.Get("reports/non-moving").Body["count"]);
            Back();
            var row = Assert.Single(owner.Get("reports/non-moving").Body["items"]);
            Assert.Null((string)row["last_sold"]);
        }

        [Fact]
        public void An_old_sale_brought_back_now_takes_nothing_off_recent_sales()
        {
            var a = _t.Stock(qty: 100);
            var till = _t.Till();
            Newtonsoft.Json.Linq.JToken Bill(int qty)
                => till.Ok("bills", new { slip_id = (int)till.Ok("slips", new { lines = new[] { TestService.Line(a, qty) } })["id"],
                                          type = "retail", payments = TestService.Cash(qty * 2500) });
            var old = Bill(5);
            _t.Sql($"UPDATE bills SET paid_at=strftime('%Y-%m-%dT%H:%M:%fZ','now','-200 days') WHERE id={(int)old["id"]}");
            Bill(3);
            till.Ok("credit-notes", new
            {
                original_bill_id = (int)old["id"], reason = "back",
                lines = new[] { new { item_id = a.Item, batch_id = a.Batch, qty = 5, unit_price_cents = 2500, return_stock = false } }
            });
            _t.Sql($"UPDATE items SET min_stock=1 WHERE id={a.Item}");
            _t.Sql($"UPDATE batches SET remaining_qty=0 WHERE id={a.Batch}");
            var owner = _t.Login("owner", "O1");
            Assert.Equal(3, (int)Row(owner, a.Item)["sold_qty"]);
            _t.Sql($"UPDATE batches SET remaining_qty=4 WHERE id={a.Batch}");
            Assert.Equal(0, (int)owner.Get("reports/non-moving").Body["count"]);
        }

        [Fact]
        public void A_bill_that_comes_to_nothing_is_refused_and_saves_nothing()
        {
            var a = _t.Stock(qty: 5);
            var till = _t.Till();
            var slip = till.Ok("slips", new { lines = new[] { TestService.Line(a, 1) } });
            foreach (var payments in new[] { new object[0], TestService.Cash(100) })
            {
                var reply = till.Post("bills", new { slip_id = (int)slip["id"], discount_type = "fixed", discount_value = 2500, payments });
                Assert.Equal(409, reply.Status);
                Assert.Contains("This bill comes to Rs 0 and cannot be saved", reply.Body.ToString());
            }
            Assert.Equal(0, _t.Count("SELECT COUNT(*) FROM bills"));
            Assert.Equal(5, _t.Remaining(a));
        }

        [Fact]
        public void Cancelled_bills_old_sales_and_expired_stock_do_not_count()
        {
            var a = _t.Stock(qty: 100);
            Sell(a, 60);
            var owner = _t.Login("owner", "O1");
            _t.Sql($"UPDATE batches SET remaining_qty=5 WHERE id={a.Batch}");
            Assert.Equal(23, (int)Row(owner, a.Item)["need_qty"]);
            _t.Sql($"UPDATE batches SET expiry_date='{TestService.Date(-1)}' WHERE id={a.Batch}");
            Assert.Equal(28, (int)Row(owner, a.Item)["need_qty"]);
            _t.Sql("UPDATE bills SET paid_at=strftime('%Y-%m-%dT%H:%M:%fZ','now','-31 days')");
            Assert.Null(Row(owner, a.Item));
            _t.Sql("UPDATE bills SET paid_at=strftime('%Y-%m-%dT%H:%M:%fZ','now'), status='cancelled'");
            Assert.Null(Row(owner, a.Item));
        }

        [Fact]
        public void The_days_come_from_settings_and_preparers_see_no_cost()
        {
            var a = _t.Stock(qty: 100);
            Sell(a, 60);
            _t.Sql($"UPDATE batches SET remaining_qty=0 WHERE id={a.Batch}");
            var owner = _t.Login("owner", "O1");
            Assert.Equal(200, owner.Send("PUT", "/api/v1/settings/reorder_cover_days", new { value = "30" }).Status);
            Assert.Equal(400, owner.Send("PUT", "/api/v1/settings/reorder_sales_days", new { value = "0" }).Status);
            Assert.Equal(60, (int)Row(owner, a.Item)["need_qty"]);

            var preparer = _t.Login("preparer", "P1");
            var r = Row(preparer, a.Item);
            Assert.Equal(60, (int)r["need_qty"]);
            Assert.True(r["unit_cost_cents"] == null || r["unit_cost_cents"].Type == JTokenType.Null);
            Assert.True(r["amount_cents"] == null || r["amount_cents"].Type == JTokenType.Null);
            foreach (var role in new[] { "cashier", "assistant", "pharmacist" })
                Assert.Equal(403, _t.Login(role, "X-" + role).Get("reorder-suggestions").Status);
        }
    }
}
