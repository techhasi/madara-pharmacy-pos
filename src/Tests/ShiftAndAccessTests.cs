using System;
using System.IO;
using System.Linq;
using Madara.Service;
using Newtonsoft.Json.Linq;
using Xunit;
using static Madara.Tests.TestService;

namespace Madara.Tests
{
    public sealed class ShiftAndAccessTests : IDisposable
    {
        private readonly TestService _t = new TestService();
        public void Dispose() => _t.Dispose();

        private JObject Sell(Session cashier, (int Item, int Batch) x, long tendered)
        {
            var slip = _t.Login("assistant", "A").Ok("slips", new { lines = new[] { Line(x) } });
            return cashier.Ok("bills", new { slip_id = (int)slip["id"], payments = Cash(tendered) });
        }

        [Fact] public void Shift_cash_allows_for_change_and_cash_movements()
        {
            var x = _t.Stock();
            var c = _t.Login("cashier");
            int shift = (int)c.Ok("shifts/open", new { opening_cash_cents = 50000 })["id"];
            Assert.Equal(409, c.Post("shifts/open", new { opening_cash_cents = 0 }).Status);

            Sell(c, x, 3000);                                   // 25.00 sale, 30.00 tendered
            Assert.Equal(shift, (int)_t.Count("SELECT shift_id FROM bills"));
            c.Ok($"shifts/{shift}/cash-movements", new { type = "paid_in", amount_cents = 1000, reason = "float top-up" });
            c.Ok($"shifts/{shift}/cash-movements", new { type = "petty", amount_cents = 400, reason = "tea" });

            var summary = c.Get("reports/cashier-summary?shift_id=" + shift).Body;
            Assert.Equal(2500, (long)summary["cash_in_cents"]);
            Assert.Equal(1, (int)summary["bills_count"]);

            var close = c.Ok($"shifts/{shift}/close", new { counted_cash_cents = 53000 });
            Assert.Equal(53100, (long)close["expected_cash_cents"]);      // 500 + 25 + 10 - 4 rupees
            Assert.Equal(-100, (long)close["variance_cents"]);
            Assert.Equal(409, c.Post($"shifts/{shift}/close", new { counted_cash_cents = 1 }).Status);
            Assert.Equal(409, c.Post($"shifts/{shift}/cash-movements", new { type = "paid_in", amount_cents = 1, reason = "x" }).Status);
        }

        [Fact] public void Daily_summary_shows_cash_net_of_change()
        {
            var x = _t.Stock();
            Sell(_t.Till(), x, 5000);
            var r = _t.Login("owner").Get("reports/daily-summary").Body;
            Assert.Equal(1, (int)r["bills_count"]);
            Assert.Equal(2500, (long)r["net_cents"]);
            Assert.Equal(2500, (long)r["by_payment_method"].Single()["amount_cents"]);
            Assert.Equal("never", (string)r["backup_status"]["state"]);
        }

        [Theory]
        [InlineData("assistant", "PUT", "settings/expiry_alert_days")]
        [InlineData("cashier", "PUT", "settings/expiry_alert_days")]
        [InlineData("assistant", "GET", "users")]
        [InlineData("cashier", "GET", "reports/daily-summary")]
        [InlineData("assistant", "POST", "bills")]
        [InlineData("pharmacist", "POST", "bills")]
        [InlineData("cashier", "POST", "bills/1/cancel")]
        [InlineData("cashier", "POST", "bills/1/dispense")]
        [InlineData("assistant", "GET", "prescriptions/1")]
        [InlineData("cashier", "POST", "grns")]
        [InlineData("assistant", "GET", "reports/expiring-batches")]
        [InlineData("preparer", "POST", "backup/run")]
        public void Roles_are_enforced_and_denials_audited(string role, string method, string path)
        {
            var r = _t.Login(role).Send(method, "/api/v1/" + path, method == "GET" ? null : new { value = "1" });
            Assert.Equal(403, r.Status);
            Assert.Equal(1, _t.Count("SELECT COUNT(*) FROM audit_log WHERE action='auth_denied' AND user_id IS NOT NULL"));
        }

