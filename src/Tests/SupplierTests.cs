using System.Linq;
using System.Threading.Tasks;
using Madara.Service;
using Madara.Shared;
using Newtonsoft.Json.Linq;
using Xunit;

namespace Madara.Tests
{
    /// <summary>Supplier dues, payments, returns (B-24, B-47) and receiving in packs (B-04).</summary>
    public class SupplierTests : System.IDisposable
    {
        private readonly TestService _t = new TestService();
        public void Dispose() => _t.Dispose();

        private static int Supplier(Session s, string name = "Lanka Distributors", int creditDays = 0)
            => (int)s.Ok("suppliers", new { name, credit_days = creditDays })["id"];

        private static int Item(Session s, string code, int packSize = 1)
            => (int)s.Ok("items", new { code, name = "Item " + code, pack_size = packSize })["id"];

        /// <summary>A confirmed GRN of one line; returns the GRN and batch ids.</summary>
        private (int Grn, int Batch) Receive(Session s, int supplier, int item, int qty, long cost, string invoice,
                                             int daysAgo = 0, int free = 0)
        {
            var made = s.Ok("grns", new
            {
                supplier_id = supplier, invoice_no = invoice, invoice_date = TestService.Date(-daysAgo),
                invoice_gross_cents = qty * cost, invoice_discount_cents = 0, invoice_total_cents = qty * cost,
                lines = new[] { new { item_id = item, batch_no = invoice, expiry_date = TestService.Date(300), ordered_qty = qty, received_qty = qty,
                                      free_qty = free, unit_cost_cents = cost, selling_price_cents = 2500, wholesale_price_cents = 2500 } }
            });
            s.Ok($"grns/{made["id"]}/confirm");
            return ((int)made["id"], (int)_t.Count($"SELECT id FROM batches WHERE batch_no='{invoice}'"));
        }

        private static JToken Account(Session s, int supplier)
            => s.Get("supplier-accounts").Body["suppliers"].Single(a => (int)a["id"] == supplier);

        private static object Payment(int supplier, long amount, params (int Grn, long Amount)[] against) => new
        {
            supplier_id = supplier, amount_cents = amount, method = "transfer",
            allocations = against.Select(a => new { grn_id = a.Grn, amount_cents = a.Amount }).ToArray()
        };

        private static object Back(int supplier, int batch, int qty, string reason = "damaged")
            => new { supplier_id = supplier, reason, lines = new[] { new { batch_id = batch, qty } } };

        [Fact]
        public void Outstanding_is_invoices_less_returns_less_payments()
        {
            var owner = _t.Login("owner");
            int supplier = Supplier(owner, creditDays: 30), item = Item(owner, "A");
            var old = Receive(owner, supplier, item, 100, 200, "OLD", daysAgo: 45);       // 200.00, 15 days overdue
            var soon = Receive(owner, supplier, item, 50, 200, "SOON", daysAgo: 27);      // 100.00, due in 3 days
            Receive(owner, supplier, item, 10, 200, "NEW", free: 5);                      // 20.00, free units cost nothing

            var a = Account(owner, supplier);
            Assert.Equal(32000, (long)a["outstanding_cents"]);
            Assert.Equal(20000, (long)a["overdue_cents"]);
            Assert.Equal(10000, (long)a["due_week_cents"]);

            // part against the newer invoice, the rest unallocated: that comes off the oldest due for "overdue"
            owner.Ok("supplier-payments", Payment(supplier, 9000, (soon.Grn, 4000)));
            var note = owner.Ok("supplier-returns", Back(supplier, old.Batch, 10));
            Assert.Equal(2000, (long)note["total_cents"]);
            Assert.Equal("SR000001", (string)note["sr_no"]);

            a = Account(owner, supplier);
            Assert.Equal(32000 - 9000 - 2000, (long)a["outstanding_cents"]);
            Assert.Equal(20000 - 5000 - 2000, (long)a["overdue_cents"]);
            Assert.Equal(6000, (long)a["due_week_cents"]);

            var statement = owner.Get($"suppliers/{supplier}/statement").Body;
            Assert.Equal(5, statement["entries"].Count());
            Assert.Equal(21000, (long)statement["entries"].Last()["balance_cents"]);
            Assert.Equal(7000, (long)statement["unallocated_cents"]);
            Assert.Equal(6000, (long)statement["invoices"].Single(i => (int)i["grn_id"] == soon.Grn)["open_cents"]);
            Assert.Equal(2, _t.Count("SELECT COUNT(*) FROM audit_log WHERE action IN ('supplier_payment','supplier_return')"));
        }

