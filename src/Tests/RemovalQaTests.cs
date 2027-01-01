using System;
using System.Data.SQLite;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using Xunit;

namespace Madara.Tests
{
    /// <summary>QA: refusals, permissions, races and a cut-off save around the remove and reverse buttons (OQ-386 to OQ-393).</summary>
    public class RemovalQaTests : StaffTestBase
    {
        private static object Why => new { reason = "entered by mistake" };

        private static int Shift(Session till) => (int)till.Get("shifts/current").Body["id"];

        private static int Move(Session till, int shift, string type, long cents)
            => (int)till.Ok($"shifts/{shift}/cash-movements", new { type, amount_cents = cents, reason = "x" })["id"];

        private static Reply[] Together(params Func<Reply>[] calls)
        {
            var gate = new Barrier(calls.Length);
            return Task.WhenAll(calls.Select(call => Task.Factory.StartNew(() => { gate.SignalAndWait(); return call(); },
                TaskCreationOptions.LongRunning))).Result;
        }

        // ── OQ-388, OQ-393: a removed product can be neither sold nor seen, so it takes no new stock ──
        [Fact]
        public void A_removed_product_takes_no_goods_free_stock_or_adjustment_upwards()
        {
            var x = T.Stock(qty: 1);
            var owner = T.Login("owner", "O1");
            int supplier = (int)owner.Get("suppliers").Body["suppliers"][0]["id"];
            T.Sql($"UPDATE batches SET remaining_qty=0 WHERE id={x.Batch}");
            owner.Ok($"items/{x.Item}/deactivate");
            long grns = T.Count("SELECT COUNT(*) FROM grns");

            var grn = owner.Post("grns", new
            {
                supplier_id = supplier, invoice_no = "LATE", invoice_date = TestService.Date(0),
                invoice_gross_cents = 2000, invoice_discount_cents = 0, invoice_total_cents = 2000,
                lines = new[] { new { item_id = x.Item, batch_no = "Z1", expiry_date = TestService.Date(100), ordered_qty = 1, received_qty = 1,
                                      free_qty = 0, unit_cost_cents = 2000, selling_price_cents = 2500, wholesale_price_cents = 2500 } }
            });
            var free = owner.Post("free-stock", new
            {
                item_id = x.Item, supplier_id = supplier, batch_no = "F1", expiry_date = TestService.Date(100), qty = 3
            });
            var adjust = owner.Post("stock-adjustments", new { lines = new[] { new { batch_id = x.Batch, qty_change = 4, reason = "counted" } } });

            foreach (var refused in new[] { grn, free, adjust })
            {
                Assert.Equal(409, refused.Status);
                Assert.Equal("item_removed", refused.Code);
            }
            Assert.Equal(grns, T.Count("SELECT COUNT(*) FROM grns"));
            Assert.Equal(0, T.Count($"SELECT COALESCE(SUM(remaining_qty+damaged_qty),0) FROM batches WHERE item_id={x.Item}"));

            // brought back under its code and name, it takes stock again
            owner.Ok("items", new { code = "IT1", name = "Medicine 1" });
            owner.Ok("stock-adjustments", new { lines = new[] { new { batch_id = x.Batch, qty_change = 4, reason = "counted" } } });
            Assert.Equal(4, T.Remaining(x));
        }

        [Fact]
        public void A_count_that_finds_units_of_a_removed_product_refuses_that_line_only()
        {
            var gone = T.Stock(qty: 1);
            var kept = T.Stock(qty: 1);
            var owner = T.Login("owner", "O1");
            T.Sql($"UPDATE batches SET remaining_qty=0 WHERE id={gone.Batch}");
            owner.Ok($"items/{gone.Item}/deactivate");
            int count = (int)owner.Ok("stock-counts", new { name = "all", scope = "all" })["id"];
            foreach (var (code, batch, qty) in new[] { ("IT1", gone.Batch, 2), ("IT2", kept.Batch, 5) })
            {
                var seen = (string)owner.Get($"stock-counts/{count}/batches?q={code}").Body["batches"].Single(b => (int)b["batch_id"] == batch)["seen"];
                Assert.Equal(200, Put(owner, $"stock-counts/{count}/lines", new { lines = new[] { new { batch_id = batch, counted_qty = qty, seen } } }).Status);
            }

            var revision = (string)owner.Get($"stock-counts/{count}?review=true").Body["revision"];
            var posted = owner.Ok($"stock-counts/{count}/post", new { revision });

            Assert.Equal(gone.Batch, (int)posted["refused"].Single()["batch_id"]);
            Assert.Equal("open", (string)posted["status"]);
            Assert.Equal(0, T.Remaining(gone));
            Assert.Equal(5, T.Remaining(kept));
        }

