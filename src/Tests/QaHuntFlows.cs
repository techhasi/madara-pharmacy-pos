using System;
using System.Collections.Generic;
using System.Data.SQLite;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Madara.Service;
using Madara.Shared;
using Newtonsoft.Json.Linq;
using Xunit;

namespace Madara.Tests
{
    /// <summary>Money, expiry, dates, huge values, races and power cuts.</summary>
    public class QaHuntFlowTests : IDisposable
    {
        private readonly TestService _t = new TestService();

        public void Dispose() => _t.Dispose();

        private static int[] Race(params Func<Reply>[] calls)
        {
            var go = new System.Threading.ManualResetEventSlim();
            var tasks = calls.Select(c => Task.Factory.StartNew(() => { go.Wait(); return c().Status; }, TaskCreationOptions.LongRunning)).ToArray();
            go.Set();
            Task.WaitAll(tasks);
            return tasks.Select(t => t.Result).OrderBy(s => s).ToArray();
        }

        private static object Return((int Item, int Batch) s, int? bill, int qty, long price, bool stock = true)
            => new { original_bill_id = bill, reason = "return", lines = new[] { new { item_id = s.Item, batch_id = s.Batch, qty, unit_price_cents = price, return_stock = stock } } };

        // ── money ────────────────────────────────────────────────────────────
        [Theory]
        [InlineData(333, 500, 317)]     // 16.65 cents off is 16
        [InlineData(1, 500, 1)]         // nothing to take off one cent
        [InlineData(199, 250, 195)]     // 4.975 is 4
        public void Percent_discount_is_whole_cents_and_reports_agree(long price, int bps, long net)
        {
            var x = _t.Stock(price: price, cost: 1);
            var till = _t.Till();
            var slip = till.Ok("slips", new { lines = new[] { TestService.Line(x, 1, price) } });
            var bill = till.Ok("bills", new { slip_id = (int)slip["id"], type = "retail", discount_type = "percent", discount_value = bps, payments = TestService.Cash(price) });
            Assert.Equal(net, (long)bill["net_cents"]);
            Assert.Equal(price - net, (long)bill["change_cents"]);
            var owner = _t.Login("owner");
            Assert.Equal(net, (long)owner.Get("reports/daily-summary").Body["net_cents"]);
            var sales = owner.Get("reports/sales").Body;
            Assert.Equal(net, (long)sales["totals"]["net_cents"]);
            Assert.Equal(net, (long)sales["totals"]["profit"]["sales_cents"]);
            Assert.Equal(net, (long)owner.Get("reports/medicines").Body["totals"]["net_cents"]);
        }

        [Fact]
        public void A_misplaced_comma_is_not_read_as_a_larger_amount()
        {
            foreach (var typed in new[] { "12,50", "1,2,3", "5,,0" })
                Assert.False(Money.TryParse(typed, out long cents), $"'{typed}' was read as {cents} cents");
        }

        [Fact]
        public void Bad_money_never_reaches_a_bill()
        {
            var x = _t.Stock();
            var till = _t.Till();
            var slip = (int)till.Ok("slips", new { lines = new[] { TestService.Line(x) } })["id"];
            foreach (long amount in new[] { 0L, -2500L, long.MaxValue })
                Assert.Equal(400, till.Post("bills", new { slip_id = slip, payments = TestService.Cash(amount) }).Status);
            foreach (var (type, value) in new[] { ("percent", -1), ("percent", 10001), ("fixed", -5), ("fixed", 2501) })
                Assert.InRange(till.Post("bills", new { slip_id = slip, discount_type = type, discount_value = value, payments = TestService.Cash(2500) }).Status, 400, 422);
            Assert.Equal(0, _t.Count("SELECT COUNT(*) FROM bills"));
        }

        [Fact]
        public void A_huge_cash_movement_cannot_stop_a_shift_from_closing()
        {
            var till = _t.Till();
            long id = _t.Count("SELECT id FROM shifts");
            for (int i = 0; i < 2; i++)
                till.Post($"shifts/{id}/cash-movements", new { type = "paid_in", amount_cents = long.MaxValue, reason = "typo" });
            var r = till.Post($"shifts/{id}/close", new { counted_cash_cents = 0 });
            Assert.True(r.Status == 200, $"close -> {r.Status} {r.Body}");
        }

