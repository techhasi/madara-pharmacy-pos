using System.Linq;
using Madara.Service;
using Newtonsoft.Json.Linq;
using Xunit;

namespace Madara.Tests
{
    /// <summary>Removing claim bills, suppliers and bank accounts: owner only, soft, audited.</summary>
    public class DeleteTests : StaffTestBase
    {
        private static object Claim(JObject bill) => new { bill_id = (int)bill["id"], patient_name = "Sunil Perera", patient_age = 57, doctor = "Dr Silva" };

        [Fact]
        public void Only_the_owner_deletes_a_claim_and_it_is_really_gone()
        {
            var x = T.Stock(qty: 10);
            var till = T.Till("C1");
            var owner = T.Login("owner", "O1");
            var bill = (JObject)Sell(till, x);
            var claim = till.Ok("claims", Claim(bill));
            string path = $"claims/{claim["id"]}";

            Assert.Equal(403, till.Post(path + "/delete", new { reason = "wrong patient" }).Status);
            Assert.Equal(400, owner.Post(path + "/delete", new { reason = " " }).Status);
            Assert.Equal(1, till.Get("claims").Body["claims"].Count());

            owner.Ok(path + "/delete", new { reason = "wrong patient" });

            Assert.Empty(till.Get("claims").Body["claims"]);
            Assert.Empty(till.Get("claims?q=" + claim["claim_no"]).Body["claims"]);
            Assert.Equal(404, till.Get(path).Status);
            Assert.Equal(404, till.Post(path + "/print").Status);
            Assert.Equal(404, owner.Post(path + "/delete", new { reason = "again" }).Status);
            Assert.Equal(0, T.Count("SELECT COUNT(*) FROM insurance_claims"));
            Assert.Equal(1, T.Count("SELECT COUNT(*) FROM audit_log WHERE action='claim_delete'"));
            string audit = (string)T.Sql(c => c.Text("SELECT new_json FROM audit_log WHERE action='claim_delete'"));
            Assert.Equal(new[] { "bill_id", "reason" }, JObject.Parse(audit).Properties().Select(p => p.Name).OrderBy(n => n));
            Assert.False(InAudit("Sunil Perera"));
            Assert.False(InAudit("Dr Silva"));

            // the bill may be claimed again, under a new number
            Assert.Equal("CL000002", (string)till.Ok("claims", Claim(bill))["claim_no"]);
            Assert.Equal(409, till.Post("claims", Claim(bill)).Status);
        }

        [Fact]
        public void A_supplier_is_removed_only_by_the_owner_and_only_when_nothing_is_open()
        {
            var owner = T.Login("owner", "O1");
            int id = (int)owner.Ok("suppliers", new { name = "Gone Traders" })["id"];
            var preparer = T.Login("preparer", "P1");
            Assert.Equal(403, preparer.Post($"suppliers/{id}/deactivate").Status);

            T.Sql($"INSERT INTO purchase_orders(supplier_id,status,created_by) VALUES({id},'sent',1)");
            Assert.Equal(409, owner.Post($"suppliers/{id}/deactivate").Status);
            T.Sql("UPDATE purchase_orders SET status='cancelled'");

            owner.Ok($"suppliers/{id}/deactivate");
            bool Listed(string path, string list) => owner.Get(path).Body[list].Any(s => (int)s["id"] == id);
            Assert.False(Listed("suppliers", "suppliers"));
            Assert.False(Listed("supplier-accounts", "suppliers"));
            Assert.Equal(200, owner.Get($"suppliers/{id}/statement").Status);
            Assert.Equal(422, owner.Post("supplier-payments", new { supplier_id = id, amount_cents = 100, method = "cash" }).Status);
            Assert.Equal(1, T.Count("SELECT COUNT(*) FROM audit_log WHERE action='supplier_deactivate'"));

            Assert.Equal(id, (int)owner.Ok("suppliers", new { name = "gone traders" })["id"]);
            Assert.True(Listed("suppliers", "suppliers"));
        }

