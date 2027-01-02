using System;
using System.Linq;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using Xunit;

namespace Madara.Tests
{
    /// <summary>Supplier bills paid in cash from the drawer (owner, 2027-01-02).</summary>
    public class CashierBillTests : IDisposable
    {
        private readonly TestService _t = new TestService();
        public void Dispose() => _t.Dispose();

        /// <summary>A confirmed goods received of 10 units at Rs 10, so Rs 100 is owed.</summary>
        private int Receive(Session owner, int supplier, string invoice, bool atCashier = true, long cost = 1000)
        {
            int item = (int)owner.Ok("items", new { code = "I" + invoice, name = "Item " + invoice })["id"];
            int grn = (int)owner.Ok("grns", new
            {
                supplier_id = supplier, invoice_no = invoice, invoice_date = TestService.Date(0),
                invoice_gross_cents = 10 * cost, invoice_discount_cents = 0, invoice_total_cents = 10 * cost,
                lines = new[] { new { item_id = item, batch_no = invoice, expiry_date = TestService.Date(300), ordered_qty = 10, received_qty = 10,
                                      free_qty = 0, unit_cost_cents = cost, selling_price_cents = 2500, wholesale_price_cents = 2500 } }
            })["id"];
            owner.Ok($"grns/{grn}/confirm", new { pay_at_cashier = atCashier });
            return grn;
        }

        private static int Supplier(Session owner) => (int)owner.Ok("suppliers", new { name = "Dinsu" })["id"];

        private static JArray Waiting(Session s) => (JArray)s.Get("cashier/supplier-bills").Body["bills"];

        private static Reply Pay(Session s, int grn, long amount, long due, string requestId = null)
            => s.Post($"cashier/supplier-bills/{grn}/pay", new { amount_cents = amount, due_cents = due, request_id = requestId });

        private static int Shift(Session s) => (int)s.Get("shifts/current").Body["id"];

        private static JObject Close(Session s, long counted) => s.Ok($"shifts/{Shift(s)}/close", new { counted_cash_cents = counted });

        private static long Owed(Session owner, int supplier)
            => (long)owner.Get("supplier-accounts").Body["suppliers"].Single(a => (int)a["id"] == supplier)["outstanding_cents"];

        [Fact]
        public void A_paid_bill_leaves_the_drawer_the_dues_and_shows_once_on_the_close()
        {
            var owner = _t.Login("owner");
            int supplier = Supplier(owner), grn = Receive(owner, supplier, "C1");
            Receive(owner, supplier, "LATER", atCashier: false);
            var cashier = _t.Till();
            cashier.Ok($"shifts/{Shift(cashier)}/cash-movements", new { type = "paid_in", amount_cents = 50000, reason = "float" });

            var bill = Assert.Single(Waiting(cashier));
            Assert.Equal(("Dinsu", "C1", TestService.Date(0), 10000L),
                ((string)bill["supplier"], (string)bill["invoice_no"], (string)bill["invoice_date"], (long)bill["due_cents"]));
            Assert.Equal(new[] { "due_cents", "grn_id", "invoice_date", "invoice_no", "supplier" },
                ((JObject)bill).Properties().Select(p => p.Name).OrderBy(n => n, StringComparer.Ordinal).ToArray());

            var paid = Pay(cashier, grn, 10000, 10000);
            Assert.Equal(201, paid.Status);
            Assert.Equal(0, (long)paid.Body["due_cents"]);
            Assert.Empty(Waiting(cashier));
            Assert.Equal(10000, Owed(owner, supplier));         // only the pay later bill
            Assert.Equal(1, _t.Count($"SELECT COUNT(*) FROM supplier_payments WHERE method='cash' AND amount_cents=10000 AND shift_id={Shift(cashier)}"));
            Assert.Equal(1, _t.Count($"SELECT COUNT(*) FROM supplier_payment_allocations WHERE grn_id={grn} AND amount_cents=10000"));
            Assert.Equal(1, _t.Count("SELECT COUNT(*) FROM cash_movements"));          // no paid out beside the payment
            var x = cashier.Get("reports/cashier-summary?shift_id=" + Shift(cashier)).Body;
            Assert.Equal(10000, (long)x["supplier_bills_cents"]);

            var close = Close(cashier, 40000);
            Assert.Equal(40000, (long)close["expected_cash_cents"]);
            Assert.Equal(0, (long)close["variance_cents"]);
            Assert.Equal(10000, (long)close["supplier_bills_cents"]);
            Assert.Equal(0, (long)close["paid_out_cents"]);

            var report = owner.Get($"reports/profit-loss?from={TestService.Date(0)}&to={TestService.Date(0)}").Body;
            Assert.Equal(0, (long)report["expenses_cents"]);
        }

