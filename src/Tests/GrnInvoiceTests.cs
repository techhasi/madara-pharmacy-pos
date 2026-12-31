using System;
using System.Linq;
using Madara.Shared;
using Newtonsoft.Json.Linq;
using Xunit;

namespace Madara.Tests
{
    /// <summary>Who may receive goods, and the supplier's invoice on goods received (docs/specs/supplier-invoices.md).</summary>
    public class GrnInvoiceTests : IDisposable
    {
        private readonly TestService _t = new TestService();
        public void Dispose() => _t.Dispose();

        private static int Supplier(Session s, string name = "Dinsu") => (int)s.Ok("suppliers", new { name })["id"];
        private static int Item(Session s, string code, int packSize = 1)
            => (int)s.Ok("items", new { code, name = "Item " + code, pack_size = packSize })["id"];

        private static GrnLineRequest Line(int item, int qty = 10, long cost = 100, int discountBps = 0, string batch = "B",
                                   int? lineNo = null, string supplierCode = null, string supplierName = null)
            => new GrnLineRequest
            {
                ItemId = item, BatchNo = batch, ExpiryDate = TestService.Date(300), ReceivedQty = qty, UnitCostCents = cost,
                SellingPriceCents = 500, DiscountBps = discountBps, LineNo = lineNo, SupplierCode = supplierCode, SupplierName = supplierName
            };

        /// <summary>Figures left out are filled in as the paper would print them for these lines.</summary>
        private static object Grn(int supplier, GrnLineRequest[] lines, long? gross = null, long? discount = null, long? net = null,
                                  long extra = 0, string invoice = "I1")
        {
            var money = GrnMath.Lines(lines);
            gross = gross ?? money.Sum(m => m.Amount);
            discount = discount ?? money.Sum(m => m.Discount) + extra;
            net = net ?? money.Sum(m => m.Net) - extra;
            return new
            {
                supplier_id = supplier, invoice_no = invoice, invoice_date = TestService.Date(0), lines, invoice_gross_cents = gross,
                invoice_discount_cents = discount, invoice_total_cents = net, extra_discount_cents = extra
            };
        }

        private static void Confirm(Session s, JObject made) => s.Ok($"grns/{made["id"]}/confirm");

        [Theory]
        [InlineData("preparer")]
        [InlineData("assistant")]
        [InlineData("cashier")]
        [InlineData("pharmacist")]
        public void Only_the_owner_and_chosen_staff_add_products_and_receive_goods(string role)
        {
            var owner = _t.Login("owner");
            int supplier = Supplier(owner), item = Item(owner, "A");
            var waiting = owner.Ok("grns", Grn(supplier, new[] { Line(item) }));
            var staff = _t.Login(role, "S1");

            foreach (var r in new[]
            {
                staff.Post("items", new { code = "Z", name = "Z" }),
                staff.Post("grns", Grn(supplier, new[] { Line(item) })),
                staff.Post($"grns/{waiting["id"]}/confirm"),
                staff.Get($"grns/check?supplier_id={supplier}&invoice_no=I1"),
                staff.Get($"suppliers/{supplier}/items?q=1"),
            })
            {
                Assert.Equal(403, r.Status);
                Assert.Equal("not_chosen", r.Code);
                Assert.Contains("chosen staff", r.Body.ToString());
            }
            Assert.Equal(0, _t.Count("SELECT COUNT(*) FROM batches"));

            _t.Sql($"UPDATE users SET can_manage_stock=1 WHERE id={staff.UserId}");
            Assert.Equal(200, staff.Get("suppliers").Status);
            int other = Supplier(staff, "Wayamba");
            Confirm(staff, staff.Ok("grns", Grn(other, new[] { Line(Item(staff, "Z")) })));
            Confirm(staff, waiting);
            Assert.Equal(20, _t.Count("SELECT SUM(remaining_qty) FROM batches"));
        }