        [Fact]
        public void A_removed_bank_account_keeps_its_deposits_and_takes_no_more()
        {
            var owner = T.Login("owner", "O1");
            var account = new { bank = "BOC", branch = "Kuliyapitiya", account_name = "Madara", account_no = "123" };
            int id = (int)owner.Ok("bank-accounts", account)["id"];
            var deposit = new { account_id = id, date = System.DateTime.Today.ToString("yyyy-MM-dd"), method = "cash", amount_cents = 5000 };
            owner.Ok("bank-deposits", deposit);
            Assert.Equal(403, T.Till("C1").Post($"bank-accounts/{id}/deactivate").Status);

            owner.Ok($"bank-accounts/{id}/deactivate");

            Assert.Empty(owner.Get("bank-accounts").Body["accounts"]);
            Assert.Equal(1, owner.Get("bank-deposits").Body["deposits"].Count());
            Assert.Equal(422, owner.Post("bank-deposits", deposit).Status);
            Assert.Equal(1, T.Count("SELECT COUNT(*) FROM audit_log WHERE action='bank_account_deactivate'"));
            Assert.Equal(id, (int)owner.Ok("bank-accounts", account)["id"]);
            Assert.Equal(1, owner.Get("bank-accounts").Body["accounts"].Count());
        }

        [Fact]
        public void A_fully_returned_bill_gets_no_claim()
        {
            var x = T.Stock(qty: 10);
            var till = T.Till("C1");
            var bill = (JObject)Sell(till, x, 2);
            object Back() => new { original_bill_id = (int)bill["id"], reason = "back", lines = new[] { new { item_id = x.Item, batch_id = x.Batch, qty = 1, return_stock = true } } };
            var owner = T.Login("owner", "O1");
            owner.Ok("credit-notes", Back());
            Assert.False((bool)owner.Get("bills/" + bill["id"]).Body["fully_returned"]);
            var part = till.Ok("claims", Claim(bill));
            owner.Ok($"claims/{part["id"]}/delete", new { reason = "again" });

            owner.Ok("credit-notes", Back());

            var refused = till.Post("claims", Claim(bill));
            Assert.Equal(409, refused.Status);
            Assert.Contains("returned", refused.Body.ToString());
            Assert.True((bool)owner.Get("bills/" + bill["id"]).Body["fully_returned"]);
        }


        [Fact]
        public void A_delete_reason_cannot_name_the_patient_or_doctor()
        {
            var x = T.Stock(qty: 10);
            var till = T.Till("C1");
            var owner = T.Login("owner", "O1");
            var claim = till.Ok("claims", Claim((JObject)Sell(till, x)));
            foreach (var reason in new[] { "  wrong: SUNIL PERERA ", "dr silva asked" })
            {
                var refused = owner.Post($"claims/{claim["id"]}/delete", new { reason });
                Assert.Equal(400, refused.Status);
                Assert.Contains("out of the reason", refused.Body.ToString());
            }
            Assert.Equal(1, T.Count("SELECT COUNT(*) FROM insurance_claims"));
            Assert.Equal(0, T.Count("SELECT COUNT(*) FROM audit_log WHERE action='claim_delete'"));
        }

        [Fact]
        public void Copies_of_a_deleted_claim_stay_in_the_exceptions_report()
        {
            var x = T.Stock(qty: 10);
            var till = T.Till("C1");
            var owner = T.Login("owner", "O1");
            var claim = till.Ok("claims", Claim((JObject)Sell(till, x)));
            till.Ok($"claims/{claim["id"]}/print");
            till.Ok($"claims/{claim["id"]}/print");
            owner.Ok($"claims/{claim["id"]}/delete", new { reason = "made twice" });

            string report = owner.Get("reports/exceptions").Body.ToString();
            Assert.Contains("CL000001", report);
            Assert.Contains("Claim bill printed again (copy) - claim deleted", report);
        }