        [Theory]
        [InlineData("assistant", false)] [InlineData("pharmacist", false)] [InlineData("preparer", false)]
        [InlineData("cashier", false)] [InlineData("owner", true)]
        public void Only_the_owner_sees_cost_without_being_chosen(string role, bool sees)
        {
            var x = _t.Stock();
            var s = _t.Login(role);
            foreach (var path in new[] { $"items/{x.Item}", $"items/{x.Item}/batches", "items/search?q=Medicine&include_cost=true" })
                Assert.Equal(sees, s.Get(path).Body.ToString().Contains("cost_cents"));
        }

        [Fact] public void Search_matches_code_barcode_and_name_and_hides_inactive()
        {
            var x = _t.Stock(barcode: "4791234567890");
            var a = _t.Login("assistant");
            foreach (var q in new[] { "IT1", "4791234567890", "Med", "dicine 1" })
                Assert.Equal(1, (int)a.Get("items/search?q=" + q).Body["total"]);
            Assert.Equal(x.Item, (int)a.Get("items/search?q=4791234567890").Body["barcode_item_id"]);
            Assert.Equal(0, (int)a.Get("items/search?q=%25").Body["total"]);      // % is literal
            _t.Sql("UPDATE items SET active=0");
            Assert.Equal(0, (int)a.Get("items/search?q=IT1").Body["total"]);
        }

        [Fact] public void Login_locks_after_five_failures()
        {
            var s = _t.Anonymous();
            var bad = new { username = "cashier", pin = "0000", station = "T1" };
            for (int i = 0; i < 5; i++) Assert.Equal(401, s.Post("auth/login", bad).Status);
            var locked = s.Post("auth/login", new { username = "cashier", pin = Pins["cashier"], station = "T1" });
            Assert.Equal(403, locked.Status);
            Assert.Equal("locked", locked.Code);
            Assert.Equal(5, _t.Count("SELECT COUNT(*) FROM audit_log WHERE action='auth_login_fail'"));
        }

        [Fact] public void Failures_before_a_good_login_or_long_ago_do_not_count()
        {
            var s = _t.Anonymous();
            var bad = new { username = "cashier", pin = "0000", station = "T1" };
            for (int i = 0; i < 4; i++) s.Post("auth/login", bad);
            _t.Login("cashier");
            for (int i = 0; i < 4; i++) s.Post("auth/login", bad);
            _t.Login("cashier");
        }

        [Fact] public void Token_works_only_from_its_station_until_logout()
        {
            var s = _t.Login("assistant", "DESK1");
            var thief = _t.Anonymous("DESK2");
            thief.Token = s.Token;
            Assert.Equal(401, thief.Get("shifts/current").Status);
            Assert.Equal(200, s.Get("shifts/current").Status);
            Assert.Equal(204, s.Post("auth/logout").Status);
            Assert.Equal(401, s.Get("shifts/current").Status);
        }

        [Fact] public void Changing_a_user_signs_them_out_and_the_last_owner_stays()
        {
            var o = _t.Login("owner");
            var c = _t.Login("cashier");
            Assert.Equal(200, o.Send("PATCH", $"/api/v1/users/{c.UserId}", new { active = false }).Status);
            Assert.Equal(401, c.Get("shifts/current").Status);
            Assert.Equal(422, o.Send("PATCH", $"/api/v1/users/{o.UserId}", new { active = false }).Status);
            Assert.Equal(400, o.Post("users", new { username = "n", pin = "12", role = "cashier" }).Status);
            o.Ok("users", new { username = "nimal", display_name = "Nimal", pin = "246810", role = "cashier" });
            _t.Login("nimal", "T1", "246810");
        }

        [Fact] public void Pins_are_bcrypt_hashes()
            => Assert.Equal(5, _t.Count("SELECT COUNT(*) FROM users WHERE pin_hash LIKE '$2%$12$%'"));

        [Fact] public void Malformed_json_is_a_400()
            => Assert.Equal(400, _t.Anonymous().Send("POST", "/api/v1/auth/login", "{not json").Status);

        [Fact] public void Audit_log_cannot_be_edited()
        {
            _t.Login("owner");
            Assert.ThrowsAny<Exception>(() => _t.Sql("DELETE FROM audit_log"));
            Assert.ThrowsAny<Exception>(() => _t.Sql("UPDATE audit_log SET action='x'"));
        }