        [Fact]
        public void The_lines_must_match_the_invoice_to_the_cent()
        {
            var owner = _t.Login("owner");
            int supplier = Supplier(owner), item = Item(owner, "A");
            var lines = new[] { Line(item, qty: 10, cost: 100, discountBps: 1000) };      // 1000 - 100 = 900

            foreach (var (gross, discount, net, extra, what) in new (long?, long?, long?, long, string)[]
            {
                (1001, 100, 900, 0, "Gross: invoice Rs 10.01, lines Rs 10.00, difference Rs 0.01"),
                (1000, 99, 900, 0, "Discount: invoice Rs 0.99, lines Rs 1.00"),
                (1000, 100, 899, 0, "Net: invoice Rs 8.99, lines Rs 9.00"),
                (1000, 100, 900, 50, "Net: invoice Rs 9.00, lines Rs 8.50"),
            })
            {
                var r = owner.Post("grns", Grn(supplier, lines, gross, discount, net, extra));
                Assert.Equal(422, r.Status);
                Assert.Equal("invoice_mismatch", r.Code);
                Assert.Contains(what, r.Body.ToString());
            }
            Assert.Equal(400, owner.Post("grns", Grn(supplier, lines, extra: 901)).Status);
            Assert.Equal(400, owner.Post("grns", Grn(supplier, new[] { Line(item, discountBps: 10001) })).Status);
            Assert.Equal(0, _t.Count("SELECT COUNT(*) FROM grns"));

            // an invoice discount belongs to no line: it lowers what is owed, not the unit cost (open question OQ-70)
            var made = owner.Ok("grns", Grn(supplier, lines, 1000, 150, 850, 50));
            Assert.Equal(850, (long)made["invoice_total_cents"]);
            Confirm(owner, made);
            Assert.Equal(90, _t.Count("SELECT cost_cents FROM batches"));
            Assert.Equal(900, _t.Count("SELECT line_total_cents FROM grn_lines"));
            Assert.Equal(1, _t.Count("SELECT COUNT(*) FROM grns WHERE invoice_gross_cents=1000 AND invoice_discount_cents=150 AND extra_discount_cents=50"));
            Assert.Equal(850, (long)owner.Get("supplier-accounts").Body["suppliers"][0]["outstanding_cents"]);
        }

        [Theory]
        [InlineData(1, 25, 200, 1, 24)]         // half a cent off goes up to 1
        [InlineData(1, 25, 1000, 3, 22)]        // 2.5 cents off goes up to 3
        [InlineData(3, 1000, 1000, 300, 900)]
        [InlineData(3, 100, 3333, 100, 67)]     // 99.99 -> 100 off 300; 200 over 3 units is 66.67
        public void Line_discount_is_rounded_half_up_and_sets_the_unit_cost(int qty, long price, int bps, long off, long unitCost)
        {
            var owner = _t.Login("owner");
            int supplier = Supplier(owner), item = Item(owner, "A");
            var made = owner.Ok("grns", Grn(supplier, new[] { Line(item, qty, price, bps) }));
            Assert.Equal(qty * price - off, (long)made["invoice_total_cents"]);
            Assert.Equal(unitCost, _t.Count("SELECT unit_cost_cents FROM grn_lines"));
        }

        [Fact]
        public void Batches_of_one_priced_line_are_rounded_once()
        {
            var owner = _t.Login("owner");
            int supplier = Supplier(owner), item = Item(owner, "A");
            // 5 + 5 cents at 50%: 5 off the line, not 3 + 3
            var made = owner.Ok("grns", Grn(supplier, new[] { Line(item, 1, 5, 5000, "X", 1), Line(item, 1, 5, 5000, "Y", 1) }, 10, 5, 5));
            Assert.Equal(5, _t.Count("SELECT SUM(line_total_cents) FROM grn_lines"));
            Assert.Equal(1, _t.Count("SELECT COUNT(DISTINCT unit_cost_cents) FROM grn_lines"));
            Confirm(owner, made);
            Assert.Equal(2, _t.Count("SELECT COUNT(*) FROM batches"));
            Assert.Equal(400, owner.Post("grns", Grn(supplier, new[] { Line(item, 1, 5, 0, "X", 1), Line(item, 1, 6, 0, "Y", 1) })).Status);
        }