        [Fact]
        public void A_huge_price_on_the_product_form_cannot_break_the_stock_report()
        {
            var x = _t.Stock();
            var owner = _t.Login("owner");
            owner.Send("PUT", "/api/v1/items/" + x.Item, new { selling_price_cents = long.MaxValue });
            var r = owner.Get("reports/stock");
            Assert.True(r.Status == 200, $"reports/stock -> {r.Status} {r.Body}");
        }

        [Fact]
        public void A_huge_counted_quantity_cannot_break_item_search()
        {
            var owner = _t.Login("owner");
            int item = QaSeed.Item(owner, "BIG", "Big");
            QaSeed.Receive(_t, owner, item, "B1", 90, 5);
            QaSeed.Receive(_t, owner, item, "B2", 90, 5);
            owner.Post("stock-adjustments", new { lines = new[] { new { batch_id = QaSeed.Batch(_t, item, "B1").Batch, counted_qty = int.MaxValue, reason = "counted" } } });
            var r = owner.Get("items/search?q=BIG");
            Assert.True(r.Status == 200, $"search -> {r.Status} {r.Body}");
        }

        [Fact]
        public void Returns_into_stock_go_only_into_a_batch_sold_on_that_bill()
        {
            var owner = _t.Login("owner");
            var till = _t.Till();
            int item = QaSeed.Item(owner, "TWO", "Two batches");
            QaSeed.Receive(_t, owner, item, "SOLD", 90, 5);
            QaSeed.Receive(_t, owner, item, "OTHER", 200, 5);
            var bill = QaSeed.Sell(till, QaSeed.Batch(_t, item, "SOLD"), 2);
            var other = QaSeed.Batch(_t, item, "OTHER");
            var r = till.Post("credit-notes", Return(other, (int)bill["id"], 2, 2500));
            Assert.True(r.Status == 400 || r.Status == 422, $"{r.Status}; batch OTHER now holds {_t.Remaining(other)} of 5 received");
        }

        [Fact]
        public void A_bill_returned_in_full_is_not_dispensed()
        {
            var x = _t.Stock();
            var till = _t.Till();
            var bill = QaSeed.Sell(till, x, 2);
            till.Ok("credit-notes", Return(x, (int)bill["id"], 2, 2500));
            var r = _t.Login("pharmacist").Post($"bills/{bill["id"]}/dispense");
            Assert.True(r.Status == 409 || r.Status == 422, $"dispense -> {r.Status} with all units back on the shelf ({_t.Remaining(x)})");
        }

        [Fact]
        public void A_second_supplier_can_take_back_what_it_delivered_under_a_shared_batch_number()
        {
            var owner = _t.Login("owner");
            int item = QaSeed.Item(owner, "SH", "Shared batch");
            int first = QaSeed.Supplier(owner, "First"), second = QaSeed.Supplier(owner, "Second");
            QaSeed.Receive(_t, owner, item, "LOT7", 90, 5, supplier: first);
            QaSeed.Receive(_t, owner, item, "LOT7", 90, 5, supplier: second);
            var r = owner.Post("supplier-returns", new { supplier_id = second, reason = "recalled", lines = new[] { new { batch_id = QaSeed.Batch(_t, item, "LOT7").Batch, qty = 5 } } });
            Assert.True(r.Status == 201, $"{r.Status} {r.Body}");
        }