        [Fact]
        public void Expired_and_damaged_units_count_as_stock_and_removal_changes_no_figure()
        {
            var x = T.Stock(qty: 3);
            var owner = T.Login("owner", "O1");
            T.Sql($"UPDATE batches SET expiry_date='{TestService.Date(-1)}' WHERE id={x.Batch}");

            Assert.Equal("has_stock", owner.Post($"items/{x.Item}/deactivate").Code);
            Assert.Equal(3, T.Remaining(x));
            Assert.Equal(1, T.Count($"SELECT active FROM items WHERE id={x.Item}"));
            Assert.Equal(404, owner.Post("items/999999/deactivate").Status);
        }

        [Theory]
        [InlineData("assistant")]
        [InlineData("preparer")]
        [InlineData("cashier")]
        [InlineData("pharmacist")]
        public void Staff_without_the_right_remove_and_reverse_nothing(string role)
        {
            var owner = T.Login("owner", "O1");
            var till = T.Till("C1");
            int move = Move(till, Shift(till), "paid_out", 100);
            int item = (int)owner.Ok("items", new { code = "P1", name = "Plain" })["id"];
            int person = (int)owner.Ok("customers", new { name = "Ann", consent_history = true })["id"];
            var staff = T.Login(role, "S1");

            Assert.Equal(403, staff.Post($"items/{item}/deactivate").Status);
            Assert.Equal(403, staff.Post($"customers/{person}/deactivate").Status);
            Assert.Equal(403, staff.Post($"users/{owner.UserId}/deactivate").Status);
            Assert.Equal(403, staff.Post($"cash-movements/{move}/reverse", Why).Status);
            Assert.Equal(403, staff.Get("cash-movements").Status);
            Assert.Equal(401, T.Anonymous().Post($"cash-movements/{move}/reverse", Why).Status);
            Assert.Equal(0, T.Count("SELECT COUNT(*) FROM audit_log WHERE action LIKE '%deactivate' OR action='cash_movement_reverse'"));
        }

        // ── the last owner ──
        [Fact]
        public void Two_owners_removing_each_other_at_once_leave_one_owner()
        {
            var first = T.Login("owner", "O1");
            // owner as a second role counts as an owner
            int id = (int)first.Ok("users", new { username = "boss2", display_name = "Boss Two", pin = "4321", roles = new[] { "cashier", "owner" } })["id"];
            var second = T.Login("boss2", "O2", "4321");

            var replies = Together(() => first.Post($"users/{id}/deactivate"), () => second.Post($"users/{first.UserId}/deactivate"));

            Assert.Single(replies, r => r.Status == 200);
            Assert.Equal(1, T.Count("SELECT COUNT(*) FROM users WHERE role='owner' AND active=1"));
            Assert.Equal(1, T.Count("SELECT COUNT(*) FROM audit_log WHERE action='user_deactivate'"));
        }

        // ── two counters and the last unit ──
        // What can race here is the two slips: only one holds the unit. Remove is refused in any order, because a slip does not
        // lower remaining_qty, so this checks that Remove does not disturb the race, not a race of Remove itself.
        [Fact]
        public void Two_counters_race_for_the_last_unit_while_the_owner_tries_to_remove_it()
        {
            var x = T.Stock(qty: 1);
            var owner = T.Login("owner", "O1");
            var c1 = T.Login("assistant", "A1");
            var c2 = T.Login("preparer", "A2");
            object slip = new { lines = new[] { TestService.Line(x) } };

            var replies = Together(() => c1.Post("slips", slip), () => c2.Post("slips", slip), () => owner.Post($"items/{x.Item}/deactivate"));

            Assert.Single(replies.Take(2), r => r.Status == 201 || r.Status == 200);
            Assert.Equal("has_stock", replies[2].Code);
            Assert.Equal(1, T.Count("SELECT COALESCE(SUM(qty),0) FROM stock_reservations WHERE released_at IS NULL"));
            Assert.Equal(1, T.Count($"SELECT active FROM items WHERE id={x.Item}"));
        }