        [Fact]
        public void Packs_of_another_size_with_loose_units()
        {
            var owner = _t.Login("owner");
            int supplier = Supplier(owner), item = Item(owner, "A", 10);
            var made = owner.Ok("grns", new
            {
                supplier_id = supplier, invoice_no = "I1", invoice_date = TestService.Date(0),
                invoice_gross_cents = 2167, invoice_discount_cents = 0, invoice_total_cents = 2167,
                lines = new[] { new { item_id = item, batch_no = "B", expiry_date = TestService.Date(100), pack_size = 30, packs = 2, loose_qty = 5,
                                      free_packs = 1, free_qty = 2, pack_cost_cents = 1000, retail_price_cents = 1643_00, selling_price_cents = 5476 } }
            });
            Assert.Equal(2167, (long)made["invoice_total_cents"]);                 // 65 units at 10.00 for 30, half-up
            Confirm(owner, made);
            Assert.Equal(97, _t.Count("SELECT remaining_qty FROM batches"));
            Assert.Equal(33, _t.Count("SELECT cost_cents FROM batches"));
            Assert.Equal(1, _t.Count("SELECT COUNT(*) FROM grn_lines WHERE pack_size=30 AND retail_price_cents=164300"));
            Assert.Equal(10, _t.Count("SELECT pack_size FROM items"));              // the product keeps its own
        }

        [Fact]
        public void The_suppliers_code_and_name_are_remembered_for_that_supplier()
        {
            var owner = _t.Login("owner");
            int dinsu = Supplier(owner), other = Supplier(owner, "Other"), a = Item(owner, "A"), b = Item(owner, "B");
            JToken Find(int supplier, string q) => owner.Get($"suppliers/{supplier}/items?q={Uri.EscapeDataString(q)}").Body["items"];

            var made = owner.Ok("grns", Grn(dinsu, new[] { Line(a, supplierCode: "DL-77", supplierName: "Panadol 500 10x10") }));
            Assert.Empty(Find(dinsu, "DL-77"));             // learnt when the goods are confirmed
            Confirm(owner, made);
            Assert.Equal(a, (int)Find(dinsu, "dl-77").Single()["item_id"]);
            Assert.Equal(a, (int)Find(dinsu, "Panadol 500 10x10").Single()["item_id"]);
            Assert.Empty(Find(other, "DL-77"));

            // put right on a later delivery: the code moves, and blanks forget nothing
            Confirm(owner, owner.Ok("grns", Grn(dinsu, new[] { Line(b, supplierCode: "DL-77") }, invoice: "I2")));
            Confirm(owner, owner.Ok("grns", Grn(dinsu, new[] { Line(b) }, invoice: "I3")));
            Assert.Equal(b, (int)Find(dinsu, "DL-77").Single()["item_id"]);
            Assert.Equal("Panadol 500 10x10", (string)owner.Get($"suppliers/{dinsu}/items?item_id={a}").Body["items"][0]["supplier_name"]);
        }

        [Fact]
        public void An_invoice_number_already_received_from_the_supplier_is_reported()
        {
            var owner = _t.Login("owner");
            int dinsu = Supplier(owner), other = Supplier(owner, "Other"), item = Item(owner, "A");
            JToken Earlier(int supplier, string no) => owner.Get($"grns/check?supplier_id={supplier}&invoice_no={no}").Body["grns"];

            var made = owner.Ok("grns", Grn(dinsu, new[] { Line(item) }, invoice: "Inv-9"));
            Assert.Empty(Earlier(dinsu, "Inv-9"));
            Confirm(owner, made);
            Assert.Equal((int)made["id"], (int)Earlier(dinsu, "%20inv-9%20").Single()["id"]);
            Assert.Empty(Earlier(other, "Inv-9"));
            owner.Ok("grns", Grn(dinsu, new[] { Line(item) }, invoice: "Inv-9"));      // a warning, not a refusal
        }

