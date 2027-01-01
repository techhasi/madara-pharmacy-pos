using System;
using System.Linq;
using Newtonsoft.Json.Linq;
using Xunit;

namespace Madara.Tests
{
    /// <summary>Money entered by mistake is reversed, prescriptions and attendance removed: the owner only.</summary>
    public class ReversalTests : StaffTestBase
    {
        private static readonly object Why = new { reason = "entered by mistake" };
        private static string Today => DateTime.Today.ToString("yyyy-MM-dd");

        private int Supplier(Session owner, (int Item, int Batch) x, long cents)
        {
            int id = (int)owner.Ok("suppliers", new { name = "Reverse Traders" })["id"];
            var grn = owner.Ok("grns", new
            {
                supplier_id = id, invoice_no = "R1", invoice_date = Today,
                invoice_gross_cents = cents, invoice_discount_cents = 0, invoice_total_cents = cents,
                lines = new[] { new { item_id = x.Item, batch_no = "R", expiry_date = "2030-01-01", ordered_qty = 1, received_qty = 1, free_qty = 0, unit_cost_cents = cents, selling_price_cents = cents, wholesale_price_cents = cents } }
            });
            owner.Ok($"grns/{grn["id"]}/confirm");
            return id;
        }

        [Fact]
        public void A_reversed_supplier_payment_is_owed_again_and_stays_on_the_statement()
        {
            var x = T.Stock(qty: 1);
            var owner = T.Login("owner", "O1");
            int supplier = Supplier(owner, x, 10000);
            int grn = (int)T.Count("SELECT MAX(id) FROM grns");
            var paid = owner.Ok("supplier-payments", new { supplier_id = supplier, amount_cents = 4000, method = "cheque", cheque_no = "111", cheque_date = Today,
                                                           allocations = new[] { new { grn_id = grn, amount_cents = 4000 } } });
            owner.Get("cheques");
            string path = $"supplier-payments/{paid["id"]}/reverse";

            Assert.Equal(403, T.Login("preparer", "P1").Post(path, Why).Status);
            Assert.Equal(400, owner.Post(path, new { reason = "" }).Status);
            owner.Ok(path, Why);
            Assert.Equal(409, owner.Post(path, Why).Status);

            var statement = owner.Get($"suppliers/{supplier}/statement").Body;
            Assert.Equal(10000, (long)statement["supplier"]["outstanding_cents"]);
            Assert.Equal(10000, (long)statement["entries"].Last()["balance_cents"]);
            Assert.Equal("reversal", (string)statement["entries"].Last()["type"]);
            Assert.Equal(10000, (long)statement["invoices"].Single()["open_cents"]);
            Assert.Equal(1, T.Count("SELECT COUNT(*) FROM supplier_payments"));
            Assert.Equal("cancelled", (string)owner.Get("cheques").Body["cheques"].Single()["status"]);
            Assert.Equal(1, T.Count("SELECT COUNT(*) FROM audit_log WHERE action='supplier_payment_reverse'"));
        }

        [Fact]
        public void A_reversed_settlement_is_owed_again_and_leaves_the_open_drawer()
        {
            var x = T.Stock(qty: 10);
            var owner = T.Login("owner", "O1");
            var till = T.Till("C1");
            int customer = (int)owner.Ok("customers", new { name = "Ruwan", phone = "0771234567", consent_history = true })["id"];
            T.Sql($"UPDATE customers SET credit_allowed=1, credit_limit_cents=100000 WHERE id={customer}");
            T.Sql($"INSERT INTO customer_ledger(customer_id,type,amount_cents,by_user_id) VALUES({customer},'bill',9000,1)");
            var paid = till.Ok($"customers/{customer}/payments", new { amount_cents = 5000, method = "cash", request_id = Guid.NewGuid().ToString() });
            string path = $"customer-payments/{paid["id"]}/reverse";

            Assert.Equal(403, till.Post(path, Why).Status);
            owner.Ok(path, Why);

            var statement = owner.Get($"customers/{customer}/statement").Body;
            Assert.Equal(9000, (long)statement["closing_cents"]);
            Assert.Equal(9000, (long)statement["customer"]["balance_cents"]);
            Assert.Equal("reversal", (string)statement["entries"].Last()["type"]);
            Assert.Contains("reversed", (string)statement["entries"].Last()["details"]);
            Assert.Equal(0, T.Count("SELECT SUM(CASE WHEN type='paid_in' THEN amount_cents ELSE -amount_cents END) FROM cash_movements"));
        }

