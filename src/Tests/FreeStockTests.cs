using System;
using System.Linq;
using Madara.Service;
using Newtonsoft.Json.Linq;
using Xunit;

namespace Madara.Tests
{
    /// <summary>Free stock: bonus units on an invoice and free replacements for expired products (OQ-94).</summary>
    public sealed class FreeStockTests : StaffTestBase
    {
        private Session Owner() => T.Login("owner", "O1");

        private int Supplier() => (int)T.Count("SELECT MIN(id) FROM suppliers");

        private void Receive(int item, string batch, string expiry, int received, int free, long cost = 2000)
        {
            var owner = Owner();
            long value = received * cost;
            var grn = owner.Ok("grns", new
            {
                supplier_id = Supplier(), invoice_no = Guid.NewGuid().ToString("N").Substring(0, 8), invoice_date = TestService.Date(0),
                invoice_gross_cents = value, invoice_discount_cents = 0, invoice_total_cents = value,
                lines = new[] { new { item_id = item, batch_no = batch, expiry_date = expiry, ordered_qty = received, received_qty = received,
                                      free_qty = free, unit_cost_cents = cost, selling_price_cents = 2500, wholesale_price_cents = 2500 } }
            });
            owner.Ok($"grns/{grn["id"]}/confirm");
        }

        private JToken Batch(long id, int item)
            => Owner().Get($"items/{item}/batches?include_expired=true&include_empty=true").Body["batches"].Single(b => (long)b["id"] == id);

        private object Replacement(int item, int? replaces, string batch = "REP1", int qty = 4, int days = 300)
            => new { item_id = item, batch_no = batch, expiry_date = TestService.Date(days), qty, supplier_id = Supplier(),
                     rep_name = "Kamal", replaces_batch_id = replaces };

        [Fact]
        public void Bonus_units_show_as_free_and_the_paid_ones_are_sold_first()
        {
            var x = T.Stock(qty: 5);
            string expiry = TestService.Date(365);
            Receive(x.Item, "BON", expiry, 10, 2);
            long batch = T.Count("SELECT id FROM batches WHERE batch_no='BON'");
            Assert.Equal((12, 2), ((int)Batch(batch, x.Item)["remaining_qty"], (int)Batch(batch, x.Item)["free_qty"]));

            var till = T.Till("C1");
            Sell(till, (x.Item, (int)batch), 9);
            Assert.Equal(2, (int)Batch(batch, x.Item)["free_qty"]);      // one paid unit and both free ones left
            Sell(till, (x.Item, (int)batch), 2);
            Assert.Equal(1, (int)Batch(batch, x.Item)["free_qty"]);

            // the same batch again: the free unit still there stays free, the sold one does not come back
            Receive(x.Item, "BON", expiry, 10, 1);
            Assert.Equal((12, 2), ((int)Batch(batch, x.Item)["remaining_qty"], (int)Batch(batch, x.Item)["free_qty"]));

            var row = Owner().Get("items").Body["items"].Single();
            Assert.Equal((17, 2), ((int)row["on_hand_qty"], (int)row["free_qty"]));
            var report = Owner().Get("reports/stock").Body;
            Assert.Equal((15, 2), ((int)report["paid_qty"], (int)report["free_qty"]));
        }

        [Fact]
        public void A_replacement_comes_in_at_no_cost_and_is_audited()
        {
            var old = T.Stock(qty: 3, expiryDays: -5);
            var r = Owner().Ok("free-stock", Replacement(old.Item, old.Batch));
            long batch = (long)r["batch_id"];

            var row = Batch(batch, old.Item);
            Assert.Equal((4, 4, 0L), ((int)row["remaining_qty"], (int)row["free_qty"], (long)row["cost_cents"]));
            Assert.Equal(1, T.Count($"SELECT COUNT(*) FROM free_receipts WHERE batch_id={batch} AND replaces_batch_id={old.Batch} AND rep_name='Kamal'"));
            Assert.Equal(1, T.Count("SELECT COUNT(*) FROM audit_log WHERE action='free_stock_receive'"));
            Assert.Equal(1, T.Count("SELECT COUNT(*) FROM item_prices"));               // no new price
            Assert.Equal(3, T.Remaining(old));                                          // the expired batch is left as it is

            Sell(T.Till("C1"), (old.Item, (int)batch), 1);
            var profit = Owner().Get("reports/sales").Body["totals"]["profit"];
            Assert.Equal((2500L, 0L), ((long)profit["sales_cents"], (long)profit["cost_cents"]));
        }