        [Fact]
        public void Cheques_go_out_to_the_suppliers_payee()
        {
            var owner = _t.Login("owner");
            int supplier = (int)owner.Ok("suppliers", new { name = "Dinsu", cheque_payee = "Dinsu Lanka (Pvt) Ltd" })["id"];
            object Cheque(string payee) => new
            { supplier_id = supplier, amount_cents = 100, method = "cheque", cheque_no = "1", cheque_date = TestService.Date(1), payee };

            owner.Ok("supplier-payments", Cheque(null));
            Assert.Equal(200, owner.Send("PATCH", "/api/v1/suppliers/" + supplier, new { cheque_payee = "D L Distributors" }).Status);
            Assert.Equal("D L Distributors", (string)owner.Get("supplier-accounts").Body["suppliers"][0]["cheque_payee"]);
            owner.Ok("supplier-payments", Cheque(""));
            var details = owner.Get($"suppliers/{supplier}/statement").Body["entries"].Select(e => (string)e["details"]).ToList();
            Assert.EndsWith("to Dinsu Lanka (Pvt) Ltd", details[0]);
            Assert.EndsWith("to D L Distributors", details[1]);
        }

        [Fact]
        public void The_invoice_figures_are_required_and_empty_lines_are_refused()
        {
            var owner = _t.Login("owner");
            int supplier = Supplier(owner), item = Item(owner, "A");
            object Without(long? gross, long? discount, long? net) => new
            {
                supplier_id = supplier, invoice_no = "I", invoice_date = TestService.Date(0), lines = new[] { Line(item) },
                invoice_gross_cents = gross, invoice_discount_cents = discount, invoice_total_cents = net
            };
            foreach (var body in new[] { Without(null, 0, 1000), Without(1000, null, 1000), Without(1000, 0, null) })
                Assert.Equal(400, owner.Post("grns", body).Status);
            Assert.Equal(400, owner.Post("grns", new
            { supplier_id = supplier, invoice_no = "I", invoice_date = TestService.Date(0), lines = new object[] { null } }).Status);
            Assert.Equal(400, owner.Post("grns", Grn(supplier, new[] { Line(item) }, 1000, 1001, 0, 1001)).Status);
            Assert.Equal(0, _t.Count("SELECT COUNT(*) FROM grns"));

            // one saved before the figures were asked for cannot be confirmed
            var made = owner.Ok("grns", Grn(supplier, new[] { Line(item) }));
            _t.Sql("UPDATE grns SET invoice_gross_cents=NULL");
            Assert.Equal(400, owner.Post($"grns/{made["id"]}/confirm").Status);
            Assert.Equal(0, _t.Count("SELECT COUNT(*) FROM batches"));
        }

        [Fact]
        public void Free_goods_do_not_wipe_the_cost()
        {
            var owner = _t.Login("owner");
            int supplier = Supplier(owner), item = Item(owner, "A");
            Confirm(owner, owner.Ok("grns", Grn(supplier, new[] { Line(item) })));
            var free = Line(item, qty: 0, cost: 0, batch: "F");
            free.FreeQty = 5;
            Confirm(owner, owner.Ok("grns", Grn(supplier, new[] { free }, invoice: "I2")));
            Assert.Equal(100, _t.Count("SELECT cost_cents FROM item_prices ORDER BY id DESC LIMIT 1"));
            Assert.Equal(15, _t.Count("SELECT SUM(remaining_qty) FROM batches"));
        }