        [Fact]
        public void Reversed_deposits_and_cheques_leave_the_totals()
        {
            var owner = T.Login("owner", "O1");
            int account = (int)owner.Ok("bank-accounts", new { bank = "BOC", account_name = "Madara", account_no = "9" })["id"];
            int cheque = (int)owner.Ok("cheques", new { party = "A", cheque_no = "77", due_date = Today, amount_cents = 3000 })["id"];
            var deposit = owner.Ok("bank-deposits", new { account_id = account, date = Today, method = "cheque", cheque_ids = new[] { cheque } });
            Assert.Equal(409, owner.Post($"cheques/{cheque}/reverse", Why).Status);      // still in a deposit
            Assert.Equal(403, T.Till("C1").Post($"bank-deposits/{deposit["id"]}/reverse", Why).Status);

            owner.Ok($"bank-deposits/{deposit["id"]}/reverse", Why);
            Assert.Equal(0, (long)owner.Get("bank-accounts").Body["accounts"].Single()["deposited_cents"]);
            Assert.True((bool)owner.Get("bank-deposits").Body["deposits"].Single()["reversed"]);
            Assert.Equal("pending", (string)owner.Get("cheques").Body["cheques"].Single()["status"]);

            Assert.Equal(403, T.Till("C2").Post($"cheques/{cheque}/reverse", Why).Status);
            owner.Ok($"cheques/{cheque}/reverse", Why);
            var row = owner.Get("cheques").Body["cheques"].Single();
            Assert.Equal("cancelled", (string)row["status"]);
            Assert.Contains("Reversed: entered by mistake", (string)row["details"]);
            Assert.Equal(0, (long)owner.Get("cheques").Body["received_cents"]);
        }

        [Fact]
        public void A_deleted_prescription_is_erased_and_its_sale_still_opens()
        {
            var x = T.Stock(qty: 10);
            var owner = T.Login("owner", "O1");
            var till = T.Till("C1");
            var bill = (JObject)Sell(till, x);
            int id = (int)owner.Ok("prescriptions", new { patient_name = "Kamala Silva", doctor_name = "Dr Bandara", lines = new[] { new { item_id = x.Item, dose = "1", duration_days = 3 } } })["id"];
            T.Sql($"UPDATE slips SET prescription_id={id} WHERE id=(SELECT slip_id FROM bills WHERE id={bill["id"]})");

            Assert.Equal(403, T.Login("pharmacist", "D1").Post($"prescriptions/{id}/delete", Why).Status);
            Assert.Equal(400, owner.Post($"prescriptions/{id}/delete", new { reason = "kamala silva asked" }).Status);
            owner.Ok($"prescriptions/{id}/delete", Why);

            Assert.Empty(owner.Get("prescriptions").Body["prescriptions"]);
            Assert.Equal(404, owner.Get($"prescriptions/{id}").Status);
            Assert.True((bool)owner.Get($"bills/{bill["id"]}").Body["prescription_deleted"]);
            Assert.Equal(0, T.Count("SELECT COUNT(*) FROM prescription_lines"));
            Assert.Equal(1, T.Count("SELECT COUNT(*) FROM prescriptions WHERE length(patient_name_enc)=0 AND doctor_name IS NULL"));
            Assert.Equal(1, T.Count("SELECT COUNT(*) FROM audit_log WHERE action='prescription_delete'"));
            Assert.False(InAudit("Kamala"));
        }

        private static object NotPaid => new { status = "bounced", note = "no funds" };

        private static int ChequeId(Session owner, string number)
            => (int)owner.Get("cheques").Body["cheques"].Single(c => (string)c["cheque_no"] == number)["id"];

        private int PayLaterCustomer(Session owner)
        {
            int id = (int)owner.Ok("customers", new { name = "Ruwan", phone = "0771234567", consent_history = true })["id"];
            T.Sql($"UPDATE customers SET credit_allowed=1, credit_limit_cents=100000 WHERE id={id}");
            return id;
        }

        [Fact]
        public void A_settlement_cheque_not_paid_is_owed_again_once_and_only_owner_or_preparer_may_say_so()
        {
            var owner = T.Login("owner", "O1");
            var till = T.Till("C1");
            int customer = PayLaterCustomer(owner);
            T.Sql($"INSERT INTO customer_ledger(customer_id,type,amount_cents,by_user_id) VALUES({customer},'bill',9000,1)");
            var paid = till.Ok($"customers/{customer}/payments", new { amount_cents = 5000, method = "cheque", cheque_no = "C1", cheque_date = Today, bank = "BOC", request_id = Guid.NewGuid().ToString() });
            var preparer = T.Login("preparer", "P1");
            int cheque = ChequeId(preparer, "C1");
            string path = $"cheques/{cheque}/status";

            Assert.Equal(403, till.Post(path, NotPaid).Status);
            Assert.Equal(403, till.Get("cheques").Status);
            Assert.Equal(403, preparer.Post(path, new { status = "cancelled" }).Status);
            Assert.Equal(403, preparer.Get("bank-accounts").Status);
            Assert.Equal(400, preparer.Post(path, new { status = "bounced" }).Status);     // no reason
            Assert.Equal("customer", (string)preparer.Ok(path, NotPaid)["account"]);
            Assert.Equal(409, preparer.Post(path, NotPaid).Status);
            Assert.Equal(409, owner.Post($"customer-payments/{paid["id"]}/reverse", Why).Status);

            var statement = owner.Get($"customers/{customer}/statement").Body;
            Assert.Equal(9000, (long)statement["customer"]["balance_cents"]);
            Assert.Equal("reversal", (string)statement["entries"].Last()["type"]);
            Assert.Contains("Cheque not paid - no funds", (string)statement["entries"].Last()["details"]);
            Assert.Equal(1, T.Count("SELECT COUNT(*) FROM customer_payments"));
            Assert.Equal(1, T.Count("SELECT COUNT(*) FROM audit_log WHERE action='cheque_status'"));
            Assert.Equal(1, T.Count("SELECT COUNT(*) FROM audit_log WHERE action='customer_payment_reverse' AND new_json LIKE '%no funds%'"));
        }