        [Fact] public void Patient_data_is_stored_encrypted_and_never_audited()
        {
            var a = _t.Login("assistant");
            int rx = (int)a.Ok("prescriptions", new { patient_name = "Kamala Perera", notes = "diabetic", slmc_no = "S9" })["id"];
            var raw = _t.Sql(db => (byte[])Db.Scalar(db, "SELECT patient_name_enc FROM prescriptions"));
            Assert.DoesNotContain("Kamala", System.Text.Encoding.UTF8.GetString(raw));

            var read = _t.Login("pharmacist").Get("prescriptions/" + rx).Body;
            Assert.Equal("Kamala Perera", (string)read["patient_name"]);
            Assert.Equal("diabetic", (string)read["notes"]);
            var list = _t.Login("owner").Get($"prescriptions?slmc_no=S9&from={Date(0)}&to={Date(0)}").Body;
            Assert.Single((JArray)list["prescriptions"]);
            Assert.DoesNotContain("Kamala", list.ToString());
            Assert.Equal(0, _t.Count("SELECT COUNT(*) FROM audit_log WHERE COALESCE(new_json,'') LIKE '%Kamala%' OR COALESCE(new_json,'') LIKE '%diabetic%'"));
        }

        [Fact] public void Altered_ciphertext_is_rejected()
        {
            var blob = Crypto.Encrypt("secret");
            Assert.Equal("secret", Crypto.Decrypt(blob));
            blob[20] ^= 1;
            Assert.ThrowsAny<Exception>(() => Crypto.Decrypt(blob));
        }

        [Fact] public void Data_key_is_protected_on_disk_and_can_move_to_a_new_pc()
        {
            string key = Path.Combine(_t.DataDir, "data.key");
            Assert.StartsWith("dpapi:", File.ReadAllText(key));
            var blob = Crypto.Encrypt("secret");
            string export = Path.Combine(_t.DataDir, "key.export");
            Crypto.ExportKey(export, "correct horse battery");

            string other = Path.Combine(_t.DataDir, "new-pc", "data.key");
            Crypto.InitOrGenerate(other);
            Assert.ThrowsAny<Exception>(() => Crypto.Decrypt(blob));
            Assert.ThrowsAny<Exception>(() => Crypto.ImportKey(export, "wrong passphrase", other));
            Crypto.ImportKey(export, "correct horse battery", other);
            Assert.Equal("secret", Crypto.Decrypt(blob));
        }

        [Fact] public void Expiry_report_uses_the_setting()
        {
            _t.Stock(expiryDays: 3);
            _t.Stock(expiryDays: 45);
            var p = _t.Login("pharmacist");
            Assert.Equal(3, (int)p.Get("reports/expiring-batches").Body["batches"].Single()["days_to_expiry"]);
            var o = _t.Login("owner");
            Assert.Equal(400, o.Send("PUT", "/api/v1/settings/expiry_alert_days", new { value = "soon" }).Status);
            Assert.Equal(200, o.Send("PUT", "/api/v1/settings/expiry_alert_days", new { value = "60" }).Status);
            Assert.Equal(2, ((JArray)p.Get("reports/expiring-batches").Body["batches"]).Count);
        }

        [Fact] public void Grn_keeps_expiry_dates_apart_and_confirms_once()
        {
            var x = _t.Stock(qty: 5, expiryDays: 100, discountBps: 700);
            var o = _t.Login("owner");
            var grn = o.Ok("grns", new
            {
                supplier_id = 1, invoice_no = "I2", invoice_date = Date(0),
                invoice_gross_cents = 6300, invoice_discount_cents = 0, invoice_total_cents = 6300,
                lines = new[] { new { item_id = x.Item, batch_no = "B1", expiry_date = Date(200), ordered_qty = 3, received_qty = 3,
                                      free_qty = 1, unit_cost_cents = 2100, selling_price_cents = 2600, wholesale_price_cents = 2500 } }
            });
            o.Ok($"grns/{grn["id"]}/confirm");
            Assert.Equal(409, o.Post($"grns/{grn["id"]}/confirm").Status);
            Assert.Equal(2, _t.Count($"SELECT COUNT(*) FROM batches WHERE item_id={x.Item}"));
            Assert.Equal(9, _t.Count($"SELECT SUM(remaining_qty) FROM batches WHERE item_id={x.Item}"));
            Assert.Equal(700, _t.Count($"SELECT allowed_discount_pct FROM item_prices WHERE item_id={x.Item} ORDER BY id DESC LIMIT 1"));
        }
    }
}