        [Fact]
        public void Only_the_owner_and_chosen_staff_receive_free_stock_and_bad_requests_add_nothing()
        {
            var x = T.Stock(qty: 3);
            var body = Replacement(x.Item, null);
            Assert.Equal(403, T.Login("preparer", "P1").Post("free-stock", body).Status);
            T.Sql("UPDATE users SET can_manage_stock=1 WHERE username='preparer'");
            var chosen = T.Login("preparer", "P1");
            Assert.Equal(422, chosen.Post("free-stock", Replacement(x.Item, x.Batch)).Status);       // not expired
            Assert.Equal(422, chosen.Post("free-stock", Replacement(x.Item, 999)).Status);
            Assert.Equal(422, chosen.Post("free-stock", Replacement(999, null)).Status);
            Assert.Equal(422, chosen.Post("free-stock", Replacement(x.Item, null, days: -1)).Status);   // already expired
            Assert.Equal(400, chosen.Post("free-stock", Replacement(x.Item, null, qty: 0)).Status);
            Assert.Equal(400, chosen.Post("free-stock", Replacement(x.Item, null, batch: " ")).Status);
            Assert.Equal(0, T.Count("SELECT COUNT(*) FROM free_receipts"));
            Assert.Equal(1, T.Count("SELECT COUNT(*) FROM batches"));
            chosen.Ok("free-stock", body);
        }

        [Fact]
        public void Bonus_units_received_before_the_upgrade_are_counted_as_free()
        {
            var x = T.Stock(qty: 5);
            Receive(x.Item, "BON", TestService.Date(200), 10, 3);
            DropFreeTriggers();
            T.Sql("ALTER TABLE batches DROP COLUMN free_qty");
            T.Sql("DROP TABLE free_receipts");
            T.Sql("PRAGMA user_version = 15");
            T.Restart();
            Assert.Equal(TestService.LatestSchema, T.Count("PRAGMA user_version"));
            Assert.Equal(3, T.Count("SELECT SUM(free_qty) FROM batches"));
            T.Restart();
            Assert.Equal(3, T.Count("SELECT SUM(free_qty) FROM batches"));
        }

        [Fact]
        public void A_replaced_batch_of_another_item_is_refused()
        {
            var old = T.Stock(qty: 3, expiryDays: -5);
            var other = T.Stock(qty: 3);
            var reply = Owner().Post("free-stock", Replacement(other.Item, old.Batch));
            Assert.Equal(422, reply.Status);
            Assert.Equal(0, T.Count("SELECT COUNT(*) FROM free_receipts"));
        }

        [Fact]
        public void Paid_units_added_to_a_free_batch_give_it_their_cost()
        {
            var x = T.Stock(qty: 1);
            var r = Owner().Ok("free-stock", Replacement(x.Item, null));
            long batch = (long)r["batch_id"];
            Receive(x.Item, "REP1", TestService.Date(300), 10, 0);

            Assert.Equal((14, 4, 2000L), ((int)Batch(batch, x.Item)["remaining_qty"], (int)Batch(batch, x.Item)["free_qty"],
                                          (long)Batch(batch, x.Item)["cost_cents"]));
            Assert.Equal(2000 + 10 * 2000L, (long)Owner().Get("reports/stock").Body["cost_cents"]);
            Sell(T.Till("C1"), (x.Item, (int)batch), 2);
            var profit = Owner().Get("reports/sales").Body["totals"]["profit"];
            Assert.Equal((5000L, 4000L), ((long)profit["sales_cents"], (long)profit["cost_cents"]));
            var note = Owner().Ok("supplier-returns", new { supplier_id = Supplier(), reason = "damaged", lines = new[] { new { batch_id = batch, qty = 3 } } });
            Assert.Equal(6000L, (long)note["total_cents"]);
        }

