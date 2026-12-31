using System;
using System.Globalization;
using System.Linq;
using System.Windows.Forms;
using Madara.Client;
using Madara.Client.Views;
using Xunit;

namespace Madara.Tests
{
    public sealed partial class UiTests
    {
        [Fact]
        public void Supplier_invoice_entry_on_goods_received() => Sta(async () =>
        {
            var owner = await SignIn("owner", "O1");
            var grn = new GrnView(owner);
            var f = Host(grn);
            Answer(("name", "Dinsu Lanka"), ("credit", "30"), ("payee", "Dinsu Lanka (Pvt) Ltd"));
            await grn.NewSupplier();
            Answer(("code", "PCM500"), ("name", "Paracetamol 500mg"), ("pack", "10"));
            await grn.NewItem();
            _t.Sql("INSERT INTO item_prices(item_id,cost_cents,selling_price_cents,wholesale_price_cents,created_by) " +
                   "SELECT id,4000,6000,5800,1 FROM items");

            // one priced line of 3 x 30s with two batches; month-only expiry; retail cut down, not rounded up
            string soon = DateTime.Today.AddYears(1).ToString("MM/yy", CultureInfo.InvariantCulture);
            grn.InvoiceNo.Text = "DL-100";
            grn.InPacks.Checked = true;
            string warning = null, words = null;
            _onLine = form =>
            {
                warning = form.Warning;
                words = form.ExpiryWords;
                Assert.Equal("54.76", form.Box("sell").Text);
                Shot(form, "60-grn-line");
            };
            Line(("code", "DL-77"), ("sname", "Panadol 30s"), ("pack", "30"), ("batch", "A1"), ("expiry", soon), ("received", "2"), ("+", ""),
                 ("batch", "A2"), ("expiry", "07/2029"), ("received", "1"), ("loose", "6"), ("cost", "1,200"), ("discount", "5"),
                 ("mrp", "1,643.00"));
            grn.Item.Text = "PCM500";
            await grn.AddLine();
            Assert.Contains("Our selling price is Rs 60.00; the printed retail gives Rs 54.76", warning);
            // the wholesale price was left as it was while the selling price moved
            Assert.Contains("Wholesale is still the old Rs 58.00.", warning);
            Assert.Equal(36, grn.Received[1].Request.OrderedQty);      // loose units included
            Assert.Equal("= 31 July 2029", words);
            Assert.Equal(2, grn.Lines.Items.Count);
            Assert.Equal("36 (1 x 30 + 6)", grn.Lines.Items[1].SubItems[3].Text);
            // 3 x 1,200 + 6 loose at 40 = 3,840.00, less 5% = 3,648.00 over 96 units
            Assert.Equal("38.00", grn.Lines.Items[0].SubItems[5].Text);
            Assert.Equal("38.00", grn.Lines.Items[1].SubItems[5].Text);

            // blocked until the figures from the paper agree
            await grn.Save();
            Assert.Contains("gross, discount and net", _errors.Last());
            grn.Gross.Text = "3,840";
            grn.Discount.Text = "192";
            grn.InvoiceValue.Text = "3,600";
            Assert.Contains("Net: invoice Rs 3,600.00, lines Rs 3,648.00, difference Rs 48.00", grn.Totals.Text);
            Shot(f, "61-grn-mismatch");
            await grn.Save();
            Assert.Contains("do not match", _errors.Last());
            Assert.Equal(0, _t.Count("SELECT COUNT(*) FROM grns"));

            grn.InvoiceValue.Text = "3,648";
            Assert.Contains("matches the invoice", grn.Totals.Text);
            Shot(f, "62-grn-matched");
            f.ClientSize = new System.Drawing.Size(784, 525);
            Shot(f, "63-grn-small");
            _grnSaved = form =>
            {
                form.StartPosition = FormStartPosition.Manual;
                form.Location = new System.Drawing.Point(-4000, -4000);
                form.Show();
                Shot(form, "64-grn-number");
                form.PrintSlip();
            };
            await grn.Save();
            long number = _t.Count("SELECT id FROM grns WHERE status='confirmed'");
            Assert.StartsWith($"Write GRN {number} on the invoice", _infos.Last());
            Assert.Contains(_printed.Last().Doc, l => l.Left == "GRN " + number && l.Big);
            Shot(_printed.Last().Doc, "65-grn-slip");
            Assert.Equal(96, _t.Count("SELECT SUM(remaining_qty) FROM batches"));
            Assert.Equal(364800, _t.Count("SELECT invoice_total_cents FROM grns"));
            Assert.Equal(5476, _t.Count("SELECT selling_price_cents FROM item_prices ORDER BY id DESC LIMIT 1"));

            // the supplier's code now finds our item and fills itself in; the same invoice number again is questioned
            var errors = _errors.Count;
            _onLine = form => Assert.Equal("DL-77|Panadol 30s", form.Box("code").Text + "|" + form.Box("sname").Text);
            grn.InPacks.Checked = false;
            Line(("batch", "A3"), ("expiry", "15/08/2029"), ("received", "1"), ("cost", "40"));
            grn.Item.Text = "dl-77";
            await grn.AddLine();
            grn.InvoiceNo.Text = "DL-100";
            grn.Gross.Text = grn.InvoiceValue.Text = "40";
            string asked = null;
            Ui.Confirm = m => { asked = m; return false; };
            await grn.Save();
            Assert.Contains($"already received as GRN {number}", asked);
            Assert.Equal(1, _t.Count("SELECT COUNT(*) FROM grns"));
            Assert.Single(grn.Received);
            Assert.Equal(errors, _errors.Count);
        });

