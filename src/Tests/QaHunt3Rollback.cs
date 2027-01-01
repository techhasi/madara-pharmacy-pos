using System;
using System.Collections.Generic;
using System.Linq;
using Madara.Service;
using Newtonsoft.Json.Linq;
using Xunit;
using Xunit.Abstractions;

namespace Madara.Tests
{
    /// <summary>
    /// Hunt 3: every write of every request is made to fail in turn. A trigger on every table counts the writes and
    /// aborts the n-th one; after a failed request the database must be exactly as it was.
    /// </summary>
    public class QaHunt3Rollback : IDisposable
    {
        private readonly TestService _t = new TestService();
        private readonly Session _owner, _cashier;
        private readonly ITestOutputHelper _out;

        public QaHunt3Rollback(ITestOutputHelper output)
        {
            _out = output;
            _owner = _t.Till("OWN", "owner");
            _cashier = _t.Till();
        }

        public void Dispose() => _t.Dispose();

        private void Arm()
        {
            _t.Sql("CREATE TABLE fuse(n INTEGER NOT NULL)");
            _t.Sql("INSERT INTO fuse VALUES(0)");
            _t.Sql(c =>
            {
                foreach (var table in Hunt3.Tables(c))
                    foreach (var op in new[] { "INSERT", "UPDATE", "DELETE" })
                        c.Exec($@"CREATE TRIGGER fuse_{table}_{op} BEFORE {op} ON ""{table}""
                                  BEGIN UPDATE fuse SET n=n-1; SELECT RAISE(ABORT,'power') FROM fuse WHERE n=0; END");
                return 0;
            });
        }

        private List<string> Now() => _t.Sql(Hunt3.Dump);

        /// <summary>Runs the request failing at write 1, 2, 3... until it goes through, and returns its answer.</summary>
        private JObject Cut(string name, Func<Reply> request)
        {
            var before = Now();
            for (int n = 1; n < 200; n++)
            {
                _t.Sql("UPDATE fuse SET n=" + n);
                var reply = request();
                _t.Sql("UPDATE fuse SET n=0");
                if (reply.Status < 300)
                {
                    _out.WriteLine($"{name}: {n - 1} writes");
                    Assert.True(n > 1, name + " wrote nothing, so nothing was tested");
                    Hunt3.AssertSound(_t, name);
                    return reply.Body;
                }
                Assert.True(reply.Status == 500, $"{name} at write {n}: {reply.Status} {reply.Body}");
                var after = Now();
                var changed = after.Except(before).Concat(before.Except(after)).ToList();
                Assert.True(changed.Count == 0, $"{name} failing at write {n} left behind: {string.Join(" // ", changed.Take(6))}");
            }
            throw new Exception(name + " never went through");
        }

        private JObject Post(Session s, string path, object body = null) => Cut(path, () => s.Post(path, body));
        private JObject Put(Session s, string path, object body) => Cut("PUT " + path, () => s.Send("PUT", "/api/v1/" + path, body));
        private JObject Patch(Session s, string path, object body) => Cut("PATCH " + path, () => s.Send("PATCH", "/api/v1/" + path, body));

        [Fact]
        public void No_counter_request_is_ever_half_written()
        {
            var a = _t.Stock(qty: 20);
            var b = _t.Stock(qty: 20);
            _owner.Send("PUT", "/api/v1/settings/loyalty_cents_per_point", new { value = "1000" });
            _owner.Send("PUT", "/api/v1/settings/loyalty_point_value_cents", new { value = "100" });
            Arm();

            var customer = (int)Post(_owner, "customers", new { name = "C", phone = "0771234567", consent_history = true })["id"];
            Put(_owner, "customers/" + customer, new { credit_allowed = true, credit_limit_cents = 1_000_000 });

            var slip = Post(_cashier, "slips", new { lines = new[] { TestService.Line(a, 3), TestService.Line(b, 2) }, customer_id = customer });
            var bill = Post(_cashier, "bills", new
            {
                slip_id = (int)slip["id"],
                payments = new object[] { new { method = "cash", amount_cents = 6500 }, new { method = "credit", amount_cents = 6000 } }
            });
            int billId = (int)bill["id"];
            slip = Post(_cashier, "slips", new { lines = new[] { TestService.Line(a, 1) }, customer_id = customer });
            var second = Post(_cashier, "bills", new
            {
                slip_id = (int)slip["id"], discount_type = "loyalty", discount_value = 1, payments = TestService.Cash(2500)
            });

            var note = Post(_cashier, "credit-notes", new
            {
                original_bill_id = billId, reason = "r",
                lines = new[] { new { item_id = a.Item, batch_id = a.Batch, qty = 2, unit_price_cents = 2500, return_stock = true } }
            });
            int noteId = (int)note["id"];
            Post(_cashier, $"credit-notes/{noteId}/apply-to-account");
            Post(_cashier, $"customers/{customer}/payments", new { amount_cents = 500, method = "cash", request_id = Guid.NewGuid() });
            Post(_owner, $"bills/{(int)second["id"]}/cancel", new { reason = "r", return_to_stock = true });

            slip = Post(_cashier, "slips", new { lines = new[] { TestService.Line(b, 1) } });
            bill = Post(_cashier, "bills", new { slip_id = (int)slip["id"], payments = TestService.Cash(2500) });
            note = Post(_cashier, "credit-notes", new
            {
                original_bill_id = (int)bill["id"], reason = "r",
                lines = new[] { new { item_id = b.Item, batch_id = b.Batch, qty = 1, unit_price_cents = 2500, return_stock = true } }
            });
            Post(_cashier, $"credit-notes/{(int)note["id"]}/refunds", new { amount_cents = 2500, request_id = Guid.NewGuid() });
            Post(_owner, $"bills/{billId}/dispense");
            Post(_cashier, $"bills/{billId}/reprint");

            var held = Post(_cashier, "slips", new { lines = new[] { TestService.Line(a, 2) }, hold = true });
            Post(_cashier, $"holds/{(int)held["id"]}/resume");
            var taken = Post(_cashier, "slips", new { lines = new[] { TestService.Line(a, 1) }, resumed_slip_id = (int)held["id"] });
            Post(_cashier, $"slips/{(int)taken["id"]}/cancel", new { reason = "r" });
            held = Post(_cashier, "slips", new { lines = new[] { TestService.Line(a, 2) }, hold = true });
            Post(_cashier, $"holds/{(int)held["id"]}/discard");

            int shift = (int)_t.Count($"SELECT id FROM shifts WHERE closed_at IS NULL AND opened_by={_cashier.UserId}");
            Post(_cashier, $"shifts/{shift}/cash-movements", new { type = "petty", amount_cents = 100, reason = "tea" });
            Post(_cashier, $"shifts/{shift}/close", new { counted_cash_cents = 100 });
            Post(_cashier, "shifts/open", new { opening_cash_cents = 100 });
            Post(_cashier, "quotations", new { lines = new[] { new { item_id = a.Item, qty = 2 } } });
            Post(_owner, $"customers/{customer}/payments", new { amount_cents = _t.Count("SELECT SUM(amount_cents) FROM customer_ledger"), method = "cheque", cheque_no = "1", request_id = Guid.NewGuid() });
            Post(_owner, $"customers/{customer}/anonymise");
        }

        [Fact]
        public void No_stock_or_supplier_request_is_ever_half_written()
        {
            var a = _t.Stock(qty: 20, cost: 1000);
            int supplier = (int)_t.Count("SELECT MIN(id) FROM suppliers");
            Arm();

            Post(_owner, "suppliers", new { name = "Second" });
            Patch(_owner, "suppliers/" + supplier, new { phone = "0112000000" });
            var item = (int)Post(_owner, "items", new
            {
                code = "N1", name = "New", barcode = "123456", allowed_discount_bps = 100,
                details = new { rack_location = "R1", selling_price_cents = 500, barcodes = new[] { "123456", "777" } }
            })["id"];
            Put(_owner, "items/" + item, new { name = "Renamed", barcodes = new[] { "888" }, selling_price_cents = 600 });

            var po = (int)Post(_owner, "purchase-orders", new { supplier_id = supplier, lines = new[] { new { item_id = a.Item, qty = 8 } } })["id"];
            Put(_owner, "purchase-orders/" + po, new { supplier_id = supplier, note = "n", lines = new[] { new { item_id = a.Item, qty = 10 }, new { item_id = item, qty = 2 } } });
            Post(_owner, $"purchase-orders/{po}/send");
            var grn = (int)Post(_owner, "grns", new
            {
                supplier_id = supplier, invoice_no = "X1", invoice_date = TestService.Date(0), purchase_order_id = po,
                invoice_gross_cents = 8000, invoice_discount_cents = 0, invoice_total_cents = 8000,
                lines = new[]
                {
                    new { item_id = a.Item, batch_no = "B1", expiry_date = TestService.Date(365), ordered_qty = 4, received_qty = 4, free_qty = 1,
                          unit_cost_cents = 1000, selling_price_cents = 2500, wholesale_price_cents = 2500, supplier_code = "S-A" },
                    new { item_id = item, batch_no = "Z", expiry_date = TestService.Date(100), ordered_qty = 4, received_qty = 4, free_qty = 0,
                          unit_cost_cents = 1000, selling_price_cents = 1500, wholesale_price_cents = 1500, supplier_code = "S-Z" },
                }
            })["id"];
            Post(_owner, $"grns/{grn}/confirm", new { paid_now = new { method = "cheque", cheque_no = "55" } });
            Post(_owner, $"purchase-orders/{po}/close");
            Post(_owner, "supplier-payments", new { supplier_id = supplier, amount_cents = 700, method = "cash", allocations = new[] { new { grn_id = 1, amount_cents = 700 } } });
            Post(_owner, "supplier-returns", new { supplier_id = supplier, reason = "damaged", lines = new[] { new { batch_id = a.Batch, qty = 2 } } });
            Post(_owner, "stock-adjustments", new { lines = new[] { new { batch_id = a.Batch, qty_change = -1, reason = "damaged", note = "n" } } });
            Post(_owner, "free-stock", new { item_id = a.Item, batch_no = "FREE", expiry_date = TestService.Date(300), qty = 3, supplier_id = supplier });
            Post(_owner, "free-stock", new { item_id = a.Item, batch_no = "B1", expiry_date = TestService.Date(365), qty = 2, supplier_id = supplier });

            var count = (int)Post(_owner, "stock-counts", new { name = "c", scope = "all" })["id"];
            var batches = _owner.Get($"stock-counts/{count}/batches").Body["batches"];
            Put(_owner, $"stock-counts/{count}/lines", new
            {
                lines = batches.Select(x => (object)new { batch_id = (int)x["batch_id"], counted_qty = (int?)2, seen = (string)x["seen"], note = (string)null })
                    .Concat(new object[] { new { counted_qty = (int?)1, note = "found" } }).ToArray()
            });
            var revision = (string)_owner.Get($"stock-counts/{count}?review=true").Body["revision"];
            Post(_owner, $"stock-counts/{count}/post", new { revision });
            count = (int)Post(_owner, "stock-counts", new { name = "d", scope = "all" })["id"];
            Post(_owner, $"stock-counts/{count}/cancel");

            var po2 = (int)Post(_owner, "purchase-orders", new { supplier_id = supplier, lines = new[] { new { item_id = a.Item, qty = 1 } } })["id"];
            Post(_owner, $"purchase-orders/{po2}/cancel");
        }

        [Fact]
        public void No_office_request_is_ever_half_written()
        {
            var a = _t.Stock(qty: 5);
            Arm();

            var user = (int)Post(_owner, "users", new { username = "new", pin = "1234", roles = new[] { "cashier", "assistant" } })["id"];
            Patch(_owner, "users/" + user, new { display_name = "New Name", roles = new[] { "preparer" } });
            Put(_owner, "settings/shop_name", new { value = "Other" });
            Put(_owner, "favourites", new { item_ids = new[] { a.Item } });
            Put(_owner, "targets", new { month = DateTime.Today.ToString("yyyy-MM"), user_id = 0, amount_cents = 100 });
            Put(_owner, "commission/rates", new { user_id = user, rate_bps = 100 });
            Post(_owner, "prescriptions", new { patient_name = "P", patient_age = 3, lines = new[] { new { item_id = a.Item, dose = "1", duration_days = 2 } } });
            if (_t.Count("SELECT COUNT(*) FROM attendance WHERE user_id=" + _owner.UserId) > 0) Post(_owner, "attendance/clock-out");
        }
    }
}