        [Fact]
        public void Bonus_only_then_paid_takes_the_paid_cost_and_a_paid_batch_keeps_its_first_cost()
        {
            var x = T.Stock(qty: 1);
            Receive(x.Item, "BON", TestService.Date(200), 0, 5, cost: 0);
            Receive(x.Item, "BON", TestService.Date(200), 10, 0, cost: 1500);
            Assert.Equal(1500, T.Count("SELECT cost_cents FROM batches WHERE batch_no='BON'"));
            Receive(x.Item, "BON", TestService.Date(200), 10, 0, cost: 1700);
            Assert.Equal(1500, T.Count("SELECT cost_cents FROM batches WHERE batch_no='BON'"));
        }

        [Fact]
        public void A_returned_free_unit_is_free_again_and_a_count_restores_only_what_a_count_took()
        {
            var x = T.Stock(qty: 1);
            Receive(x.Item, "BON", TestService.Date(200), 3, 2);
            int batch = (int)T.Count("SELECT id FROM batches WHERE batch_no='BON'");
            long Free() => T.Count($"SELECT free_qty FROM batches WHERE id={batch}");
            var till = T.Till("C1");

            var bill = Sell(till, (x.Item, batch), 5);
            Assert.Equal(0, Free());
            Return(till, bill, (x.Item, batch));
            Assert.Equal(1, Free());

            var owner = Owner();
            void Adjust(object line) => owner.Ok("stock-adjustments", new { lines = new[] { line } });
            Receive(x.Item, "BON", TestService.Date(200), 0, 2, cost: 0);
            Assert.Equal(3, Free());                                  // 1 returned and 2 new
            Adjust(new { batch_id = batch, qty_change = -2, reason = "expired" });
            Assert.Equal(1, Free());
            Adjust(new { batch_id = batch, counted_qty = 6, reason = "counted" });
            Assert.Equal(1, Free());

            int count = (int)owner.Ok("stock-counts", new { name = "Count", scope = "all" })["id"];
            void Counted(int qty)
            {
                string seen = (string)owner.Get($"stock-counts/{count}/batches").Body["batches"].Single(b => (int)b["batch_id"] == batch)["seen"];
                Assert.Equal(200, Put(owner, $"stock-counts/{count}/lines", new { lines = new[] { new { batch_id = batch, counted_qty = qty, seen } } }).Status);
            }
            Counted(0);
            owner.Ok($"stock-counts/{count}/post", new { revision = (string)owner.Get($"stock-counts/{count}?review=true").Body["revision"] });
            Assert.Equal(0, Free());
            Adjust(new { batch_id = batch, counted_qty = 4, reason = "counted" });
            Assert.Equal(1, Free());                                  // the one the count of 0 took off
        }

        /// <summary>Every trigger that reads free_qty, so the column can be dropped; the upgrade puts them back.</summary>
        private void DropFreeTriggers()
        {
            foreach (var name in new[] { "batches_free_qty", "bill_lines_cost", "credit_note_lines_cost" })
                T.Sql("DROP TRIGGER trg_" + name);
        }

        /// <summary>Takes the database back to before free units were recorded, and upgrades it again.</summary>
        private void UpgradeAgain()
        {
            DropFreeTriggers();
            T.Sql("ALTER TABLE batches DROP COLUMN free_qty");
            T.Sql("PRAGMA user_version = 15");
            T.Restart();
        }