        [Fact]
        public void Paid_now_vat_bonus_and_price_per_unit_on_goods_received() => Sta(async () =>
        {
            var owner = await SignIn("owner", "O1");
            _t.Sql("INSERT INTO suppliers(name,cheque_payee) VALUES('Healthguard','Healthguard Pharmacy Ltd')");
            _t.Sql("INSERT INTO items(code,name,pack_size) VALUES('E1','Eye drops',10)");
            var grn = new GrnView(owner);
            var f = Host(grn);
            await grn.LoadSuppliers();
            grn.Suppliers.SelectedIndex = 0;
            Assert.Equal("Healthguard Pharmacy Ltd", grn.Payee.Text);
            Assert.False(grn.ChequeNo.Visible);

            _onLine = form =>
            {
                Assert.Equal("54.76", form.Box("sell").Text);       // per pack to start with
                form.RetailBasis.SelectedIndex = 1;
                Assert.Equal("547.60", form.Box("sell").Text);
                Shot(form, "69-grn-line-per-unit-bonus");
            };
            grn.InPacks.Checked = true;
            Line(("batch", "H1"), ("expiry", "06/27"), ("received", "2"), ("free", "1"), ("loosefree", "3"), ("cost", "400"), ("mrp", "547.60"));
            grn.Item.Text = "E1";
            await grn.AddLine();
            Assert.Equal("13", grn.Lines.Items[0].SubItems[4].Text);
            Assert.Equal("547.60 /unit", grn.Lines.Items[0].SubItems[9].Text);

            grn.InvoiceNo.Text = "HG-1";
            grn.Gross.Text = "800";
            grn.Vat.Text = "144";
            grn.InvoiceValue.Text = "944";
            Assert.Contains("VAT Rs 144.00, net Rs 944.00 - matches the invoice.", grn.Totals.Text);
            grn.CashBill.Checked = true;
            grn.PaidNowBox.Checked = true;
            grn.PaidMethod.SelectedItem = "cheque";
            Assert.True(grn.ChequeNo.Visible);
            await grn.Save();
            Assert.Contains("cheque number", _errors.Last());
            Assert.Equal(0, _t.Count("SELECT COUNT(*) FROM grns"));
            _errors.Clear();
            grn.ChequeNo.Text = "445566";
            Shot(f, "70-grn-paid-vat");
            f.ClientSize = new System.Drawing.Size(784, 525);
            Shot(f, "71-grn-paid-vat-small");

            await grn.Save();
            Assert.Empty(_errors);
            Assert.Contains("Paid now by cheque 445566: Rs 944.00.", _infos.Last());
            Assert.Equal(1, _t.Count("SELECT COUNT(*) FROM supplier_payments WHERE amount_cents=94400 AND payee='Healthguard Pharmacy Ltd'"));
            Assert.Equal(1, _t.Count("SELECT COUNT(*) FROM grns WHERE vat_cents=14400 AND cash_bill=1"));
            Assert.Equal(33, _t.Count("SELECT remaining_qty FROM batches"));
            Assert.Equal(1, _t.Count("SELECT mrp_per_unit FROM items"));
            Assert.False(grn.PaidNowBox.Checked);
            var slip = Printing.GrnSlip(1, "Healthguard", "HG-1", "2026-12-30", 94400, new Madara.Shared.ShopDto(), 14400, "cheque 445566");
            Shot(slip, "72-grn-slip-vat-paid");

            var suppliers = new SuppliersView(owner);
            var f1 = Host(suppliers);
            await suppliers.LoadData();
            suppliers.Pick((int)_t.Count("SELECT id FROM suppliers"));
            suppliers.Tabs.Current = "statement";
            await suppliers.ShowTab();
            Shot(f1, "73-statement-vat");

            var reports = new ReportView(owner);
            var f2 = Host(reports);
            await reports.LoadData();
            reports.Tabs.Current = "purchases";
            await reports.ShowTab();
            Assert.Equal("Healthguard", reports.Table.Items[0].SubItems[2].Text);
            Assert.Equal("144.00", reports.Table.Items[0].SubItems[6].Text);
            Shot(f2, "74-purchases");
            f2.ClientSize = new System.Drawing.Size(784, 525);
            Shot(f2, "75-purchases-small");
            string path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".csv");
            ReportView.PickFile = _ => path;
            reports.Export("csv");
            string csv = System.IO.File.ReadAllText(path);
            Assert.Contains("\"VAT, Rs\"", csv);
            Assert.Contains("144.00", csv);
            System.IO.File.Delete(path);
        });

