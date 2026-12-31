using System.Drawing;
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
        public void Damaged_stock_is_set_aside_written_off_and_returned_through_the_screens() => Sta(async () =>
        {
            var x = _t.Stock(qty: 10, cost: 200, barcode: "4790001");
            var owner = await SignIn("owner", "O1");
            var view = new StockAdjustmentView(owner);
            var f = Host(view);
            await view.LoadData();
            view.Search.Text = "4790001";
            await view.Find();
            view.Mode.SelectedItem = "Move to damaged";
            view.Counted.Text = "4";
            Assert.Equal("-4", view.Difference.Text);
            Shot(f, "70-move-to-damaged");
            await view.Save();
            Assert.Equal(("6", "4"), (view.Current.Text, view.Damaged.Text));

            view.Mode.SelectedItem = "Write off damaged";
            view.Counted.Text = "1";
            await view.Save();
            Assert.Empty(_errors);
            Assert.Equal(("6", "3"), (view.Current.Text, view.Damaged.Text));
            Assert.Equal("-1", view.Recent.Items[0].SubItems[6].Text);
            Shot(f, "71-damaged-written-off");
            f.ClientSize = new Size(784, 525);
            Shot(f, "72-damaged-adjustment-small");

            var items = new ItemsView(owner);
            var f1 = Host(items);
            await items.LoadData();
            var columns = items.List.Columns.Cast<ColumnHeader>().Select(c => c.Text).ToList();
            var row = items.List.Items[0];
            Assert.Equal("6", row.SubItems[columns.IndexOf("Sellable")].Text);
            Assert.Equal("3", row.SubItems[columns.IndexOf("Damaged")].Text);
            Shot(f1, "73-items-damaged");
            f1.ClientSize = new Size(784, 525);
            Shot(f1, "73b-items-damaged-small");
            row.Selected = true;
            await items.Batches();
            var batch = _sheet.Parts.Last().Rows.Single();      // batch, expires, sellable, paid, free, damaged, note
            Assert.Equal(new[] { "6", "3" }, new[] { batch[2], batch[5] });

            var suppliers = new SuppliersView(owner);
            var f2 = Host(suppliers);
            await suppliers.LoadData();
            suppliers.Pick((int)_t.Count("SELECT id FROM suppliers"));
            suppliers.Tabs.Current = "return";
            await suppliers.ShowTab();
            suppliers.Stock.Items[0].Selected = true;
            Answer(("damaged", "2"));
            await suppliers.SetQuantity();
            Assert.Equal("2 dmg", suppliers.Stock.Items[0].SubItems[suppliers.Stock.Columns.Count - 1].Text);
            suppliers.Reason.SelectedIndex = 1;
            Shot(f2, "74-return-damaged");
            f2.ClientSize = new Size(784, 525);
            Shot(f2, "74b-return-damaged-small");
            await suppliers.IssueReturn();
            Assert.Equal(1, _t.Count("SELECT damaged_qty FROM batches"));
            Assert.Equal(6, _t.Remaining(x));

            var reports = new ReportView(owner);
            var f3 = Host(reports);
            await reports.LoadData();
            reports.Tabs.Current = "stock";
            await reports.ShowTab();
            Application.DoEvents();
            Shot(f3, "75-report-stock-damaged");
            f3.ClientSize = new Size(784, 525);
            Shot(f3, "75b-report-stock-damaged-small");
            Assert.Empty(_errors);
        });

        [Fact]
        public void Goods_received_warns_over_the_credit_limit_and_lets_staff_go_on() => Sta(async () =>
        {
            _t.Stock(qty: 10, cost: 1000);       // Rs 100.00 owed
            var owner = await SignIn("owner", "O1");
            var suppliers = new SuppliersView(owner);
            var f = Host(suppliers);
            await suppliers.LoadData();
            suppliers.Pick((int)_t.Count("SELECT id FROM suppliers"));
            Answer(("limit", "150"));
            await suppliers.EditSupplier();
            Assert.Equal(15000, _t.Count("SELECT credit_limit_cents FROM suppliers"));

            var grn = new GrnView(owner);
            var f1 = Host(grn);
            await grn.LoadSuppliers();
            grn.Suppliers.SelectedIndex = 0;
            await grn.ShowDealer();
            Assert.Contains("Outstanding: Rs 100.00", grn.Dealer.Text);
            Assert.Contains("Credit limit: Rs 150.00", grn.Dealer.Text);
            Assert.Contains("Last GRN: " + _t.Count("SELECT MAX(id) FROM grns"), grn.Dealer.Text);
            Assert.DoesNotContain("OVER", grn.Dealer.Text);

            string warning = null;
            bool goOn = false;
            Ui.Confirm = text => { if (!text.StartsWith("CREDIT LIMIT")) return true; warning = text; return goOn; };
            async System.Threading.Tasks.Task Receive(string invoice)
            {
                grn.InvoiceNo.Text = invoice;
                grn.Item.Text = "4790009";
                grn.Gross.Text = grn.InvoiceValue.Text = "60";
                if (grn.Received.Count == 0)
                {
                    Line(("batch", "Z1"), ("expiry", TestService.Date(200)), ("received", "6"), ("cost", "10"), ("sell", "15"));
                    await grn.AddLine();
                }
                await grn.Save();
            }
            Answer(("code", "Z"), ("name", "Zinc"), ("barcode", "4790009"));
            await grn.NewItem();

            await Receive("Z-1");
            Assert.Contains("With these goods: Rs 160.00", warning);
            Assert.Equal(1, _t.Count("SELECT COUNT(*) FROM grns"));     // said no: nothing saved
            Shot(f1, "76-grn-credit-limit");

            goOn = true;
            await Receive("Z-1");
            Assert.Equal(2, _t.Count("SELECT COUNT(*) FROM grns WHERE status='confirmed'"));
            Assert.Contains("OVER THE LIMIT", grn.Dealer.Text);
            Shot(f1, "77-grn-over-limit");
            f1.ClientSize = new Size(784, 525);
            Shot(f1, "77b-grn-over-limit-small");

            // paid now adds nothing to what is owed, but the supplier is already over the limit
            warning = null;
            grn.PaidNowBox.Checked = true;
            await Receive("Z-2");
            Assert.Contains("paid now", warning);

            await suppliers.LoadData();
            var columns = suppliers.Accounts.Columns.Cast<ColumnHeader>().Select(c => c.Text).ToList();
            Assert.Equal("150.00", suppliers.Accounts.Items[0].SubItems[columns.IndexOf("Limit")].Text);
            Assert.Equal("10.00", suppliers.Accounts.Items[0].SubItems[columns.IndexOf("Over by")].Text);
            Shot(f, "78-suppliers-over-limit");
            f.ClientSize = new Size(784, 525);
            await suppliers.ShowTab();
            Shot(f, "78b-suppliers-over-limit-small");
            Assert.Empty(_errors);
        });

        [Fact]
        public void Free_replacement_units_are_received_and_shown_apart() => Sta(async () =>
        {
            var x = _t.Stock(qty: 3, expiryDays: -5, barcode: "4790002");
            var owner = await SignIn("owner", "O1");
            var view = new StockAdjustmentView(owner);
            var f = Host(view);
            await view.LoadData();
            view.Search.Text = "4790002";
            await view.Find();
            Answer(("supplier", "Supplier"), ("rep", "Kamal"), ("batch", "REP1"), ("expiry", "12/40"), ("qty", "4"),
                   ("replaces", $"B1  exp {TestService.Date(-5)}"));
            await view.FreeReplacement();
            Assert.Empty(_errors);
            Assert.Equal(1, _t.Count($"SELECT COUNT(*) FROM free_receipts WHERE qty=4 AND replaces_batch_id={x.Batch}"));
            view.Batches.SelectedIndex = 1;
            Assert.Equal(("4", "4"), (view.Current.Text, view.Free.Text));
            Shot(f, "76-free-replacement");
            f.ClientSize = new Size(784, 525);
            Shot(f, "76b-free-replacement-small");

            var items = new ItemsView(owner);
            var f1 = Host(items);
            await items.LoadData();
            var columns = items.List.Columns.Cast<ColumnHeader>().Select(c => c.Text).ToList();
            Assert.Equal("4", items.List.Items[0].SubItems[columns.IndexOf("Free")].Text);
            Shot(f1, "77-items-free");
            items.List.Items[0].Selected = true;
            await items.Batches();
            var free = _sheet.Parts.Last().Rows.Single(r => r[4] != "0");
            Assert.Equal(new[] { "0", "4" }, new[] { free[3], free[4] });

            var reports = new ReportView(owner);
            var f3 = Host(reports);
            await reports.LoadData();
            reports.Tabs.Current = "stock";
            await reports.ShowTab();
            Application.DoEvents();
            Shot(f3, "78-report-stock-free");
            f3.ClientSize = new Size(784, 525);
            Shot(f3, "78b-report-stock-free-small");
        });
    }
}