        [Fact]
        public void Invoice_value_and_due_date_can_be_given_and_unconfirmed_goods_are_not_owed()
        {
            var owner = _t.Login("owner");
            int supplier = Supplier(owner), item = Item(owner, "A");
            object Grn(long? value, string due, long discount = 0) => new
            {
                supplier_id = supplier, invoice_no = "I", invoice_date = TestService.Date(0), invoice_total_cents = value, due_date = due,
                extra_discount_cents = discount, invoice_gross_cents = 1000, invoice_discount_cents = discount,
                lines = new[] { new { item_id = item, batch_no = "B", expiry_date = TestService.Date(100), received_qty = 10,
                                      unit_cost_cents = 100, selling_price_cents = 150 } }
            };
            // a value the lines do not add up to is refused; with the invoice's discount it is accepted
            Assert.Equal("invoice_mismatch", owner.Post("grns", Grn(950, TestService.Date(-1))).Code);
            var made = owner.Ok("grns", Grn(950, TestService.Date(-1), 50));
            Assert.Equal(0, (long)Account(owner, supplier)["outstanding_cents"]);
            owner.Ok($"grns/{made["id"]}/confirm");
            Assert.Equal(950, (long)Account(owner, supplier)["outstanding_cents"]);
            Assert.Equal(950, (long)Account(owner, supplier)["overdue_cents"]);
            Assert.Equal(400, owner.Post("grns", Grn(-1, null)).Status);
            Assert.Equal(400, owner.Post("grns", Grn(1000, "31/12/2026")).Status);
        }

        [Fact]
        public void Payments_are_checked_and_cannot_overfill_an_invoice()
        {
            var owner = _t.Login("owner");
            int supplier = Supplier(owner), other = Supplier(owner, "Other"), item = Item(owner, "A");
            var grn = Receive(owner, supplier, item, 10, 100, "I1");

            Assert.Equal(400, owner.Post("supplier-payments", Payment(supplier, 0)).Status);
            Assert.Equal(400, owner.Post("supplier-payments", new { supplier_id = supplier, amount_cents = 5, method = "card" }).Status);
            Assert.Equal(400, owner.Post("supplier-payments", new { supplier_id = supplier, amount_cents = 5, method = "cheque" }).Status);
            Assert.Equal(400, owner.Post("supplier-payments", Payment(supplier, 100, (grn.Grn, 101))).Status);
            Assert.Equal(422, owner.Post("supplier-payments", Payment(other, 100, (grn.Grn, 100))).Status);
            owner.Ok("supplier-payments", new
            {
                supplier_id = supplier, amount_cents = 600, method = "cheque", cheque_no = "123456", cheque_date = TestService.Date(5),
                allocations = new[] { new { grn_id = grn.Grn, amount_cents = 600 } }
            });
            var over = owner.Post("supplier-payments", Payment(supplier, 500, (grn.Grn, 401)));
            Assert.Equal(422, over.Status);
            Assert.Equal("over_allocation", over.Code);
            Assert.Equal(1, _t.Count("SELECT COUNT(*) FROM supplier_payments"));
            Assert.Equal(400, (long)Account(owner, supplier)["outstanding_cents"]);
        }

        [Fact]
        public void Returned_units_leave_stock_and_reserved_ones_stay()
        {
            var owner = _t.Login("owner");
            int supplier = Supplier(owner), other = Supplier(owner, "Other"), item = Item(owner, "A");
            var grn = Receive(owner, supplier, item, 10, 100, "I1");
            var stock = (Item: item, grn.Batch);
            _t.Login("assistant", "A1").Ok("slips", new { lines = new[] { TestService.Line(stock, 4) } });

            var tooMany = owner.Post("supplier-returns", Back(supplier, grn.Batch, 7));
            Assert.Equal(409, tooMany.Status);
            Assert.Equal("insufficient_stock", tooMany.Code);
            Assert.Equal(422, owner.Post("supplier-returns", Back(other, grn.Batch, 1)).Status);
            Assert.Equal(400, owner.Post("supplier-returns", Back(supplier, grn.Batch, 1, "because")).Status);
            Assert.Equal(400, owner.Post("supplier-returns", Back(supplier, grn.Batch, 0)).Status);
            Assert.Equal(0, _t.Count("SELECT COUNT(*) FROM supplier_returns"));
            Assert.Equal(10, _t.Remaining(stock));

            var made = _t.Login("preparer", "P1").Ok("supplier-returns", Back(supplier, grn.Batch, 6, "recalled"));
            Assert.Equal(4, _t.Remaining(stock));
            Assert.Null((long?)made["total_cents"]);        // this preparer is not chosen, so sees no cost
            Assert.Equal(400, (long)Account(owner, supplier)["outstanding_cents"]);
            var again = owner.Get("supplier-returns/" + made["id"]).Body;
            Assert.Equal("recalled", (string)again["reason"]);
            Assert.Equal(600, (long)again["total_cents"]);
            Assert.Equal(6, (int)again["lines"][0]["qty"]);
        }

