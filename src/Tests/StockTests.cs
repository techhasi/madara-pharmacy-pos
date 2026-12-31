using System;
using System.Linq;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using Xunit;
using static Madara.Tests.TestService;

namespace Madara.Tests
{
    /// <summary>Product edit, stock adjustment, chosen staff and expiry bands.</summary>
    public sealed class StockTests : IDisposable
    {
        private readonly TestService _t = new TestService();
        public void Dispose() => _t.Dispose();

        private void Choose(int userId)
            => Assert.Equal(200, _t.Login("owner", "O9").Send("PATCH", "/api/v1/users/" + userId, new { can_manage_stock = true }).Status);

        private static object Adjust(int batch, string reason, int? counted = null, int? change = null, int? expected = null, string note = null)
            => new { batch_id = batch, reason, counted_qty = counted, qty_change = change, expected_qty = expected, note };

        private static Reply Post(Session s, params object[] lines) => s.Post("stock-adjustments", new { lines });

        private static Reply Put(Session s, int item, object body) => s.Send("PUT", "/api/v1/items/" + item, body);

        // ── who may ──────────────────────────────────────────────────────────

        [Theory]
        [InlineData("assistant")] [InlineData("preparer")] [InlineData("cashier")] [InlineData("pharmacist")]
        public void Only_chosen_staff_may_edit_and_adjust(string role)
        {
            var x = _t.Stock();
            var s = _t.Login(role);
            Assert.Equal(403, s.Get($"items/{x.Item}/details").Status);
            Assert.Equal(403, Put(s, x.Item, new { name = "No" }).Status);
            Assert.Equal(403, s.Get("stock-adjustments").Status);
            Assert.Equal(403, Post(s, Adjust(x.Batch, "counted", counted: 1)).Status);
            Assert.Equal(4, _t.Count("SELECT COUNT(*) FROM audit_log WHERE action='auth_denied'"));
            Assert.Equal(10, _t.Remaining(x));

            Choose(s.UserId);                   // takes effect without signing in again
            Assert.Equal(200, s.Get($"items/{x.Item}/details").Status);
            Assert.Equal(200, Put(s, x.Item, new { rack_location = "R1" }).Status);
            Assert.Equal(201, Post(s, Adjust(x.Batch, "counted", counted: 9)).Status);
            Assert.Equal(200, s.Get("stock-adjustments").Status);
            Assert.Equal(200, s.Get("items").Status);
            Assert.Contains("cost_cents", s.Get($"items/{x.Item}/batches").Body.ToString());
            Assert.True((bool)_t.Login(role, "T2").Get("healthz").Body["ok"]);
        }

        [Fact]
        public void The_owner_sets_the_flag_and_login_reports_it()
        {
            var owner = _t.Login("owner");
            int id = (int)owner.Ok("users", new { username = "nimal", role = "assistant", pin = "7777", can_manage_stock = true })["id"];
            var login = _t.Anonymous().Ok("auth/login", new { username = "nimal", pin = "7777", station = "T1" });
            Assert.True((bool)login["user"]["can_manage_stock"]);
            Assert.False((bool)owner.Send("PATCH", "/api/v1/users/" + id, new { can_manage_stock = false }).Body["can_manage_stock"]);
            Assert.Equal(403, _t.Login("cashier").Send("PATCH", "/api/v1/users/" + id, new { can_manage_stock = true }).Status);
            Assert.Equal(1, _t.Count("SELECT COUNT(*) FROM audit_log WHERE action='user_patch' AND old_json LIKE '%\"CanManageStock\":true%'"));
            Assert.Equal(401, _t.Anonymous().Get("stock-adjustments").Status);
        }