        [Fact]
        public void The_upgrade_counts_only_the_bonus_units_still_there()
        {
            var x = T.Stock(qty: 1);
            string expiry = TestService.Date(200);
            Receive(x.Item, "OUT", expiry, 10, 2);
            Receive(x.Item, "PART", expiry, 10, 3);
            int Id(string batch) => (int)T.Count($"SELECT id FROM batches WHERE batch_no='{batch}'");
            var till = T.Till("C1");
            System.Threading.Thread.Sleep(1100);                      // movements are told apart by the second
            Sell(till, (x.Item, Id("OUT")), 12);                      // sold out
            var bill = Sell(till, (x.Item, Id("PART")), 11);          // 2 of the 3 bonus units left
            System.Threading.Thread.Sleep(1100);
            Receive(x.Item, "OUT", expiry, 10, 0);
            Return(till, bill, (x.Item, Id("PART")));
            UpgradeAgain();

            Assert.Equal(0, T.Count($"SELECT free_qty FROM batches WHERE id={Id("OUT")}"));
            Assert.Equal(2, T.Count($"SELECT free_qty FROM batches WHERE id={Id("PART")}"));
        }

        [Fact]
        public void The_upgrade_counts_no_free_units_where_the_history_does_not_add_up()
        {
            var x = T.Stock(qty: 1);
            Receive(x.Item, "ODD", TestService.Date(200), 10, 3);
            T.Sql("UPDATE batches SET remaining_qty=20 WHERE batch_no='ODD'");       // changed with no record
            UpgradeAgain();
            Assert.Equal(0, T.Count("SELECT free_qty FROM batches WHERE batch_no='ODD'"));
        }

        private long StockCost() => (long)Owner().Get("reports/stock").Body["cost_cents"];

        private (long Sales, long Cost, long Profit) Figures()
        {
            var p = Owner().Get("reports/sales").Body["totals"]["profit"];
            return ((long)p["sales_cents"], (long)p["cost_cents"], (long)p["profit_cents"]);
        }

        [Fact]
        public void Free_units_of_a_mixed_batch_are_worth_nothing_at_every_step()
        {
            var x = T.Stock(qty: 1);                                    // 1 unit at its own cost
            long other = StockCost();
            Receive(x.Item, "MIX", TestService.Date(200), 10, 2);       // 10 paid at 2000 and 2 bonus
            int batch = (int)T.Count("SELECT id FROM batches WHERE batch_no='MIX'");
            Assert.Equal(other + 20000, StockCost());

            var till = T.Till("C1");
            Sell(till, (x.Item, batch), 9);
            Assert.Equal((22500L, 18000L, 4500L), Figures());
            Assert.Equal(other + 2000, StockCost());

            var bill = Sell(till, (x.Item, batch), 3);                  // the last paid unit and both free ones
            Assert.Equal((30000L, 20000L, 10000L), Figures());
            Assert.Equal(other, StockCost());
            Assert.Equal(2, T.Count($"SELECT SUM(free_qty) FROM bill_lines WHERE batch_id={batch}"));
            // the medicines report agrees with the profit figures while free units are out (OQ-221)
            Assert.Equal(20000L, (long)Owner().Get("reports/medicines").Body["totals"]["cost_cents"]);

            Return(till, bill, (x.Item, batch));                        // a free unit comes back first, at no cost
            Assert.Equal((27500L, 20000L, 7500L), Figures());
            Assert.Equal(other, StockCost());
            Assert.Equal(1, T.Count($"SELECT free_qty FROM batches WHERE id={batch}"));
            Return(till, bill, (x.Item, batch));
            Return(till, bill, (x.Item, batch));                        // then the paid one, with its cost
            Assert.Equal((22500L, 18000L, 4500L), Figures());
            Assert.Equal(other + 2000, StockCost());
            var medicine = Owner().Get("reports/medicines").Body["totals"];
            Assert.Equal(18000L, (long)medicine["cost_cents"]);
        }