        [Fact]
        public void Staff_who_are_not_chosen_get_no_cost_anywhere()
        {
            var owner = _t.Login("owner");
            int supplier = Supplier(owner), item = Item(owner, "A");
            Confirm(owner, owner.Ok("grns", Grn(supplier, new[] { Line(item) })));
            int batch = (int)_t.Count("SELECT id FROM batches");
            var preparer = _t.Login("preparer", "P1");
            object Back() => new { supplier_id = supplier, reason = "damaged", lines = new[] { new { batch_id = batch, qty = 1 } } };

            var made = preparer.Ok("supplier-returns", Back());
            var replies = new JToken[]
            {
                made, preparer.Get($"supplier-returns/{made["id"]}").Body, preparer.Get($"suppliers/{supplier}/batches").Body,
                preparer.Get("items").Body, preparer.Get($"items/{item}").Body, preparer.Get($"items/{item}/batches").Body,
                preparer.Get("items/search?include_cost=true&q=A").Body, preparer.Get("reports/expiring-batches").Body,
            };
            foreach (var reply in replies)
                Assert.DoesNotContain(((JContainer)reply).DescendantsAndSelf().OfType<JProperty>(),
                    p => (p.Name.Contains("cost") || p.Name == "total_cents") && p.Value.Type != JTokenType.Null);
            Assert.Equal(403, preparer.Get($"items/{item}/details").Status);

            _t.Sql($"UPDATE users SET can_manage_stock=1 WHERE id={preparer.UserId}");
            Assert.Equal(100, (long)preparer.Get($"suppliers/{supplier}/batches").Body["batches"][0]["cost_cents"]);
            Assert.Equal(100, (long)preparer.Get($"supplier-returns/{made["id"]}").Body["lines"][0]["unit_cost_cents"]);
        }

        [Fact]
        public void An_exact_code_of_ours_comes_first_in_a_search()
        {
            var owner = _t.Login("owner");
            owner.Ok("items", new { code = "N1", name = "aaa pcm7 syrup" });
            owner.Ok("items", new { code = "N2", name = "bbb pcm7 drops" });
            owner.Ok("items", new { code = "PCM7", name = "zzz" });
            Assert.Equal("PCM7", (string)owner.Get("items/search?limit=2&q=pcm7").Body["items"][0]["code"]);
        }

        [Theory]
        [InlineData("07/28", "2028-07-31")]
        [InlineData("2/2028", "2028-02-29")]
        [InlineData("02/2027", "2027-02-28")]
        [InlineData("05/11/2027", "2027-11-05")]
        [InlineData("2027-11-05", "2027-11-05")]
        [InlineData("13/28", null)]
        [InlineData("31/02/2027", null)]
        [InlineData("7/8", null)]
        [InlineData("", null)]
        public void Expiry_is_read_as_the_packs_print_it(string typed, string expected)
        {
            bool ok = Expiry.TryParse(typed, out var date);
            Assert.Equal(expected, ok ? date.ToString("yyyy-MM-dd") : null);
        }

        [Theory]
        [InlineData("cash")]
        [InlineData("cheque")]
        public void Paid_now_records_the_payment_with_the_confirm_so_nothing_is_due(string method)
        {
            var owner = _t.Login("owner");
            int supplier = (int)owner.Ok("suppliers", new { name = "Dinsu", credit_days = 30, cheque_payee = "Dinsu (Pvt) Ltd" })["id"];
            var made = owner.Ok("grns", Grn(supplier, new[] { Line(Item(owner, "A")) }));
            var staff = _t.Login("preparer", "P1");
            _t.Sql($"UPDATE users SET can_manage_stock=1 WHERE id={staff.UserId}");

            var done = staff.Ok($"grns/{made["id"]}/confirm", new { paid_now = new { method, cheque_no = "000123" } });

            Assert.NotEqual(JTokenType.Null, done["payment_id"].Type);
            Assert.Equal(1, _t.Count($"SELECT COUNT(*) FROM supplier_payments p JOIN supplier_payment_allocations a ON a.payment_id=p.id " +
                                     $"WHERE p.amount_cents=1000 AND a.amount_cents=1000 AND a.grn_id={made["id"]} AND p.method='{method}' " +
                                     $"AND p.paid_by={staff.UserId}"));
            if (method == "cheque")
                Assert.Equal(1, _t.Count($"SELECT COUNT(*) FROM supplier_payments WHERE cheque_no='000123' AND payee='Dinsu (Pvt) Ltd' " +
                                         $"AND cheque_date='{TestService.Date(0)}'"));
            var account = owner.Get("supplier-accounts").Body["suppliers"][0];
            Assert.Equal(0, (long)account["outstanding_cents"]);
            Assert.Equal(0, (long)account["due_week_cents"]);
            Assert.Empty(owner.Get($"suppliers/{supplier}/statement").Body["invoices"]);
            // confirming again pays nothing again
            Assert.Equal(409, staff.Post($"grns/{made["id"]}/confirm", new { paid_now = new { method = "cash" } }).Status);
            Assert.Equal(1, _t.Count("SELECT COUNT(*) FROM supplier_payments"));
        }