        [Fact]
        public void Part_payment_leaves_the_rest_and_more_than_due_or_a_stale_due_is_refused()
        {
            var owner = _t.Login("owner");
            int supplier = Supplier(owner), grn = Receive(owner, supplier, "C1");
            var cashier = _t.Till();

            Assert.Equal((422, "over_allocation"), Refused(Pay(cashier, grn, 10001, 10000)));
            Assert.Equal(400, Pay(cashier, grn, 0, 10000).Status);
            Assert.Equal(201, Pay(cashier, grn, 4000, 10000).Status);
            Assert.Equal((409, "due_changed"), Refused(Pay(cashier, grn, 4000, 10000)));
            Assert.Equal(6000, (long)Waiting(cashier).Single()["due_cents"]);
            Assert.Equal(201, Pay(cashier, grn, 6000, 6000).Status);
            Assert.Equal((409, "already_paid"), Refused(Pay(cashier, grn, 1, 1)));
            Assert.Equal(0, Owed(owner, supplier));
        }

        [Fact]
        public void Money_already_paid_without_naming_the_invoice_is_not_paid_again_in_cash()
        {
            var owner = _t.Login("owner");
            int supplier = Supplier(owner), grn = Receive(owner, supplier, "C1");
            owner.Ok("supplier-payments", new { supplier_id = supplier, amount_cents = 7000, method = "transfer" });
            var cashier = _t.Till();
            Assert.Equal(3000, (long)Waiting(cashier).Single()["due_cents"]);
            Assert.Equal(422, Pay(cashier, grn, 10000, 3000).Status);
            owner.Ok("supplier-payments", new { supplier_id = supplier, amount_cents = 3000, method = "transfer" });
            Assert.Empty(Waiting(cashier));
        }

        /// <summary>Puts a goods received back in time, so that what follows was clearly after it.</summary>
        private void Age(int grn, int days) => _t.Sql($"UPDATE grns SET received_at=strftime('%Y-%m-%dT%H:%M:%fZ','now','-{days} day') WHERE id={grn}");

        private void Cheque(Session owner, int supplier, long amount)
            => owner.Ok("supplier-payments", new { supplier_id = supplier, amount_cents = amount, method = "cheque", cheque_no = "123", cheque_date = TestService.Date(0) });

        private void SendBack(Session owner, int supplier, string batch, int qty)
            => owner.Ok("supplier-returns", new { supplier_id = supplier, reason = "damaged",
                lines = new[] { new { batch_id = _t.Count($"SELECT id FROM batches WHERE batch_no='{batch}'"), qty } } });

        private (int Grn, long Due)[] Offered(Session s) => Waiting(s).Select(b => ((int)b["grn_id"], (long)b["due_cents"])).ToArray();

        [Fact]
        public void An_unnamed_cheque_comes_off_the_marked_bill_and_not_twice_off_the_old_one()
        {
            var owner = _t.Login("owner");
            int supplier = Supplier(owner);
            int later = Receive(owner, supplier, "A", atCashier: false), marked = Receive(owner, supplier, "B");
            Age(later, 2); Age(marked, 1);
            var cashier = _t.Till();
            Cheque(owner, supplier, 10000);

            Assert.Empty(Waiting(cashier));
            Assert.Equal((409, "already_paid"), Refused(Pay(cashier, marked, 10000, 10000)));
            Assert.Equal(10000, Owed(owner, supplier));
        }