        [Fact]
        public void A_bill_cheque_not_paid_goes_onto_the_account_and_cancelling_the_bill_takes_it_off()
        {
            var x = T.Stock(qty: 10);
            var owner = T.Login("owner", "O1");
            var till = T.Till("C1");
            int customer = PayLaterCustomer(owner);
            var slip = T.Login("assistant", "A1").Ok("slips", new { customer_id = customer, lines = new[] { TestService.Line(x, 2) } });
            var bill = till.Ok("bills", new { slip_id = (int)slip["id"], type = "retail", payments = new[] { new { method = "cheque", amount_cents = 5000, reference = "B1" } } });
            long Owed() => (long)owner.Get($"customers/{customer}/statement").Body["closing_cents"];
            Assert.Equal(0, Owed());

            Assert.Equal("customer", (string)owner.Ok($"cheques/{ChequeId(owner, "B1")}/status", NotPaid)["account"]);
            Assert.Equal(5000, Owed());
            Assert.Equal("Cheque not paid", (string)owner.Get($"customers/{customer}/statement").Body["entries"].Last()["details"]);

            owner.Ok($"bills/{bill["id"]}/cancel", new { reason = "goods back" });
            Assert.Equal(0, Owed());
        }

        [Fact]
        public void Our_cheque_not_paid_is_owed_to_the_supplier_again()
        {
            var x = T.Stock(qty: 1);
            var owner = T.Login("owner", "O1");
            int supplier = Supplier(owner, x, 10000);
            owner.Ok("supplier-payments", new { supplier_id = supplier, amount_cents = 4000, method = "cheque", cheque_no = "S1", cheque_date = Today });
            var preparer = T.Login("preparer", "P1");
            Assert.Equal("supplier", (string)preparer.Ok($"cheques/{ChequeId(preparer, "S1")}/status", NotPaid)["account"]);

            var statement = owner.Get($"suppliers/{supplier}/statement").Body;
            Assert.Equal(10000, (long)statement["supplier"]["outstanding_cents"]);
            Assert.Equal("reversal", (string)statement["entries"].Last()["type"]);
            Assert.Contains("Cheque not paid - no funds", (string)statement["entries"].Last()["details"]);
            Assert.Equal(1, T.Count("SELECT COUNT(*) FROM supplier_payments"));
        }

        [Fact]
        public void A_cheque_marked_bounced_before_is_owed_again_after_the_upgrade_and_only_once()
        {
            var owner = T.Login("owner", "O1");
            var till = T.Till("C1");
            int customer = PayLaterCustomer(owner);
            T.Sql($"INSERT INTO customer_ledger(customer_id,type,amount_cents,by_user_id) VALUES({customer},'bill',9000,1)");
            till.Ok($"customers/{customer}/payments", new { amount_cents = 5000, method = "cheque", cheque_no = "OLD1", cheque_date = Today, bank = "BOC", request_id = Guid.NewGuid().ToString() });
            owner.Get("cheques");
            T.Sql("UPDATE cheques SET status='bounced'");       // as the old version left it
            T.Restart();
            T.Restart();
            Assert.Equal(9000, T.Count($"SELECT SUM(amount_cents) FROM customer_ledger WHERE customer_id={customer}"));
            Assert.Equal(1, T.Count("SELECT COUNT(*) FROM reversals WHERE kind='customer_payment'"));
        }

        [Fact]
        public void Only_the_owner_removes_an_attendance_record()
        {
            var till = T.Till("C1");
            var owner = T.Login("owner", "O1");
            long id = T.Count("SELECT MIN(id) FROM attendance");

            Assert.Equal(403, till.Post($"attendance/{id}/delete", Why).Status);
            Assert.Equal(400, owner.Post($"attendance/{id}/delete", new { reason = " " }).Status);
            owner.Ok($"attendance/{id}/delete", Why);

            Assert.Equal(0, T.Count($"SELECT COUNT(*) FROM attendance WHERE id={id}"));
            Assert.Equal(1, T.Count("SELECT COUNT(*) FROM audit_log WHERE action='attendance_delete' AND old_json LIKE '%clock_in%'"));
        }
    }
}
