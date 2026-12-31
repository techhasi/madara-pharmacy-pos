using System;
using System.Linq;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using Xunit;
using static Madara.Tests.TestService;

namespace Madara.Tests
{
    /// <summary>The damaged stock figure and supplier credit limits (owner, 2026-12-30).</summary>
    public sealed class DamagedAndCreditTests : IDisposable
    {
        private readonly TestService _t = new TestService();
        public void Dispose() => _t.Dispose();

        private static Reply Adjust(Session s, int batch, string reason = "damaged", int? change = null, int? counted = null,
                                    bool fromDamaged = false, int? expected = null)
            => s.Post("stock-adjustments", new { lines = new[] { new { batch_id = batch, reason, qty_change = change, counted_qty = counted, from_damaged = fromDamaged, expected_qty = expected } } });

        private long Damaged((int Item, int Batch) x) => _t.Count("SELECT damaged_qty FROM batches WHERE id=" + x.Batch);

        private static Reply Slip(Session s, (int Item, int Batch) x, int qty = 1)
            => s.Post("slips", new { lines = new[] { Line(x, qty) } });

        private int Supplier() => (int)_t.Count("SELECT id FROM suppliers");

        [Fact]
        public void Damaged_units_are_never_sold_or_reserved()
        {
            var x = _t.Stock(qty: 5);
            var owner = _t.Login("owner");
            var moved = Adjust(owner, x.Batch, change: -3);
            Assert.Equal(201, moved.Status);
            Assert.Equal(-3, (int)moved.Body["adjustments"][0]["qty_change"]);
            Assert.Equal(3, (int)moved.Body["adjustments"][0]["damaged_change"]);
            Assert.Equal((2, 3L), (_t.Remaining(x), Damaged(x)));

            var seller = _t.Login("assistant", "A1");
            Assert.Equal(409, Slip(seller, x, 3).Status);
            var batch = seller.Get($"items/{x.Item}/batches").Body["batches"][0];
            Assert.Equal((2, 2, 3), ((int)batch["remaining_qty"], (int)batch["available_qty"], (int)batch["damaged_qty"]));
            var row = owner.Get("items").Body["items"][0];
            Assert.Equal((2, 2, 3), ((int)row["on_hand_qty"], (int)row["available_qty"], (int)row["damaged_qty"]));

            Assert.Equal(201, Adjust(owner, x.Batch, change: -2).Status);
            Assert.Equal(409, Slip(seller, x).Status);
            Assert.Equal(1, (int)owner.Get("items?filter=out").Body["counts"]["out"]);
        }

        [Fact]
        public void Units_held_by_a_slip_cannot_be_moved_to_damaged()
        {
            var x = _t.Stock(qty: 2);
            Assert.Equal(201, Slip(_t.Login("assistant", "A1"), x, 2).Status);
            var r = Adjust(_t.Login("owner"), x.Batch, change: -1);
            Assert.Equal((409, "below_reserved"), (r.Status, r.Code));
            Assert.Equal((2, 0L), (_t.Remaining(x), Damaged(x)));
        }

        [Fact]
        public void A_sale_and_a_move_to_damaged_cannot_both_take_the_last_unit()
        {
            var owner = _t.Login("owner");
            var seller = _t.Login("assistant", "A1");
            for (int i = 0; i < 8; i++)
            {
                var x = _t.Stock(qty: 1);
                Reply sale = null, move = null;
                Parallel.Invoke(() => sale = Slip(seller, x), () => move = Adjust(owner, x.Batch, change: -1));

                Assert.True(sale.Status == 201 ^ move.Status == 201, $"sale {sale.Status} {sale.Body}, move {move.Status} {move.Body}");
                long held = _t.Count($"SELECT COALESCE(SUM(qty),0) FROM stock_reservations WHERE released_at IS NULL AND batch_id={x.Batch}");
                Assert.Equal(1, held + Damaged(x));
                Assert.Equal(1, _t.Remaining(x) + Damaged(x));
            }
        }