        [Fact]
        public void An_unnamed_cheque_made_before_a_bill_arrived_paid_the_older_one()
        {
            var owner = _t.Login("owner");
            int supplier = Supplier(owner);
            Age(Receive(owner, supplier, "A", atCashier: false), 2);
            Cheque(owner, supplier, 13000);                 // pays A, Rs 30 over
            _t.Sql("UPDATE supplier_payments SET paid_at=strftime('%Y-%m-%dT%H:%M:%fZ','now','-1 day')");
            int marked = Receive(owner, supplier, "B");

            Assert.Equal(new[] { (marked, 7000L) }, Offered(_t.Till()));
        }

        [Fact]
        public void Goods_sent_back_lower_their_own_bill_first()
        {
            var owner = _t.Login("owner");
            int supplier = Supplier(owner);
            int older = Receive(owner, supplier, "C"), later = Receive(owner, supplier, "A", atCashier: false), marked = Receive(owner, supplier, "B");
            Age(older, 3); Age(later, 2); Age(marked, 1);
            var cashier = _t.Till();

            SendBack(owner, supplier, "A", 5);              // the pay later bill's goods
            Assert.Equal(new[] { (older, 10000L), (marked, 10000L) }, Offered(cashier).OrderBy(b => b.Grn).ToArray());
            SendBack(owner, supplier, "B", 4);
            Assert.Equal(new[] { (older, 10000L), (marked, 6000L) }, Offered(cashier).OrderBy(b => b.Grn).ToArray());
            SendBack(owner, supplier, "B", 6);
            Assert.Equal(new[] { (older, 10000L) }, Offered(cashier));
            Assert.Equal((409, "already_paid"), Refused(Pay(cashier, marked, 1, 1)));
            Assert.Equal(15000, Owed(owner, supplier));     // C in full and half of A
        }

        [Fact]
        public void No_open_shift_an_unmarked_bill_and_other_roles_are_refused()
        {
            var owner = _t.Login("owner");
            int supplier = Supplier(owner), grn = Receive(owner, supplier, "C1"), later = Receive(owner, supplier, "L1", atCashier: false);
            var cashier = _t.Login("cashier");

            var none = Pay(cashier, grn, 10000, 10000);
            Assert.Equal((409, "no_shift"), Refused(none));
            Assert.Contains("Open a shift first", none.Body.ToString());
            // another's open shift is not this one's drawer
            _t.Till("T2", "owner");
            Assert.Equal((409, "no_shift"), Refused(Pay(cashier, grn, 10000, 10000)));

            cashier = _t.Till();
            Assert.Equal((403, "not_for_cashier"), Refused(Pay(cashier, later, 10000, 10000)));
            Assert.Equal((403, "not_for_cashier"), Refused(Pay(cashier, 999, 10000, 10000)));
            foreach (var role in new[] { "assistant", "preparer", "pharmacist" })
            {
                var other = _t.Login(role, "R1");
                Assert.Equal(403, other.Get("cashier/supplier-bills").Status);
                Assert.Equal(403, Pay(other, grn, 10000, 10000).Status);
            }
            Assert.Equal(403, cashier.Post("supplier-payments", new { supplier_id = supplier, amount_cents = 100, method = "cash" }).Status);
            Assert.Equal(0, _t.Count("SELECT COUNT(*) FROM supplier_payments"));

            var both = owner.Post($"grns/{later}/confirm", new { pay_at_cashier = true, paid_now = new { method = "cash" } });
            Assert.Equal(400, both.Status);
        }