        [Fact]
        public void A_claim_never_printed_cannot_be_printed_once_all_is_returned()
        {
            var x = T.Stock(qty: 10);
            var till = T.Till("C1");
            var bill = (JObject)Sell(till, x, 1);
            var claim = till.Ok("claims", Claim(bill));
            T.Login("owner", "O1").Ok("credit-notes", new { original_bill_id = (int)bill["id"], reason = "back", lines = new[] { new { item_id = x.Item, batch_id = x.Batch, qty = 1, return_stock = true } } });

            Assert.True((bool)till.Get($"claims/{claim["id"]}").Body["fully_returned"]);
            Assert.Equal(409, till.Post($"claims/{claim["id"]}/print").Status);
            Assert.Equal(0, T.Count("SELECT print_count FROM insurance_claims"));
        }

        [Fact]
        public void A_waiting_goods_receipt_holds_the_supplier_and_a_restore_keeps_what_was_not_typed()
        {
            var x = T.Stock(qty: 1);
            var owner = T.Login("owner", "O1");
            int id = (int)owner.Ok("suppliers", new { name = "Kept Traders", phone = "0112", address = "Kandy", credit_days = 30, cheque_payee = "Kept", credit_limit_cents = 5000 })["id"];
            var grn = owner.Ok("grns", new
            {
                supplier_id = id, invoice_no = "I1", invoice_date = System.DateTime.Today.ToString("yyyy-MM-dd"),
                invoice_gross_cents = 100, invoice_discount_cents = 0, invoice_total_cents = 100,
                lines = new[] { new { item_id = x.Item, batch_no = "Z", expiry_date = "2030-01-01", ordered_qty = 1, received_qty = 1, free_qty = 0, unit_cost_cents = 100, selling_price_cents = 200, wholesale_price_cents = 200 } }
            });
            var held = owner.Post($"suppliers/{id}/deactivate");
            Assert.Equal(409, held.Status);
            Assert.Contains("waiting to be confirmed", held.Body.ToString());

            // left over from before this rule: the supplier gone with a receipt still waiting
            T.Sql($"UPDATE suppliers SET active=0 WHERE id={id}");
            Assert.Equal(409, owner.Post($"grns/{grn["id"]}/confirm").Status);
            Assert.Equal(1, T.Count("SELECT COUNT(*) FROM grns WHERE status='pending'"));

            owner.Ok("suppliers", new { name = "Kept Traders", phone = "", credit_days = 0 });
            Assert.Equal(1, T.Count($"SELECT COUNT(*) FROM suppliers WHERE id={id} AND active=1 AND phone='0112' AND address='Kandy' AND credit_days=30 AND cheque_payee='Kept' AND credit_limit_cents=5000"));
            Assert.Equal(1, T.Count("SELECT COUNT(*) FROM audit_log WHERE action='supplier_restore' AND old_json LIKE '%0112%'"));
        }
        [Fact]
        public void A_database_from_user_version_16_gains_the_bank_account_flag()
        {
            T.Sql("DROP TABLE bank_accounts");
            T.Sql("CREATE TABLE bank_accounts (id INTEGER PRIMARY KEY, bank TEXT NOT NULL, branch TEXT, account_name TEXT NOT NULL, account_no TEXT NOT NULL, created_by INTEGER NOT NULL, created_at TEXT, UNIQUE (bank, account_no))");
            T.Sql("INSERT INTO bank_accounts(bank,account_name,account_no,created_by) VALUES('BOC','Madara','1',1)");
            T.Sql("PRAGMA user_version = 16");
            T.Restart();
            T.Restart();        // a second start changes nothing
            Assert.Equal(1, T.Count("SELECT COUNT(*) FROM bank_accounts WHERE active=1"));
            Assert.Equal(TestService.LatestSchema, (int)T.Count("PRAGMA user_version"));
        }
    }
}