        [Fact]
        public void A_replacement_only_batch_is_all_profit_and_worth_nothing_damaged_or_written_off()
        {
            var x = T.Stock(qty: 1);
            long other = StockCost();
            long batch = (long)Owner().Ok("free-stock", Replacement(x.Item, null))["batch_id"];
            Assert.Equal(other, StockCost());
            Sell(T.Till("C1"), (x.Item, (int)batch), 1);
            Assert.Equal((2500L, 0L, 2500L), Figures());

            // paid units arrive: the free ones are still worth nothing, and the earlier sale keeps its cost of nothing
            Receive(x.Item, "REP1", TestService.Date(300), 2, 0);
            Assert.Equal((2500L, 0L, 2500L), Figures());
            Assert.Equal(other + 4000, StockCost());

            // 3 set aside: the 2 paid ones first, then 1 free
            Owner().Ok("stock-adjustments", new { lines = new[] { new { batch_id = batch, qty_change = -3, reason = "damaged" } } });
            var report = Owner().Get("reports/stock").Body;
            Assert.Equal((other, 4000L), ((long)report["cost_cents"], (long)report["damaged_cost_cents"]));
            Assert.Equal(-4000, T.Count("SELECT value_cents FROM stock_adjustments"));
            Owner().Ok("stock-adjustments", new { lines = new[] { new { batch_id = batch, qty_change = -2, reason = "expired" } } });
            Assert.Equal(0, T.Count("SELECT value_cents FROM stock_adjustments ORDER BY id DESC LIMIT 1"));
        }

        [Fact]
        public void A_supplier_return_credits_only_the_paid_units()
        {
            var x = T.Stock(qty: 1);
            Receive(x.Item, "BON", TestService.Date(200), 3, 2);
            int batch = (int)T.Count("SELECT id FROM batches WHERE batch_no='BON'");
            var note = Owner().Ok("supplier-returns", new { supplier_id = Supplier(), reason = "damaged", lines = new[] { new { batch_id = batch, qty = 4 } } });
            Assert.Equal((6000L, 1), ((long)note["total_cents"], (int)note["lines"][0]["free_qty"]));
            var rest = Owner().Ok("supplier-returns", new { supplier_id = Supplier(), reason = "damaged", lines = new[] { new { batch_id = batch, qty = 1 } } });
            Assert.Equal(0L, (long)rest["total_cents"]);
        }

        [Fact]
        public void The_upgrade_keeps_the_cost_of_lines_already_saved()
        {
            var x = T.Stock(qty: 1);
            Receive(x.Item, "BON", TestService.Date(200), 3, 2);
            int batch = (int)T.Count("SELECT id FROM batches WHERE batch_no='BON'");
            Sell(T.Till("C1"), (x.Item, batch), 5);
            foreach (var name in new[] { "bill_lines_cost", "credit_note_lines_cost" }) T.Sql("DROP TRIGGER trg_" + name);
            T.Sql("ALTER TABLE bill_lines DROP COLUMN cost_cents");
            T.Restart();
            Assert.Equal(10000, T.Count("SELECT cost_cents FROM bill_lines"));      // as the reports showed it before
            Assert.Equal(2, T.Count("SELECT COUNT(*) FROM sqlite_master WHERE name IN ('trg_bill_lines_cost','trg_credit_note_lines_cost')"));
        }