        [Fact]
        public void Awkward_shop_reports_add_up_to_the_cent()
        {
            var shop = QaSeed.Awkward(_t);
            var daily = shop.Owner.Get("reports/daily-summary").Body;
            var sales = shop.Owner.Get("reports/sales").Body;
            Assert.Equal(1332, (long)daily["net_cents"]);
            Assert.Equal(333, (long)daily["returns_cents"]);
            Assert.Equal((long)daily["net_cents"], (long)sales["totals"]["net_cents"]);
            Assert.Equal((long)daily["returns_cents"], (long)sales["totals"]["returns_cents"]);
            var profit = sales["totals"]["profit"];
            Assert.Equal((1332 - 333, 3 * 251), ((long)profit["sales_cents"], (long)profit["cost_cents"]));
            var stock = shop.Owner.Get("reports/stock").Body;
            Assert.Equal(10 * 251, (long)stock["expired_cost_cents"]);
            Assert.Equal((7 + 10 + 10) * 251 + 100L * 700001 + 3, (long)stock["cost_cents"]);
        }

        // ── expiry and dates ─────────────────────────────────────────────────
        [Fact]
        public void A_batch_sells_on_its_last_day_and_not_after_even_between_slip_and_payment()
        {
            var shop = QaSeed.Awkward(_t);
            var old = QaSeed.Batch(_t, shop.Paracetamol, "OLD");
            Assert.Equal(422, shop.Till.Post("slips", new { lines = new[] { TestService.Line(old, 1, 333) } }).Status);
            var today = QaSeed.Batch(_t, shop.Paracetamol, "TODAY");
            var slip = shop.Till.Ok("slips", new { lines = new[] { TestService.Line(today, 1, 333) } });
            _t.Sql($"UPDATE batches SET expiry_date='{TestService.Date(-1)}' WHERE id={today.Batch}");
            Assert.Equal(422, shop.Till.Post("bills", new { slip_id = (int)slip["id"], payments = TestService.Cash(333) }).Status);
        }

        [Theory]
        [InlineData(-23.98, 200)]
        [InlineData(-24.01, 422)]
        public void Cancel_window_closes_at_24_hours(double hoursAgo, int status)
        {
            var x = _t.Stock();
            var bill = QaSeed.Sell(_t.Till(), x, 1);
            var at = DateTime.UtcNow.AddHours(hoursAgo).ToString("yyyy-MM-dd HH:mm:ss");
            _t.Sql($"UPDATE bills SET paid_at='{at}'");
            var r = _t.Login("owner").Post($"bills/{bill["id"]}/cancel", new { reason = "r", return_to_stock = true });
            Assert.Equal(status, r.Status);
            Assert.Equal(status == 200 ? 10 : 9, _t.Remaining(x));
        }

        [Fact]
        public void Bills_either_side_of_local_midnight_fall_in_their_own_day_and_month()
        {
            var x = _t.Stock();
            var till = _t.Till();
            QaSeed.Sell(till, x, 1);
            QaSeed.Sell(till, x, 2);
            var midnight = new DateTime(DateTime.Today.Year, DateTime.Today.Month, 1);     // also a month end
            string Utc(DateTime local) => local.ToUniversalTime().ToString("yyyy-MM-dd HH:mm:ss");
            _t.Sql($"UPDATE bills SET paid_at='{Utc(midnight.AddSeconds(-1))}' WHERE id=1");
            _t.Sql($"UPDATE bills SET paid_at='{Utc(midnight)}' WHERE id=2");
            var owner = _t.Login("owner");
            string before = midnight.AddDays(-1).ToString("yyyy-MM-dd"), after = midnight.ToString("yyyy-MM-dd");
            Assert.Equal(2500, (long)owner.Get("reports/daily-summary?date=" + before).Body["net_cents"]);
            Assert.Equal(5000, (long)owner.Get("reports/daily-summary?date=" + after).Body["net_cents"]);
            var months = owner.Get($"reports/sales?from={before}&to={after}&group=month").Body["series"];
            Assert.Equal(new long[] { 2500, 5000 }, months.Select(m => (long)m["net_cents"]));
        }