        [Fact]
        public void A_save_whose_answer_was_lost_is_reported_and_not_paid_twice() => Sta(async () =>
        {
            var owner = await SignIn("owner", "O1");
            _t.Sql("INSERT INTO suppliers(name,cheque_payee) VALUES('Dinsu','Dinsu Lanka')");
            _t.Sql("INSERT INTO items(code,name) VALUES('A','Item A')");
            var grn = new GrnView(owner);
            var f = Host(grn);
            await grn.LoadSuppliers();
            grn.Suppliers.SelectedIndex = 0;
            Line(("batch", "B1"), ("expiry", "07/2029"), ("received", "10"), ("cost", "1"), ("sell", "2"));
            grn.Item.Text = "A";
            await grn.AddLine();
            grn.InvoiceNo.Text = "L-1";
            grn.Gross.Text = grn.InvoiceValue.Text = "10";
            grn.PaidNowBox.Checked = true;
            grn.PaidMethod.SelectedItem = "cheque";
            grn.ChequeNo.Text = "778899";
            grn.ChequeDate.Text = "2027-01-15";
            grn.Payee.Text = "Cash";                 // for this invoice only

            // the goods are saved as pending, the confirm fails on this side, and the service completes it
            _t.Sql("CREATE TRIGGER cut BEFORE INSERT ON batches BEGIN SELECT RAISE(ABORT, 'cut'); END");
            await Assert.ThrowsAsync<ApiException>(() => grn.Save());
            _t.Sql("DROP TRIGGER cut");
            long id = _t.Count("SELECT id FROM grns");
            _t.Login("owner").Ok($"grns/{id}/confirm", new { paid_now = new { method = "cheque", cheque_no = "778899" } });

            await grn.Save();
            Assert.Contains($"already saved as GRN {id}. Do not enter it again.", _infos.Last());
            Assert.Contains("recorded as paid by cheque 778899: Rs 10.00. Do not pay it again.", _infos.Last());
            Assert.Equal(1, _t.Count("SELECT COUNT(*) FROM grns"));
            Assert.Equal(1, _t.Count("SELECT COUNT(*) FROM supplier_payments"));
            Assert.Empty(grn.Received);
            Assert.False(grn.PaidNowBox.Checked);
            Assert.Equal("Dinsu Lanka", grn.Payee.Text);
            Assert.Equal("", grn.ChequeDate.Text);

            // shown again after the supplier's payee was changed
            grn.Payee.Text = "Someone";
            grn.ChequeDate.Text = "2027-02-01";
            _t.Sql("UPDATE suppliers SET cheque_payee='Dinsu (Pvt) Ltd'");
            await grn.LoadSuppliers();
            Assert.Equal("Dinsu (Pvt) Ltd", grn.Payee.Text);
            Assert.Equal("", grn.ChequeDate.Text);
        });

        [Fact]
        public void Wholesale_price_warnings_on_a_line() => Sta(async () =>
        {
            var item = new Madara.Shared.ItemDto { Id = 1, Name = "Paracetamol", PackSize = 10, SellingPriceCents = 6000, WholesalePriceCents = 5800 };
            using (var form = new GrnLineForm(item, true, null, null))
            {
                form.StartPosition = FormStartPosition.Manual;
                form.Location = new System.Drawing.Point(-4000, -4000);
                form.Show();
                // wholesale is normally below retail, so an untouched line has no warning (lead's rule change)
                Assert.Equal("", form.Warning);
                form.Box("sell").Text = "55";
                Assert.Contains("still the old Rs 58.00", form.Warning);
                Assert.DoesNotContain("below the selling price", form.Warning);
                form.Box("cost").Text = "500";          // 50.00 a unit
                form.Box("wholesale").Text = "49";
                Assert.Contains("Wholesale Rs 49.00 differs from the current Rs 58.00.", form.Warning);
                Assert.Contains("Wholesale Rs 49.00 is below the unit cost Rs 50.00.", form.Warning);
                form.Box("discount").Text = "10";       // 45.00 a unit
                Assert.DoesNotContain("unit cost", form.Warning);
                Shot(form, "67-grn-wholesale-warning");
            }
            await System.Threading.Tasks.Task.CompletedTask;
        });