        [Fact]
        public void Damaged_units_are_written_off_or_returned_to_the_supplier()
        {
            var x = _t.Stock(qty: 10, cost: 200);
            var owner = _t.Login("owner");
            Assert.Equal(201, Adjust(owner, x.Batch, change: -6).Status);

            Assert.Equal(400, Adjust(owner, x.Batch, change: 1, fromDamaged: true).Status);      // only taken off
            Assert.Equal("stock_changed", Adjust(owner, x.Batch, change: -1, fromDamaged: true, expected: 4).Code);
            Assert.Equal(409, Adjust(owner, x.Batch, change: -7, fromDamaged: true).Status);
            var off = Adjust(owner, x.Batch, "expired", change: -2, fromDamaged: true, expected: 6);
            Assert.Equal(201, off.Status);
            Assert.Equal(0, (int)off.Body["adjustments"][0]["qty_change"]);
            Assert.Equal((4, 4L), (_t.Remaining(x), Damaged(x)));

            object Back(params object[] lines) => new { supplier_id = Supplier(), reason = "damaged", lines };
            object Units(int qty, bool damaged) => new { batch_id = x.Batch, qty, from_damaged = damaged };
            var tooMany = owner.Post("supplier-returns", Back(Units(1, false), Units(5, true)));
            Assert.Equal((409, "insufficient_stock"), (tooMany.Status, tooMany.Code));
            Assert.Equal((4, 4L), (_t.Remaining(x), Damaged(x)));       // all or nothing

            var note = owner.Ok("supplier-returns", Back(Units(1, false), Units(3, true)));
            Assert.Equal(800, (long)note["total_cents"]);
            Assert.True((bool)note["lines"][1]["from_damaged"]);
            Assert.Equal((3, 1L), (_t.Remaining(x), Damaged(x)));
            Assert.Equal(1, (int)owner.Get($"suppliers/{Supplier()}/batches").Body["batches"][0]["damaged"]);
        }

        [Fact]
        public void The_stock_valuation_shows_damaged_stock_apart()
        {
            var x = _t.Stock(qty: 10, cost: 200, price: 300);
            var old = _t.Stock(qty: 4, cost: 500);
            var owner = _t.Login("owner");
            Assert.Equal(201, Adjust(owner, x.Batch, change: -3).Status);
            Assert.Equal(201, Adjust(owner, old.Batch, change: -1).Status);
            _t.Sql($"UPDATE batches SET expiry_date='{Date(-1)}' WHERE id={old.Batch}");

            var report = owner.Get("reports/stock").Body;
            Assert.Equal(7 * 200, (long)report["cost_cents"]);
            Assert.Equal(7 * 300, (long)report["retail_cents"]);
            Assert.Equal(3 * 500, (long)report["expired_cost_cents"]);
            Assert.Equal(4, (long)report["damaged_qty"]);
            Assert.Equal(3 * 200 + 500, (long)report["damaged_cost_cents"]);
        }

        [Fact]
        public void Only_the_owner_sets_a_credit_limit_and_goods_are_still_received_over_it()
        {
            var x = _t.Stock(qty: 10, cost: 200);       // 2,000 cents owed
            var owner = _t.Login("owner");
            var preparer = _t.Login("preparer", "P1");
            int supplier = Supplier();
            string path = "/api/v1/suppliers/" + supplier;

            Assert.Equal(403, preparer.Send("PATCH", path, new { credit_limit_cents = 1000 }).Status);
            Assert.Equal(403, preparer.Post("suppliers", new { name = "Other", credit_limit_cents = 1000 }).Status);
            Assert.Equal(400, owner.Send("PATCH", path, new { credit_limit_cents = -1 }).Status);
            Assert.Equal(200, owner.Send("PATCH", path, new { credit_limit_cents = 1500 }).Status);
            Assert.Equal(200, preparer.Send("PATCH", path, new { phone = "081" }).Status);      // the limit stays

            var account = owner.Get("supplier-accounts").Body["suppliers"].Single(a => (int)a["id"] == supplier);
            Assert.Equal(1500, (long)account["credit_limit_cents"]);
            var credit = owner.Get($"suppliers/{supplier}/credit").Body;
            Assert.Equal((2000L, 1500L), ((long)credit["outstanding_cents"], (long)credit["credit_limit_cents"]));
            Assert.Equal(_t.Count("SELECT MAX(id) FROM grns"), (long)credit["last_grn_no"]);
            Assert.Equal(403, _t.Login("cashier", "C1").Get($"suppliers/{supplier}/credit").Status);

            _t.Stock(qty: 1, cost: 200);        // a warning on the screen only
            Assert.Equal(2200, (long)owner.Get($"suppliers/{supplier}/credit").Body["outstanding_cents"]);
        }

        [Theory]
        [InlineData(8)] [InlineData(9)]
        public void A_database_without_these_columns_is_upgraded(int from)
        {
            var x = _t.Stock(qty: 5);
            foreach (var column in new[] { "suppliers.credit_limit_cents", "batches.damaged_qty", "stock_adjustments.damaged_change",
                                           "supplier_return_lines.from_damaged" })
                _t.Sql($"ALTER TABLE {column.Split('.')[0]} DROP COLUMN {column.Split('.')[1]}");
            _t.Sql("PRAGMA user_version = " + from);
            _t.Restart();
            Assert.Equal(TestService.LatestSchema, _t.Count("PRAGMA user_version"));
            Assert.Equal(201, Adjust(_t.Login("owner"), x.Batch, change: -2).Status);
            _t.Sql("PRAGMA user_version = " + from);        // running it again does no harm
            _t.Restart();
            Assert.Equal(2, Damaged(x));
        }
    }
}