        [Fact]
        public void A_payment_that_cannot_be_saved_leaves_the_goods_unconfirmed()
        {
            var owner = _t.Login("owner");
            var made = owner.Ok("grns", Grn(Supplier(owner), new[] { Line(Item(owner, "A")) }));
            foreach (var paid in new object[] { new { method = "transfer" }, new { method = "cheque" }, new { method = "cheque", cheque_no = "1", cheque_date = "soon" } })
                Assert.Equal(400, owner.Post($"grns/{made["id"]}/confirm", new { paid_now = paid }).Status);
            // fails inside the transaction, after the stock has been added
            _t.Sql("CREATE TRIGGER cut BEFORE INSERT ON supplier_payment_allocations BEGIN SELECT RAISE(ABORT, 'power cut'); END");
            Assert.NotEqual(200, owner.Post($"grns/{made["id"]}/confirm", new { paid_now = new { method = "cash" } }).Status);
            Assert.Equal(0, _t.Count("SELECT COUNT(*) FROM batches"));
            Assert.Equal(0, _t.Count("SELECT COUNT(*) FROM supplier_payments"));
            Assert.Equal(1, _t.Count("SELECT COUNT(*) FROM grns WHERE status='pending'"));
        }

        [Fact]
        public void Cheque_number_and_payee_are_limited_in_length()
        {
            var owner = _t.Login("owner");
            var made = owner.Ok("grns", Grn(Supplier(owner), new[] { Line(Item(owner, "A")) }));
            object Cheque(int number, int payee) => new
            { paid_now = new { method = "cheque", cheque_no = new string('1', number), payee = new string('p', payee) } };

            Assert.Equal(400, owner.Post($"grns/{made["id"]}/confirm", Cheque(31, 100)).Status);
            Assert.Equal(400, owner.Post($"grns/{made["id"]}/confirm", Cheque(30, 101)).Status);
            Assert.Equal(0, _t.Count("SELECT COUNT(*) FROM supplier_payments"));
            owner.Ok($"grns/{made["id"]}/confirm", Cheque(30, 100));
            Assert.Equal("already_confirmed", owner.Post($"grns/{made["id"]}/confirm").Code);
        }

        [Fact]
        public void A_goods_received_without_a_value_counts_its_lines_in_purchases()
        {
            var owner = _t.Login("owner");
            Confirm(owner, owner.Ok("grns", Grn(Supplier(owner), new[] { Line(Item(owner, "A")) })));
            _t.Sql("UPDATE grns SET invoice_gross_cents=NULL, invoice_discount_cents=NULL, invoice_total_cents=NULL");
            var report = owner.Get($"reports/purchases?from={TestService.Date(0)}&to={TestService.Date(0)}").Body;
            Assert.Equal(1000, (long)report["rows"][0]["net_cents"]);
            Assert.Equal(1000, (long)report["net_cents"]);
        }