        [Fact]
        public void A_customer_who_owes_from_a_real_sale_or_has_a_slip_waiting_is_kept()
        {
            var x = T.Stock(qty: 5);
            var owner = T.Login("owner", "O1");
            int id = (int)owner.Ok("customers", new { name = "Ann", consent_history = true })["id"];
            Assert.Equal(200, Put(owner, $"customers/{id}", new { credit_allowed = true, credit_limit_cents = 10000 }).Status);
            var slip = T.Login("assistant", "A1").Ok("slips", new { customer_id = id, lines = new[] { TestService.Line(x) } });

            Assert.Equal("slip_open", owner.Post($"customers/{id}/deactivate").Code);
            T.Till("C1").Ok("bills", new { slip_id = (int)slip["id"], payments = new[] { new { method = "credit", amount_cents = 2500 } } });
            Assert.Equal("balance_open", owner.Post($"customers/{id}/deactivate").Code);
            Assert.Equal(1, T.Count($"SELECT active FROM customers WHERE id={id}"));
            Assert.Equal(1, T.Count($"SELECT credit_allowed FROM customers WHERE id={id}"));
        }

        // ── money: a reversal is to the cent, once ──
        [Theory]
        [InlineData("paid_in", 1)]
        [InlineData("paid_out", 33)]
        [InlineData("expense", 1999999999)]
        public void Two_reversals_at_once_make_one_and_the_drawer_is_exact_to_the_cent(string type, long cents)
        {
            var till = T.Till("C1");
            var o1 = T.Login("owner", "O1");
            var o2 = T.Login("owner", "O2");
            int shift = Shift(till);
            int id = Move(till, shift, type, cents);

            var replies = Together(() => o1.Post($"cash-movements/{id}/reverse", Why), () => o2.Post($"cash-movements/{id}/reverse", Why));

            Assert.Single(replies, r => r.Status == 200);
            Assert.Single(replies, r => r.Code == "already_reversed");
            var close = till.Ok($"shifts/{shift}/close", new { counted_cash_cents = 0 });
            Assert.Equal(0, (long)close["expected_cash_cents"]);
            foreach (var figure in new[] { "paid_in_cents", "paid_out_cents", "expense_cents" })
                Assert.Equal(0, (long)close[figure]);
        }

        // ── a power cut during a save: the last write of each transaction fails ──
        [Fact]
        public void A_save_cut_off_part_way_leaves_nothing_behind_and_can_be_done_again()
        {
            var owner = T.Login("owner", "O1");
            var till = T.Till("C1");
            int shift = Shift(till);
            int move = Move(till, shift, "paid_out", 500);
            int item = (int)owner.Ok("items", new { code = "P1", name = "Plain" })["id"];
            int person = (int)owner.Ok("customers", new { name = "Ann", consent_history = true })["id"];
            int user = (int)owner.Ok("users", new { username = "nimal", display_name = "Nimal", pin = "4321", roles = new[] { "cashier" } })["id"];
            string[] paths = { $"items/{item}/deactivate", $"customers/{person}/deactivate", $"users/{user}/deactivate" };
            var body = new { reason = "typo", request_id = Guid.NewGuid().ToString() };
            T.Sql("CREATE TRIGGER cut BEFORE INSERT ON audit_log BEGIN SELECT RAISE(ABORT,'power cut'); END");

            foreach (var path in paths) Assert.True(owner.Post(path).Status >= 500, path);
            Assert.True(owner.Post($"cash-movements/{move}/reverse", body).Status >= 500);

            T.Sql("DROP TRIGGER cut");
            T.Restart();
            Assert.Equal(1, T.Count($"SELECT active FROM items WHERE id={item}"));
            Assert.Equal(1, T.Count($"SELECT active FROM customers WHERE id={person}"));
            Assert.Equal(1, T.Count($"SELECT active FROM users WHERE id={user}"));
            Assert.Equal(1, T.Count("SELECT COUNT(*) FROM cash_movements"));

            owner = T.Login("owner", "O1");
            foreach (var path in paths) owner.Ok(path);
            owner.Ok($"cash-movements/{move}/reverse", body);
            Assert.Equal(2, T.Count("SELECT COUNT(*) FROM cash_movements"));
        }
    }
}