        [Fact]
        public void A_count_down_and_back_up_keeps_free_units_free()
        {
            var x = T.Stock(qty: 1);
            long batch = (long)Owner().Ok("free-stock", Replacement(x.Item, null))["batch_id"];
            Receive(x.Item, "REP1", TestService.Date(300), 1, 0);                  // 4 free and 1 paid
            void Count(int qty) => Owner().Ok("stock-adjustments", new { lines = new[] { new { batch_id = batch, counted_qty = qty, reason = "counted" } } });
            (long, long) State() => (T.Count($"SELECT remaining_qty FROM batches WHERE id={batch}"), T.Count($"SELECT free_qty FROM batches WHERE id={batch}"));

            Count(4);                                   // the paid one goes first
            Count(5);
            Assert.Equal((5L, 4L), State());            // and comes back as paid
            Count(3);                                   // 1 paid and 1 free
            Count(5);
            Assert.Equal((5L, 4L), State());
            Sell(T.Till("C1"), (x.Item, (int)batch), 1);                            // leaves free units only
            Count(3);
            Count(4);
            Assert.Equal((4L, 4L), State());
            Assert.Equal(0, T.Count("SELECT value_cents FROM stock_adjustments ORDER BY id DESC LIMIT 1"));
        }

        [Theory]
        [InlineData(true, 2, 5)] [InlineData(false, 0, 0)]
        public void A_cancelled_bill_with_free_units_gives_them_back_only_to_stock(bool toStock, int free, int remaining)
        {
            var x = T.Stock(qty: 1);
            Receive(x.Item, "BON", TestService.Date(200), 3, 2);
            int batch = (int)T.Count("SELECT id FROM batches WHERE batch_no='BON'");
            var bill = Sell(T.Till("C1"), (x.Item, batch), 5);
            Owner().Ok($"bills/{bill["id"]}/cancel", new { reason = "mistake", return_to_stock = toStock });

            Assert.Equal(remaining, T.Count($"SELECT remaining_qty FROM batches WHERE id={batch}"));
            Assert.Equal(free, T.Count($"SELECT free_qty FROM batches WHERE id={batch}"));
            Assert.Equal((0L, 0L, 0L), Figures());
            Assert.Equal((2L, 6000L), (T.Count("SELECT SUM(free_qty) FROM credit_note_lines"), T.Count("SELECT SUM(cost_cents) FROM credit_note_lines")));
        }

        [Fact]
        public void An_upgraded_database_refuses_a_negative_damaged_free_figure()
        {
            T.Stock(qty: 1);
            T.Sql("ALTER TABLE batches DROP COLUMN damaged_free_qty");
            T.Restart();
            Assert.ThrowsAny<Exception>(() => T.Sql("UPDATE batches SET damaged_free_qty=-1"));
        }

        [Fact]
        public void Nothing_sells_or_posts_stock_below_zero()
        {
            var x = T.Stock(qty: 3);
            var owner = Owner();
            var till = T.Till("C1");
            var four = new[] { TestService.Line(x, 4) };
            Assert.Equal(409, till.Post("slips", new { lines = four }).Status);
            Assert.Equal(409, owner.Post("slips", new { lines = four, wholesale = true, buyer_name = "City Clinic" }).Status);

            // stock that has gone since the slip was made: the bill is refused
            var slip = till.Ok("slips", new { lines = new[] { TestService.Line(x, 3) } });
            T.Sql($"UPDATE batches SET remaining_qty=2 WHERE id={x.Batch}");
            Assert.Equal(409, till.Post("bills", new { slip_id = (int)slip["id"], payments = TestService.Cash(7500) }).Status);
            Assert.Equal(2, T.Remaining(x));
            Assert.Equal(0, T.Count("SELECT COUNT(*) FROM bills"));

            // a count taken on the phone posts through the same pages: a figure below zero is not taken
            int count = (int)owner.Ok("stock-counts", new { name = "Count", scope = "all" })["id"];
            string seen = (string)owner.Get($"stock-counts/{count}/batches").Body["batches"].Single()["seen"];
            var reply = Put(owner, $"stock-counts/{count}/lines", new { lines = new[] { new { batch_id = x.Batch, counted_qty = -1, seen } } });
            Assert.Equal(400, reply.Status);
            Assert.Equal(0, T.Count("SELECT COUNT(*) FROM stock_count_lines"));
        }
    }
}