        [Fact]
        public void Vat_is_part_of_the_net_but_not_of_the_cost()
        {
            var owner = _t.Login("owner");
            int supplier = Supplier(owner), item = Item(owner, "A");
            object Invoice(long net, long vat) => new
            {
                supplier_id = supplier, invoice_no = "V1", invoice_date = TestService.Date(0), lines = new[] { Line(item) },
                invoice_gross_cents = 1000, invoice_discount_cents = 0, invoice_total_cents = net, vat_cents = vat, cash_bill = true
            };
            var wrong = owner.Post("grns", Invoice(1000, 180));
            Assert.Equal("invoice_mismatch", wrong.Code);
            Assert.Contains("Net: invoice Rs 10.00, lines Rs 11.80", wrong.Body.ToString());
            Assert.Equal(400, owner.Post("grns", Invoice(999, -1)).Status);

            Confirm(owner, owner.Ok("grns", Invoice(1180, 180)));
            Assert.Equal(100, _t.Count("SELECT cost_cents FROM batches"));
            Assert.Equal(0, _t.Count("SELECT COUNT(*) FROM supplier_payments"));      // a cash bill alone pays nothing

            var statement = owner.Get($"suppliers/{supplier}/statement").Body;
            Assert.Equal(1180, (long)statement["supplier"]["outstanding_cents"]);
            Assert.Equal(180, (long)statement["entries"][0]["vat_cents"]);
            Assert.Contains("(cash bill), includes VAT Rs 1.80", (string)statement["entries"][0]["details"]);

            var report = owner.Get($"reports/purchases?from={TestService.Date(0)}&to={TestService.Date(0)}").Body;
            Assert.Equal("1000,0,180,1180", $"{report["gross_cents"]},{report["discount_cents"]},{report["vat_cents"]},{report["net_cents"]}");
            Assert.Empty(owner.Get($"reports/purchases?from={TestService.Date(-9)}&to={TestService.Date(-1)}").Body["rows"]);
            Assert.Equal(403, _t.Login("preparer", "P1").Get("reports/purchases").Status);
        }

        [Theory]
        [InlineData(false, 164300, 30, 5476)]       // per pack: over the units, cut down
        [InlineData(true, 6000, 30, 6000)]          // per unit: the printed price itself
        public void The_printed_retail_is_per_pack_or_per_unit_and_the_item_remembers(bool perUnit, long mrp, int pack, long expected)
        {
            Assert.Equal(expected, GrnMath.RetailUnit(mrp, pack, perUnit));
            var owner = _t.Login("owner");
            int supplier = Supplier(owner), item = Item(owner, "A", pack);
            var line = Line(item);
            line.RetailPriceCents = mrp;
            line.RetailPerUnit = perUnit;
            bool Remembered() => (bool)owner.Get($"items/{item}").Body["mrp_per_unit"];

            var made = owner.Ok("grns", Grn(supplier, new[] { line }));
            _t.Sql($"UPDATE items SET mrp_per_unit={(perUnit ? 0 : 1)}");
            Confirm(owner, made);
            Assert.Equal(perUnit, Remembered());
            // a later line with no printed price changes nothing
            Confirm(owner, owner.Ok("grns", Grn(supplier, new[] { Line(item) }, invoice: "I2")));
            Assert.Equal(perUnit, Remembered());
        }

        [Fact]
        public void An_older_database_is_upgraded()
        {
            var owner = _t.Login("owner");
            int supplier = Supplier(owner), item = Item(owner, "A");
            Confirm(owner, owner.Ok("grns", Grn(supplier, new[] { Line(item) })));
            _t.Sql("DROP TABLE supplier_items");
            foreach (var column in new[] { "suppliers.cheque_payee", "supplier_payments.payee", "grns.invoice_gross_cents",
                                           "grns.invoice_discount_cents", "grns.extra_discount_cents", "grn_lines.discount_bps",
                                           "grn_lines.line_total_cents", "grn_lines.retail_price_cents", "grn_lines.supplier_code",
                                           "grn_lines.supplier_name", "grns.vat_cents", "grns.cash_bill", "grn_lines.retail_per_unit", "items.mrp_per_unit" })
                _t.Sql($"ALTER TABLE {column.Split('.')[0]} DROP COLUMN {column.Split('.')[1]}");
            _t.Sql("PRAGMA user_version = 5");

            _t.Restart();
            Assert.Equal(TestService.LatestSchema, _t.Count("PRAGMA user_version"));
            _t.Sql("PRAGMA user_version = 5");      // running it again does no harm
            _t.Restart();
            owner = _t.Login("owner");
            Confirm(owner, owner.Ok("grns", Grn(supplier, new[] { Line(item, batch: "C", supplierCode: "1") }, invoice: "I2")));
            Assert.Equal(2000, (long)owner.Get("supplier-accounts").Body["suppliers"][0]["outstanding_cents"]);
        }
    }
}