        // ── races ────────────────────────────────────────────────────────────
        [Fact]
        public void Two_counters_selling_the_last_unit_get_one_sale()
        {
            for (int round = 0; round < 5; round++)
            {
                var x = _t.Stock(qty: 1);
                var a = _t.Till("A" + round);
                var b = _t.Till("B" + round);
                var line = new { lines = new[] { TestService.Line(x) } };
                Assert.Equal(new[] { 201, 409 }, Race(() => a.Post("slips", line), () => b.Post("slips", line)));
                int slip = (int)_t.Count("SELECT MAX(id) FROM slips");
                var pay = new { slip_id = slip, payments = TestService.Cash(2500) };
                Assert.Equal(new[] { 201, 409 }, Race(() => a.Post("bills", pay), () => b.Post("bills", pay)));
                Assert.Equal(0, _t.Remaining(x));
            }
        }

        [Fact]
        public void Supplier_return_and_stock_adjustment_cannot_take_the_unit_a_slip_is_taking()
        {
            for (int round = 0; round < 5; round++)
            {
                var x = _t.Stock(qty: 1);
                var till = _t.Till("A" + round);
                var owner = _t.Login("owner", "O" + round);
                int supplier = (int)owner.Get("suppliers").Body["suppliers"][0]["id"];
                var got = Race(
                    () => till.Post("slips", new { lines = new[] { TestService.Line(x) } }),
                    () => owner.Post("supplier-returns", new { supplier_id = supplier, reason = "other", lines = new[] { new { batch_id = x.Batch, qty = 1 } } }),
                    () => owner.Post("stock-adjustments", new { lines = new[] { new { batch_id = x.Batch, qty_change = -1, reason = "damaged" } } }));
                Assert.Equal(1, got.Count(s => s == 201));
                Assert.Equal(2, got.Count(s => s == 409));
            }
        }

        [Fact]
        public void Two_refunds_of_one_note_pay_out_once()
        {
            var x = _t.Stock();
            var a = _t.Till("A");
            var b = _t.Till("B", "owner");
            var bill = QaSeed.Sell(a, x, 2);
            var note = a.Ok("credit-notes", Return(x, (int)bill["id"], 2, 2500));
            var got = Race(
                () => a.Post($"credit-notes/{note["id"]}/refunds", new { amount_cents = 5000, request_id = Guid.NewGuid() }),
                () => b.Post($"credit-notes/{note["id"]}/refunds", new { amount_cents = 5000, request_id = Guid.NewGuid() }));
            Assert.Equal(new[] { 201, 409 }, got);
            Assert.Equal(5000, _t.Count("SELECT SUM(amount_cents) FROM cash_movements"));
        }

        [Fact]
        public void A_cancel_racing_a_return_credits_the_goods_once()
        {
            for (int round = 0; round < 5; round++)
            {
                var x = _t.Stock();
                var till = _t.Till("A" + round);
                var owner = _t.Login("owner", "O" + round);
                var bill = QaSeed.Sell(till, x, 2);
                Race(() => owner.Post($"bills/{bill["id"]}/cancel", new { reason = "r", return_to_stock = true }),
                     () => till.Post("credit-notes", Return(x, (int)bill["id"], 2, 2500)));
                Assert.Equal(1, _t.Count($"SELECT COUNT(*) FROM credit_notes WHERE original_bill_id={bill["id"]}"));
                Assert.Equal(10, _t.Remaining(x));
            }
        }

        [Fact]
        public void A_shift_close_racing_a_bill_never_leaves_cash_out_of_the_count()
        {
            var x = _t.Stock(qty: 50);
            for (int round = 0; round < 8; round++)
            {
                var till = _t.Till("A" + round);
                long shift = _t.Count("SELECT id FROM shifts WHERE closed_at IS NULL");
                var slip = till.Ok("slips", new { lines = new[] { TestService.Line(x) } });
                Race(() => till.Post("bills", new { slip_id = (int)slip["id"], payments = TestService.Cash(2500) }),
                     () => till.Post($"shifts/{shift}/close", new { counted_cash_cents = 0 }));
                Assert.Equal(_t.Count($"SELECT COALESCE(SUM(net_cents),0) FROM bills WHERE shift_id={shift}"),
                             _t.Count($"SELECT expected_cash_cents FROM shifts WHERE id={shift}"));
            }
        }