        [Fact]
        public void Two_cashiers_at_once_pay_a_bill_only_once()
        {
            var owner = _t.Login("owner");
            int supplier = Supplier(owner);
            var tills = new[] { _t.Till("T1"), _t.Till("T2", "owner") };
            for (int round = 0; round < 5; round++)
            {
                int grn = Receive(owner, supplier, "R" + round);
                var replies = tills.Select(t => Task.Run(() => Pay(t, grn, 10000, 10000))).ToArray();
                Task.WaitAll(replies);
                Assert.Equal(new[] { 201, 409 }, replies.Select(r => r.Result.Status).OrderBy(s => s).ToArray());
                Assert.Equal(1, _t.Count($"SELECT COUNT(*) FROM supplier_payment_allocations WHERE grn_id={grn}"));
            }
        }

        [Fact]
        public void A_retry_records_once_even_after_the_shift_is_closed()
        {
            var owner = _t.Login("owner");
            int supplier = Supplier(owner), grn = Receive(owner, supplier, "C1");
            var cashier = _t.Till();
            string id = Guid.NewGuid().ToString();
            var first = Pay(cashier, grn, 10000, 10000, id);
            var again = Pay(cashier, grn, 10000, 10000, id);
            Assert.Equal((int)first.Body["id"], (int)again.Body["id"]);
            Assert.NotNull((string)again.Body["already_saved_at"]);
            Assert.Equal((409, "request_reused"), Refused(Pay(cashier, grn, 500, 10000, id)));
            Close(cashier, 0);
            Assert.Equal(201, Pay(cashier, grn, 10000, 10000, id).Status);
            Assert.Equal(1, _t.Count("SELECT COUNT(*) FROM supplier_payments"));
        }

        [Fact]
        public void The_owner_reverses_it_while_the_shift_is_open_and_not_after()
        {
            var owner = _t.Login("owner");
            int supplier = Supplier(owner), grn = Receive(owner, supplier, "C1");
            var cashier = _t.Till();
            var reason = new { reason = "wrong bill" };
            var payment = Pay(cashier, grn, 10000, 10000).Body["id"];
            Assert.Equal(403, cashier.Post($"supplier-payments/{payment}/reverse", reason).Status);
            owner.Ok($"supplier-payments/{payment}/reverse", reason);
            Assert.Equal(10000, Owed(owner, supplier));
            Assert.Equal(10000, (long)Waiting(cashier).Single()["due_cents"]);
            Assert.Equal(0, (long)cashier.Get("reports/cashier-summary?shift_id=" + Shift(cashier)).Body["supplier_bills_cents"]);

            var second = Pay(cashier, grn, 2500, 10000).Body["id"];
            var close = Close(cashier, 0);
            Assert.Equal(-2500, (long)close["expected_cash_cents"]);
            Assert.Equal(2500, (long)close["supplier_bills_cents"]);
            Assert.Equal((409, "shift_closed"), Refused(owner.Post($"supplier-payments/{second}/reverse", reason)));
            Assert.Equal(7500, Owed(owner, supplier));
        }

        [Fact]
        public void A_database_from_before_gains_the_two_columns()
        {
            _t.Stop();
            using (var conn = new System.Data.SQLite.SQLiteConnection("Data Source=" + System.IO.Path.Combine(_t.DataDir, "madara.db")))
            {
                conn.Open();
                using (var command = conn.CreateCommand())
                {
                    command.CommandText = "DROP INDEX idx_grns_pay_at_cashier; DROP INDEX idx_supplier_payments_shift; ALTER TABLE supplier_payments DROP COLUMN shift_id; " +
                                          "ALTER TABLE grns DROP COLUMN pay_at_cashier";
                    command.ExecuteNonQuery();
                }
            }
            _t.Restart();
            var owner = _t.Login("owner");
            Receive(owner, Supplier(owner), "C1");
            Assert.Single(Waiting(_t.Till()));
        }

        private static (int, string) Refused(Reply r) => (r.Status, r.Code);
    }
}