        [Fact]
        public void A_database_from_before_stock_adjustments_is_upgraded()
        {
            _t.Sql("DROP TABLE stock_adjustments");
            _t.Sql("ALTER TABLE users DROP COLUMN can_manage_stock");
            _t.Sql("DELETE FROM settings WHERE key='expiry_alert_bands'");
            _t.Sql("PRAGMA user_version = 2");
            _t.Restart();
            Assert.Equal(TestService.LatestSchema, _t.Count("PRAGMA user_version"));
            Assert.Equal(0, _t.Count("SELECT SUM(can_manage_stock) FROM users"));
            var x = _t.Stock();
            Assert.Equal(201, Post(_t.Login("owner"), Adjust(x.Batch, "damaged", change: -1)).Status);
            _t.Sql("PRAGMA user_version = 2");      // running it again does no harm
            _t.Restart();
            Assert.Equal(1, _t.Count("SELECT COUNT(*) FROM stock_adjustments"));
        }

        // ── product edit ─────────────────────────────────────────────────────

        [Fact]
        public void Edit_saves_every_field_and_audits_before_and_after()
        {
            var x = _t.Stock(barcode: "111");
            var owner = _t.Login("owner");
            var r = Put(owner, x.Item, new
            {
                name = "Panadol", generic_name = "Paracetamol", manufacturer = "GSK", rack_location = "A-3", unit_name = "tablet",
                pack_size = 12, min_stock = 5, max_stock = 100, expiry_notice_days = 60, is_non_returnable = true,
                barcodes = new[] { "222", " 333 ", "222" }
            });
            Assert.Equal(200, r.Status);
            var d = owner.Get($"items/{x.Item}/details").Body;
            Assert.Equal("Panadol|Paracetamol|GSK|A-3|tablet|12|5|100|60|True|True",
                string.Join("|", new[] { "name", "generic_name", "manufacturer", "rack_location", "unit_name", "pack_size", "min_stock",
                                         "max_stock", "expiry_notice_days", "is_non_returnable", "active" }.Select(k => d[k].ToString())));
            Assert.Equal("222,333", string.Join(",", d["barcodes"].Select(b => (string)b)));
            Assert.Equal(0, (int)owner.Get("items/search?q=111").Body["total"]);
            Assert.Equal(x.Item, (int)owner.Get("items/search?q=333").Body["barcode_item_id"]);
            Assert.Equal(1, _t.Count(@"SELECT COUNT(*) FROM audit_log WHERE action='item_update'
                                       AND old_json LIKE '%Medicine 1%' AND old_json LIKE '%111%' AND new_json LIKE '%Panadol%'"));
            // fields left out stay, and an empty list removes the barcodes
            Assert.Equal("Panadol", (string)Put(owner, x.Item, new { barcodes = new string[0] }).Body["name"]);
            Assert.Equal(0, _t.Count("SELECT COUNT(*) FROM item_barcodes"));
        }

        [Fact]
        public void A_barcode_belongs_to_one_item_and_a_refused_edit_changes_nothing()
        {
            var a = _t.Stock(barcode: "111");
            var b = _t.Stock(barcode: "222");
            var owner = _t.Login("owner");
            var r = Put(owner, b.Item, new { name = "Changed", barcodes = new[] { "222", "111" }, selling_price_cents = 9999 });
            Assert.Equal(409, r.Status);
            Assert.Equal("barcode_used", r.Code);
            Assert.Equal("Medicine 2", _t.Sql(c => Madara.Service.Db.Text(c, $"SELECT name FROM items WHERE id={b.Item}")));
            Assert.Equal(1, _t.Count($"SELECT COUNT(*) FROM item_prices WHERE item_id={b.Item}"));
            Assert.Equal(2, _t.Count("SELECT COUNT(*) FROM item_barcodes"));
            Assert.Equal(400, Put(owner, a.Item, new { name = " " }).Status);
            Assert.Equal(400, Put(owner, a.Item, new { pack_size = 0 }).Status);
            Assert.Equal(400, Put(owner, a.Item, new { min_stock = -1 }).Status);
            Assert.Equal(400, Put(owner, a.Item, new { selling_price_cents = 0 }).Status);
            Assert.Equal(400, Put(owner, a.Item, new { cost_cents = -5 }).Status);
            Assert.Equal(400, Put(owner, a.Item, new { allowed_discount_bps = 10001 }).Status);
            Assert.Equal(404, Put(owner, 999, new { name = "x" }).Status);
        }

        [Fact]
        public void A_price_change_adds_a_row_and_keeps_the_history()
        {
            var x = _t.Stock(price: 2500, cost: 2000);
            var owner = _t.Login("owner");
            Put(owner, x.Item, new { selling_price_cents = 2500, cost_cents = 2000 });
            Assert.Equal(1, _t.Count("SELECT COUNT(*) FROM item_prices"));      // nothing changed

            Assert.Equal(200, Put(owner, x.Item, new { selling_price_cents = 2750, allowed_discount_bps = 300 }).Status);
            Assert.Equal(2, _t.Count("SELECT COUNT(*) FROM item_prices"));
            Assert.Equal(2500, _t.Count("SELECT selling_price_cents FROM item_prices ORDER BY id LIMIT 1"));
            Assert.Equal(2750 + 2000 + 2500 + 300, _t.Count(
                "SELECT selling_price_cents+cost_cents+wholesale_price_cents+allowed_discount_pct FROM item_prices ORDER BY id DESC LIMIT 1"));
            Assert.Equal(2750, (long)owner.Get("items/" + x.Item).Body["selling_price_cents"]);
            // the counter may no longer sell at the old price
            var a = _t.Login("assistant");
            Assert.Equal(422, a.Post("slips", new { lines = new[] { Line(x, 1, 2500) } }).Status);
            Assert.Equal(201, a.Post("slips", new { lines = new[] { Line(x, 1, 2750) } }).Status);
        }

        [Fact]
        public void An_inactive_product_is_listed_only_under_inactive_and_can_come_back()
        {
            var x = _t.Stock();
            var owner = _t.Login("owner");
            Put(owner, x.Item, new { active = false });
            Assert.Equal(0, (int)owner.Get("items").Body["total"]);
            var list = owner.Get("items?filter=inactive").Body;
            Assert.Equal(1, (int)list["counts"]["inactive"]);
            Assert.Equal(x.Item, (int)list["items"].Single()["id"]);
            Put(owner, x.Item, new { active = true });
            Assert.Equal(1, (int)owner.Get("items").Body["total"]);
        }

        [Fact]
        public void A_new_product_can_be_saved_with_all_its_details_by_chosen_staff_only()
        {
            var body = new { code = "N1", name = "New", details = new { rack_location = "Z", min_stock = 4, selling_price_cents = 500, barcodes = new[] { "9", "8" } } };
            var preparer = _t.Login("preparer");
            Assert.Equal(403, preparer.Post("items", body).Status);
            Assert.Equal(0, _t.Count("SELECT COUNT(*) FROM items"));
            Choose(preparer.UserId);
            int id = (int)preparer.Ok("items", body)["id"];
            var d = preparer.Get($"items/{id}/details").Body;
            Assert.Equal("Z|4|500|2", $"{d["rack_location"]}|{d["min_stock"]}|{d["selling_price_cents"]}|{d["barcodes"].Count()}");
            Assert.Equal(403, _t.Login("cashier").Post("items", new { code = "N2", name = "No" }).Status);
        }

        // ── stock adjustment ─────────────────────────────────────────────────

        [Fact]
        public void Adjustment_records_before_after_reason_and_audit()
        {
            var x = _t.Stock(qty: 10);
            var owner = _t.Login("owner");
            Assert.Equal(201, Post(owner, Adjust(x.Batch, "counted", counted: 12)).Status);
            Assert.Equal(201, Post(owner, Adjust(x.Batch, "damaged", change: -2, note: "broken strip")).Status);
            Assert.Equal(10, _t.Remaining(x));
            var rows = owner.Get("stock-adjustments").Body["adjustments"];
            Assert.Equal("damaged|12|10|-2|broken strip|owner|Medicine 1",
                string.Join("|", new[] { "reason", "qty_before", "qty_after", "qty_change", "note", "user", "name" }.Select(k => rows[0][k].ToString())));
            Assert.Equal(2, rows.Count());
            Assert.Equal(2, _t.Count("SELECT COUNT(*) FROM audit_log WHERE action='stock_adjust' AND old_json IS NOT NULL AND new_json IS NOT NULL"));
        }

        [Fact]
        public void Adjustment_never_takes_held_units_and_a_bad_line_saves_nothing()
        {
            var x = _t.Stock(qty: 10);
            var y = _t.Stock(qty: 5);
            _t.Login("assistant").Ok("slips", new { lines = new[] { Line(x, 4) } });
            var owner = _t.Login("owner");

            var r = Post(owner, Adjust(y.Batch, "counted", counted: 1), Adjust(x.Batch, "recalled", change: -7));
            Assert.Equal(409, r.Status);
            Assert.Equal("below_reserved", r.Code);
            Assert.Equal(409, Post(owner, Adjust(x.Batch, "counted", counted: 3)).Status);
            Assert.Equal(409, Post(owner, Adjust(y.Batch, "counted", change: -6)).Status);
            Assert.Equal(400, Post(owner, Adjust(x.Batch, "lost", counted: 9)).Status);
            Assert.Equal(400, Post(owner, Adjust(x.Batch, "other", counted: 9)).Status);
            Assert.Equal(400, Post(owner, Adjust(x.Batch, "damaged", change: 1)).Status);
            Assert.Equal(400, Post(owner, Adjust(x.Batch, "counted", counted: 10)).Status);
            Assert.Equal(400, Post(owner, Adjust(x.Batch, "counted", counted: 9, change: -1)).Status);
            Assert.Equal(400, Post(owner, Adjust(x.Batch, "counted", counted: -1)).Status);
            Assert.Equal(400, Post(owner).Status);
            Assert.Equal(404, Post(owner, Adjust(999, "counted", counted: 1)).Status);
            Assert.Equal(10, _t.Remaining(x));
            Assert.Equal(5, _t.Remaining(y));
            Assert.Equal(0, _t.Count("SELECT COUNT(*) FROM stock_adjustments"));

            Assert.Equal(201, Post(owner, Adjust(x.Batch, "counted", counted: 4)).Status);      // exactly the held units
        }

        [Fact]
        public void An_expired_batch_can_be_written_off_and_an_empty_one_counted_again()
        {
            var x = _t.Stock(qty: 3, expiryDays: -2);
            var owner = _t.Login("owner");
            Assert.Equal(201, Post(owner, Adjust(x.Batch, "expired", counted: 0)).Status);
            Assert.Empty(owner.Get($"items/{x.Item}/batches?include_expired=true").Body["batches"]);
            Assert.Single(owner.Get($"items/{x.Item}/batches?include_expired=true&include_empty=true").Body["batches"]);
            Assert.Equal(201, Post(owner, Adjust(x.Batch, "other", change: 1, note: "found")).Status);
            Assert.Equal(1, _t.Remaining(x));
        }

        [Fact]
        public void Two_adjustments_of_one_batch_at_once_do_not_overwrite_each_other()
        {
            var owner1 = _t.Login("owner", "O1");
            var owner2 = _t.Login("owner", "O2");
            for (int round = 0; round < 5; round++)
            {
                var x = _t.Stock(qty: 10);
                var both = Task.WhenAll(Task.Run(() => Post(owner1, Adjust(x.Batch, "counted", counted: 8, expected: 10))),
                                        Task.Run(() => Post(owner2, Adjust(x.Batch, "counted", counted: 7, expected: 10)))).Result;
                Assert.Equal(new[] { 201, 409 }, both.Select(r => r.Status).OrderBy(s => s));
                Assert.Equal("stock_changed", both.Single(r => r.Status == 409).Code);

                var last = _t.Stock(qty: 1);
                var changes = Task.WhenAll(Task.Run(() => Post(owner1, Adjust(last.Batch, "damaged", change: -1))),
                                           Task.Run(() => Post(owner2, Adjust(last.Batch, "damaged", change: -1)))).Result;
                Assert.Equal(new[] { 201, 409 }, changes.Select(r => r.Status).OrderBy(s => s));
                Assert.Equal(0, _t.Remaining(last));
            }
        }

        [Fact]
        public void A_write_off_and_a_slip_cannot_both_take_the_last_unit()
        {
            var owner = _t.Login("owner", "O1");
            var assistant = _t.Login("assistant", "A1");
            for (int round = 0; round < 5; round++)
            {
                var x = _t.Stock(qty: 1);
                var both = Task.WhenAll(Task.Run(() => Post(owner, Adjust(x.Batch, "damaged", change: -1))),
                                        Task.Run(() => assistant.Post("slips", new { lines = new[] { Line(x) } }))).Result;
                Assert.Equal(1, both.Count(r => r.Status == 201));
                Assert.True(_t.Remaining(x) >= _t.Count($"SELECT COALESCE(SUM(qty),0) FROM stock_reservations WHERE batch_id={x.Batch} AND released_at IS NULL"));
            }
        }

        // ── expiry bands ─────────────────────────────────────────────────────

        [Fact]
        public void Expiry_bands_split_the_batches_and_follow_the_setting()
        {
            foreach (int days in new[] { 3, 30, 31, 90, 200, 400 }) _t.Stock(expiryDays: days);
            var p = _t.Login("pharmacist");
            string Days(string query) => string.Join(",", p.Get("reports/expiring-batches" + query).Body["batches"].Select(b => (int)b["days_to_expiry"]));

            Assert.Equal("3,30", Days(""));                     // the alert setting still applies without a band
            Assert.Equal("3,30", Days("?band=30"));
            Assert.Equal("31", Days("?band=60"));
            Assert.Equal("90", Days("?band=90"));
            Assert.Equal("", Days("?band=185"));
            Assert.Equal("200", Days("?band=365"));
            Assert.Equal("30:0:2,60:31:1,90:61:1,185:91:0,365:186:1", string.Join(",",
                p.Get("reports/expiring-batches").Body["bands"].Select(b => $"{b["days"]}:{b["from"]}:{b["count"]}")));
            Assert.Equal(400, p.Get("reports/expiring-batches?band=45").Status);
            Assert.Equal(403, _t.Login("assistant").Get("reports/expiring-batches?band=30").Status);

            var owner = _t.Login("owner");
            Assert.Equal(400, owner.Send("PUT", "/api/v1/settings/expiry_alert_bands", new { value = "30,abc" }).Status);
            Assert.Equal(200, owner.Send("PUT", "/api/v1/settings/expiry_alert_bands", new { value = "10,100" }).Status);
            Assert.Equal("30,31,90", Days("?band=100"));
        }

        [Fact]
        public void Expired_batches_on_the_shelf_are_listed_and_counted_as_the_dashboard_does()
        {
            var x = _t.Stock(qty: 4, expiryDays: -12);
            _t.Stock(expiryDays: -1);
            var gone = _t.Stock(expiryDays: -5);
            _t.Sql($"UPDATE batches SET remaining_qty=0 WHERE id={gone.Batch}");   // nothing left on the shelf
            _t.Stock(expiryDays: 0);                            // still sellable today
            // a second expired batch of one item: two rows, one item
            _t.Sql($@"INSERT INTO batches(item_id,batch_no,expiry_date,received_qty,remaining_qty,cost_cents)
                      SELECT item_id,'OLD2',date(expiry_date,'-1 day'),2,2,cost_cents FROM batches WHERE id={x.Batch}");
            var p = _t.Login("pharmacist");
            string Days(JToken body) => string.Join(",", body["batches"].Select(b => (int)b["days_to_expiry"]));

            var all = p.Get("reports/expiring-batches").Body;
            Assert.Equal("-13,-12,-1,0", Days(all));
            var only = p.Get("reports/expiring-batches?band=expired").Body;
            Assert.Equal("-13,-12,-1", Days(only));
            Assert.Equal(3, (int)only["expired"]["batches"]);
            Assert.Equal("0", Days(p.Get("reports/expiring-batches?band=30").Body));
            Assert.Equal(1, (int)all["bands"][0]["count"]);
            var dashboard = _t.Login("owner").Get("reports/dashboard").Body;
            Assert.Equal(2, (int)dashboard["expired_count"]);
            Assert.Equal(2, (int)all["expired"]["items"]);
        }
    }
}