        // ── power cuts ───────────────────────────────────────────────────────
        [Fact]
        public void A_save_that_fails_half_way_leaves_nothing_behind()
        {
            var x = _t.Stock();
            var till = _t.Till();
            var slip = (int)till.Ok("slips", new { lines = new[] { TestService.Line(x, 3) } })["id"];
            // the last writes of the bill fail, as if the power went after the stock was taken
            _t.Sql("CREATE TRIGGER qa_cut BEFORE INSERT ON bill_payments BEGIN SELECT RAISE(ABORT,'power cut'); END");
            Assert.Equal(500, till.Post("bills", new { slip_id = slip, payments = TestService.Cash(7500) }).Status);
            _t.Sql("DROP TRIGGER qa_cut");
            Assert.Equal(10, _t.Remaining(x));
            Assert.Equal(0, _t.Count("SELECT COUNT(*) FROM bills") + _t.Count("SELECT COUNT(*) FROM bill_lines"));
            Assert.Equal(3, _t.Count("SELECT SUM(qty) FROM stock_reservations WHERE released_at IS NULL"));
            Assert.Equal(201, till.Post("bills", new { slip_id = slip, payments = TestService.Cash(7500) }).Status);
        }

        /// <summary>The files as a power cut would leave them: copied while the database is open.</summary>
        private string Snapshot()
        {
            string dir = Path.Combine(_t.DataDir, "cut");
            Directory.CreateDirectory(dir);
            foreach (var name in new[] { "madara.db", "madara.db-wal" })
            {
                string from = Path.Combine(_t.DataDir, name);
                if (!File.Exists(from)) continue;
                using (var source = new FileStream(from, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                using (var target = File.Create(Path.Combine(dir, name))) source.CopyTo(target);
            }
            return Path.Combine(dir, "madara.db");
        }

        private static SQLiteConnection OpenFile(string path)
        {
            var conn = new SQLiteConnection(new SQLiteConnectionStringBuilder { DataSource = path, FailIfMissing = true, Pooling = false }.ToString());
            conn.Open();
            return conn;
        }

        [Fact]
        public void After_a_power_cut_a_saved_bill_is_there_and_an_unsaved_write_is_not()
        {
            var x = _t.Stock();
            QaSeed.Sell(_t.Till(), x, 1);
            string copy;
            using (var conn = Db.Open())
            using (var tx = conn.BeginTransaction(System.Data.IsolationLevel.Serializable))
            {
                conn.Exec("UPDATE batches SET remaining_qty=0");
                conn.Exec("DELETE FROM bill_payments");
                copy = Snapshot();
                tx.Rollback();
            }
            using (var db = OpenFile(copy))
            {
                Assert.Equal("ok", db.Text("PRAGMA integrity_check"));
                Assert.Equal(1, db.Long("SELECT COUNT(*) FROM bills"));
                Assert.Equal(1, db.Long("SELECT COUNT(*) FROM bill_payments"));
                Assert.Equal(9, db.Long($"SELECT remaining_qty FROM batches WHERE id={x.Batch}"));
            }
        }

        [Fact]
        public void A_half_written_backup_status_file_does_not_stop_the_shop()
        {
            File.WriteAllText(Path.Combine(_t.DataDir, "backup_status.json"), "{\"state\":\"o");
            var owner = _t.Login("owner");
            Assert.Equal("never", (string)owner.Get("backup/status").Body["state"]);
            Assert.Equal(200, owner.Get("reports/daily-summary").Status);
            Assert.Equal("ok", (string)owner.Ok("backup/run")["state"]);
        }

        [Fact]
        public void A_truncated_backup_is_refused_and_the_shop_data_kept()
        {
            var x = _t.Stock();
            var status = _t.Login("owner").Ok("backup/run");
            string file = (string)status["file"];
            var bytes = File.ReadAllBytes(file);
            File.WriteAllBytes(file, bytes.Take(bytes.Length / 2).ToArray());
            _t.Stop();
            Assert.ThrowsAny<Exception>(() => Backup.Restore(_t.DataDir, file, _ => "1111"));
            _t.Restart();
            Assert.Equal(10, _t.Remaining(x));
        }
    }
}