        [Fact]
        public void A_return_and_a_slip_cannot_both_take_the_last_units()
        {
            var owner = _t.Login("owner");
            var assistant = _t.Login("assistant", "A1");
            int supplier = Supplier(owner), item = Item(owner, "A");
            for (int i = 0; i < 8; i++)
            {
                var grn = Receive(owner, supplier, item, 1, 100, "R" + i);
                var stock = (Item: item, grn.Batch);
                var slip = Task.Run(() => assistant.Post("slips", new { lines = new[] { TestService.Line(stock) } }));
                var back = Task.Run(() => owner.Post("supplier-returns", Back(supplier, grn.Batch, 1)));
                Task.WaitAll(slip, back);

                Assert.Equal(1, new[] { slip.Result, back.Result }.Count(r => r.Status == 201));
                Assert.Equal(back.Result.Status == 201 ? 0 : 1, _t.Remaining(stock));
            }
        }

        [Theory]
        [InlineData(1000, 3, 333, 1)]       // 3.333..: down, one cent over
        [InlineData(1001, 2, 501, -1)]      // half a cent goes up
        [InlineData(2000, 3, 667, -1)]
        [InlineData(2500, 10, 250, 0)]
        public void Packs_become_units_with_the_unit_cost_rounded_half_up(long packCost, int size, long unitCost, long remainder)
        {
            var owner = _t.Login("owner");
            int supplier = Supplier(owner), item = Item(owner, "A", size);
            var made = owner.Ok("grns", new
            {
                supplier_id = supplier, invoice_no = "P", invoice_date = TestService.Date(0),
                invoice_gross_cents = packCost, invoice_discount_cents = 0, invoice_total_cents = packCost,
                lines = new[] { new { item_id = item, batch_no = "B", expiry_date = TestService.Date(100), packs = 1, free_packs = 1,
                                      pack_cost_cents = packCost, selling_price_cents = 900 } }
            });
            Assert.Equal(remainder, (long)made["rounding_cents"]);
            Assert.Equal(packCost, (long)made["invoice_total_cents"]);        // the supplier is owed by the pack
            owner.Ok($"grns/{made["id"]}/confirm");

            Assert.Equal(size * 2, _t.Count("SELECT remaining_qty FROM batches"));
            Assert.Equal(unitCost, _t.Count("SELECT cost_cents FROM batches"));
            Assert.Equal(size, _t.Count("SELECT pack_size FROM grn_lines"));
            Assert.Equal(packCost, (long)Account(owner, supplier)["outstanding_cents"]);
        }

        [Fact]
        public void Only_owner_and_preparer_see_dues_and_only_owner_pays()
        {
            var owner = _t.Login("owner");
            int supplier = Supplier(owner);
            foreach (var role in new[] { "assistant", "cashier", "pharmacist" })
            {
                var s = _t.Login(role, role);
                Assert.Equal(403, s.Get("supplier-accounts").Status);
                Assert.Equal(403, s.Get($"suppliers/{supplier}/statement").Status);
                Assert.Equal(403, s.Get($"suppliers/{supplier}/batches").Status);
                Assert.Equal(403, s.Get("supplier-returns/1").Status);
                Assert.Equal(403, s.Post("supplier-returns", Back(supplier, 1, 1)).Status);
                Assert.Equal(403, s.Post("supplier-payments", Payment(supplier, 100)).Status);
                Assert.Equal(403, s.Send("PATCH", "/api/v1/suppliers/" + supplier, new { name = "X" }).Status);
            }
            var preparer = _t.Login("preparer", "P1");
            Assert.Equal(200, preparer.Get("supplier-accounts").Status);
            Assert.Equal(403, preparer.Post("supplier-payments", Payment(supplier, 100)).Status);
            Assert.Equal(200, preparer.Send("PATCH", "/api/v1/suppliers/" + supplier, new { credit_days = 14, phone = "081" }).Status);
            Assert.Equal(14, (int)Account(preparer, supplier)["credit_days"]);
            Assert.Equal("Lanka Distributors", (string)Account(preparer, supplier)["name"]);
        }

        [Fact]
        public void An_older_database_is_upgraded_in_place()
        {
            var owner = _t.Login("owner");
            int supplier = Supplier(owner), item = Item(owner, "A");
            Receive(owner, supplier, item, 10, 100, "I1");
            _t.Sql("DROP TABLE supplier_payment_allocations");
            _t.Sql("DROP TABLE supplier_payments");
            foreach (var column in new[] { "suppliers.credit_days", "grns.invoice_total_cents", "grns.due_date", "grn_lines.packs",
                                           "grn_lines.pack_size", "grn_lines.pack_cost_cents", "supplier_returns.note" })
                _t.Sql($"ALTER TABLE {column.Split('.')[0]} DROP COLUMN {column.Split('.')[1]}");
            _t.Sql("PRAGMA user_version = 2");

            _t.Restart();

            Assert.Equal(TestService.LatestSchema, _t.Count("PRAGMA user_version"));
            // goods received before invoice values were kept are worth what their lines add up to
            Assert.Equal(1000, (long)Account(_t.Login("owner"), supplier)["outstanding_cents"]);
        }
    }
}