        [Fact]
        public void Item_lookup_and_change_of_supplier_on_goods_received() => Sta(async () =>
        {
            var owner = await SignIn("owner", "O1");
            _t.Sql("INSERT INTO suppliers(name) VALUES('Dinsu'),('Wayamba')");
            _t.Sql("INSERT INTO items(code,name) VALUES('1802','Ours'),('B','Syrup B'),('C','Syrup C')");
            // the supplier uses our code 1802 for something else, and one name for two of our items
            _t.Sql("INSERT INTO supplier_items(supplier_id,item_id,supplier_code,supplier_name) SELECT 1,id," +
                   "CASE code WHEN 'B' THEN '1802' END,'Cough syrup' FROM items WHERE code IN ('B','C')");
            var grn = new GrnView(owner);
            var f = Host(grn);
            await grn.LoadSuppliers();
            grn.Suppliers.SelectedIndex = 0;
            async System.Threading.Tasks.Task Add(string typed)
            {
                Line(("batch", "B1"), ("expiry", "07/2029"), ("received", "1"), ("cost", "1"), ("sell", "2"), ("code", "X-" + typed));
                grn.Item.Text = typed;
                await grn.AddLine();
            }

            await Add("1802");
            Assert.Equal("Ours", grn.Received.Last().Name);
            Answer(("item", "C - Syrup C"));
            await Add("cough syrup");
            Assert.Equal("Syrup C", grn.Received.Last().Name);
            Assert.Equal(2, grn.Received.Count);

            string asked = null;
            Ui.Confirm = m => { asked = m; return false; };       // keep the lines
            grn.Suppliers.SelectedIndex = 1;
            Assert.Contains("another supplier", asked);
            Assert.Equal(2, grn.Received.Count);
            Assert.All(grn.Received, r => Assert.Null(r.Request.SupplierCode));

            Ui.Confirm = _ => true;                               // clear them
            grn.Suppliers.SelectedIndex = 0;
            Assert.Empty(grn.Received);
            Assert.Equal(0, grn.Lines.Items.Count);
            Assert.Empty(_errors);
        });

        [Fact]
        public void Unchosen_preparer_returns_stock_without_seeing_cost() => Sta(async () =>
        {
            _t.Stock(qty: 5, cost: 1234);
            var preparer = await SignIn("preparer", "P1");
            var view = new SuppliersView(preparer);
            var f = Host(view);
            await view.LoadData();
            view.Pick((int)_t.Count("SELECT id FROM suppliers"));
            view.Tabs.Current = "return";
            await view.ShowTab();
            Assert.DoesNotContain(view.Stock.Columns.Cast<ColumnHeader>(), c => c.Text.StartsWith("Cost", StringComparison.OrdinalIgnoreCase));
            view.Stock.Items[0].Selected = true;
            Answer(("qty", "2"));
            await view.SetQuantity();
            Assert.Equal("2", view.Stock.Items[0].SubItems[view.Stock.Columns.Count - 1].Text);
            Assert.DoesNotContain("12.34", view.Summary.Text);
            Shot(f, "68-supplier-return-unchosen");
            view.Reason.SelectedIndex = 1;
            await view.IssueReturn();
            Assert.DoesNotContain(_printed.Last().Doc, l => (l.Left + l.Right).Contains("12.34") || (l.Left + l.Right).Contains("24.68"));
            Assert.Empty(_errors);
        });

        [Fact]
        public void Unchosen_staff_have_no_way_to_add_products_or_receive_goods() => Sta(async () =>
        {
            var preparer = await SignIn("preparer", "P1");
            var items = new ItemsView(preparer);
            var f = Host(items);
            await items.LoadData();
            Assert.DoesNotContain(Find<Button>(items), b => b.Text == "Add item" || b.Text == "Edit");
            Shot(f, "66-items-unchosen");
            Assert.DoesNotContain(MainForm.ViewsFor(preparer), v => v is GrnView);

            _t.Sql("UPDATE users SET can_manage_stock=1 WHERE username='assistant'");
            var chosen = await SignIn("assistant", "A1");
            Assert.Equal("Slip,Returns,Labels,Customers,Items,Stock adjustment,Stock count,Goods received,Purchase orders,Reorder,Price update,Attendance",
                string.Join(",", MainForm.ViewsFor(chosen).Select(v => v.Title)));
            var grn = new GrnView(chosen);
            var f1 = Host(grn);
            await grn.LoadSuppliers();
            Answer(("name", "Lanka Distributors"));
            await grn.NewSupplier();
            Assert.Equal(1, grn.Suppliers.Items.Count);
            Assert.Empty(_errors);
        });
    }
}
