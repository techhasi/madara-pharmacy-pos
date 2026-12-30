using System.IO;
using System.Linq;
using System.Windows.Forms;
using Madara.Client.Views;
using Madara.Shared;
using Xunit;

namespace Madara.Tests
{
    public sealed partial class UiTests
    {
        [Fact]
        public void Supplier_dues_payment_and_return_through_the_screens() => Sta(async () =>
        {
            var owner = await SignIn("owner", "O1");

            var view = new SuppliersView(owner);
            var f = Host(view);
            await view.LoadData();
            Answer(("name", "Lanka Distributors"), ("phone", "081-2000000"), ("credit", "30"));
            await view.NewSupplier();

            // receive in packs on the goods received screen
            var grn = new GrnView(owner);
            var f1 = Host(grn);
            await grn.LoadSuppliers();
            grn.Suppliers.SelectedIndex = 0;
            Answer(("code", "PCM500"), ("name", "Paracetamol 500mg"), ("barcode", "4791111"), ("pack", "3"));
            await grn.NewItem();
            grn.InvoiceNo.Text = "INV-77";
            grn.InvoiceDate.Text = TestService.Date(-40);
            grn.InPacks.Checked = true;
            grn.Gross.Text = grn.InvoiceValue.Text = "1,000";
            Line(("batch", "A1"), ("expiry", TestService.Date(200)), ("received", "100"), ("cost", "10"), ("sell", "4.50"));
            await grn.AddLine();
            Assert.Equal("300 (100 x 3)", grn.Lines.Items[0].SubItems[3].Text);
            Assert.Equal("3.33", grn.Lines.Items[0].SubItems[5].Text);
            Shot(f1, "50-grn-packs");
            f1.ClientSize = new System.Drawing.Size(784, 525);
            Shot(f1, "50b-grn-packs-small");
            await grn.Save();
            Assert.Contains("add up to Rs 1.00 less", _infos.Last());
            Assert.Equal(300, _t.Count("SELECT remaining_qty FROM batches"));

            await view.LoadData();
            Assert.Equal("1,000.00", view.Accounts.Items[0].SubItems[3].Text);
            Assert.Equal("1,000.00", view.Accounts.Items[0].SubItems[4].Text);       // due 10 days ago
            Shot(f, "51-suppliers");

            view.Tabs.Current = "invoices";
            await view.ShowTab();
            view.Invoices.Items[0].Selected = true;
            Shot(f, "52-supplier-invoices");
            Answer(("amount", "400"), ("method", "cheque"), ("cheque_no", "004512"), ("cheque_date", TestService.Date(3)));
            await view.RecordPayment();
            Assert.Equal(40000, _t.Count("SELECT amount_cents FROM supplier_payment_allocations"));

            view.Tabs.Current = "return";
            await view.ShowTab();
            view.Stock.Items[0].Selected = true;
            Answer(("qty", "30"));
            await view.SetQuantity();
            view.Reason.SelectedIndex = 1;
            view.Note.Text = "Crushed cartons";
            Shot(f, "53-supplier-return");
            await view.IssueReturn();
            Assert.Equal(270, _t.Count("SELECT remaining_qty FROM batches"));
            var doc = _printed.Last().Doc;
            Assert.Contains(doc, l => l.Left == "SUPPLIER RETURN SR000001");
            Assert.Contains(doc, l => l.Left == "CREDIT Rs" && l.Right == "99.90");
            Assert.NotNull(doc[0].Image);
            Shot(doc, "54-supplier-return-note");

            view.Tabs.Current = "statement";
            await view.ShowTab();
            Assert.Equal(3, view.Entries.Items.Count);
            Assert.Equal("500.10", view.Entries.Items[2].SubItems[5].Text);
            view.Entries.Items.Cast<ListViewItem>().Single(r => r.SubItems[1].Text == "SR000001").Selected = true;
            await view.PrintNote();
            Assert.Equal("Copy of SR000001", _printed.Last().Title);
            Shot(f, "55-supplier-statement");

            var pick = ReportView.PickFile;
            string folder = string.IsNullOrEmpty(Shots) ? _t.DataDir : Shots;
            try
            {
                foreach (var type in new[] { "pdf", "xlsx", "csv" })
                {
                    string path = Path.Combine(folder, "supplier-statement." + type);
                    ReportView.PickFile = _ => path;
                    await view.Export(type);
                    Assert.True(new FileInfo(path).Length > 0, type);
                }
            }
            finally { ReportView.PickFile = pick; }

            // the smallest window
            f.ClientSize = new System.Drawing.Size(784, 525);
            Shot(f, "56-supplier-statement-small");
            foreach (var (tab, name) in new[] { ("", "57-suppliers-small"), ("invoices", "58-supplier-invoices-small"), ("return", "59-supplier-return-small") })
            {
                view.Tabs.Current = tab;
                await view.ShowTab();
                Shot(f, name);
            }
            Assert.Empty(_errors);
        });
    }
}
