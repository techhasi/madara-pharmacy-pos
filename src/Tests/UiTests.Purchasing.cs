using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;
using Madara.Client;
using Madara.Client.Views;
using Madara.Shared;
using MigraDoc.Rendering;
using Xunit;

namespace Madara.Tests
{
    public sealed partial class UiTests
    {
        private Action<PurchaseOrderForm> _onOrder;

        private void OrderForms()
            => PurchaseOrderForm.Open = async form =>
            {
                form.StartPosition = FormStartPosition.Manual;
                form.Location = new Point(-4000, -4000);
                form.Show();
                await form.LoadSuppliers();
                _onOrder?.Invoke(form);
                for (int i = 0; i < 500 && form.Saved == null; i++) await Task.Delay(10);
                Assert.NotNull(form.Saved);
            };

        [Fact]
        public void Purchase_order_is_made_printed_sent_and_received_through_the_screens() => Sta(async () =>
        {
            var a = _t.Stock(qty: 5, cost: 2000, barcode: "4790001");
            var b = _t.Stock(qty: 5, cost: 500);
            var owner = await SignIn("owner", "O1");
            var print = PurchaseOrderPrint.Print;
            var pick = ReportView.PickFile;
            try
            {
                OrderForms();
                var view = new PurchaseOrderView(owner);
                var f = Host(view);
                await view.LoadData();
                Assert.True(view.Empty.Visible);
                Shot(f, "wpb-po-empty");

                _onOrder = async form =>
                {
                    form.Supplier.SelectedIndex = 0;
                    form.Item.Text = "4790001";
                    form.Qty.Text = "40";
                    await form.Add();
                    form.Item.Text = "IT2";
                    form.Qty.Text = "10";
                    await form.Add();
                    Assert.Equal(2, form.Lines.Items.Count);
                    Shot(form, "wpb-po-form");
                    await form.Save();
                };
                await view.New();
                Assert.False(view.Empty.Visible);
                Assert.Equal("850.00", view.Orders.Items[0].SubItems[5].Text);
                Assert.Equal(2, view.Lines.Items.Count);
                Shot(f, "wpb-po-draft");

                // A4: the page is drawn to a bitmap, the PDF to a file
                MigraDoc.DocumentObjectModel.Document printed = null;
                PurchaseOrderPrint.Print = (title, doc) => { printed = doc; return true; };
                await view.Print();                 // Confirm answers yes: marked sent
                Assert.NotNull(printed);
                Assert.Equal("Sent", view.Orders.Items[0].SubItems[3].Text);
                var renderer = new DocumentRenderer(printed);
                renderer.PrepareDocument();
                Assert.Equal(1, renderer.FormattedDocument.PageCount);
                using (var page = new Bitmap(827, 1169))
                {
                    page.SetResolution(100, 100);
                    using (var g = Graphics.FromImage(page))
                    {
                        g.Clear(Color.White);
                        PurchaseOrderPrint.DrawPage(g, renderer, 1);
                    }
                    if (!string.IsNullOrEmpty(Shots)) page.Save(Path.Combine(Shots, "wpb-po-a4.png"), ImageFormat.Png);
                }
                string pdf = Path.Combine(string.IsNullOrEmpty(Shots) ? _t.DataDir : Shots, "wpb-po.pdf");
                ReportView.PickFile = _ => pdf;
                await view.SavePdf();
                Assert.True(new FileInfo(pdf).Length > 0);

                // Receive opens goods received with the supplier and what is outstanding
                string opened = null, filter = null;
                view.Navigate += (title, x) => { opened = title; filter = x; };
                await view.Receive();
                Assert.Equal("Goods received", opened);
                var grn = new GrnView(owner);
                var g1 = Host(grn);
                grn.Choose(filter);
                grn.Activated();
                await grn.Pending;
                Assert.Equal("Supplier", grn.Suppliers.SelectedItem.ToString());
                Assert.Equal(new[] { "40", "10" }, grn.Outstanding.Items.Cast<ListViewItem>().Select(r => r.SubItems[1].Text));
                Shot(g1, "wpb-grn-from-po");

                string offered = null;
                _onLine = form => offered = form.Box("received").Text;
                Line(("batch", "N1"), ("expiry", TestService.Date(300)), ("cost", "20"), ("sell", "25"), ("received", "30"));
                await grn.EnterOrderLine();
                Assert.Single(grn.Outstanding.Items.Cast<ListViewItem>());
                grn.InvoiceNo.Text = "INV-PO";
                grn.Gross.Text = grn.InvoiceValue.Text = "600";
                await grn.Save();
                Assert.False(grn.OrderPanel.Visible);
                Assert.Equal(1, _t.Count("SELECT COUNT(*) FROM grns WHERE purchase_order_id=1 AND status='confirmed'"));
                Assert.Equal(30, _t.Count("SELECT SUM(received_qty) FROM purchase_order_lines"));

                await view.LoadData();
                Assert.Equal("Part received", view.Orders.Items[0].SubItems[3].Text);
                Shot(f, "wpb-po-part");

                // the rest: the quantity still to come is offered
                await grn.ReceiveOrder(1);
                _onLine = form => offered = form.Box("received").Text;
                Line(("batch", "N2"), ("expiry", TestService.Date(300)), ("cost", "20"), ("sell", "25"));
                await grn.EnterOrderLine();
                Assert.Equal("10", offered);
                Assert.False(grn.OverNote.Visible);
                _onLine = null;
                grn.Item.Text = "IT2";
                Line(("batch", "N3"), ("expiry", TestService.Date(300)), ("cost", "5"), ("sell", "25"), ("received", "15"));
                await grn.AddLine();
                Assert.Equal("More than ordered: Medicine 2 (+5)", grn.OverNote.Text);
                Shot(g1, "wpb-grn-over-order");
                Assert.True(grn.HandleKey(Keys.F4));
                Assert.False(grn.OrderPanel.Visible);

                await view.CloseOrder();
                Assert.Equal(1, _t.Count("SELECT COUNT(*) FROM purchase_orders WHERE status='closed'"));
                f.ClientSize = new Size(800, 560);
                Shot(f, "wpb-po-small");
                g1.ClientSize = new Size(800, 560);
                Shot(g1, "wpb-grn-from-po-small");
                Assert.Empty(_errors);
            }
            finally
            {
                PurchaseOrderPrint.Print = print;
                ReportView.PickFile = pick;
            }
        });

        [Fact]
        public void Order_lines_follow_the_chosen_order_through_the_normal_load() => Sta(async () =>
        {
            var a = _t.Stock(barcode: "4790001");
            var b = _t.Stock();
            var api = _t.Login("owner", "SEED");
            foreach (var (item, qty) in new[] { (a.Item, 11), (b.Item, 22) })
                api.Ok("purchase-orders", new { supplier_id = 1, lines = new[] { new { item_id = item, qty } } });
            OrderForms();
            var view = new PurchaseOrderView(await SignIn("owner", "O1"));
            var said = new List<string>();
            view.Status += said.Add;
            var f = Host(view);
            string Ordered() => string.Join(",", view.Lines.Items.Cast<ListViewItem>().Select(r => r.SubItems[2].Text));

            view.Activated();
            await view.Pending;
            Assert.Equal("22", Ordered());
            view.Orders.Items[1].Selected = true;
            await Until(() => Ordered() == "11");

            _onOrder = async form =>
            {
                form.Supplier.SelectedIndex = 0;
                form.Item.Text = "4790001";
                form.Qty.Text = "33";
                await form.Add();
                await form.Save();
            };
            Assert.True(view.HandleKey(Keys.F2));
            await view.Pending;
            Assert.Equal("33", Ordered());
            Assert.DoesNotContain(said, m => m.StartsWith("Still working"));
            Assert.Empty(_errors);
        });

        [Fact]
        public void Reorder_screen_lists_the_need_and_adds_it_to_an_order() => Sta(async () =>
        {
            var a = _t.Stock(qty: 3, cost: 2000);
            _t.Sql($"UPDATE items SET min_stock=20, pack_size=10 WHERE id={a.Item}");
            var owner = await SignIn("owner", "O1");
            var view = new ReorderView(owner);
            var f = Host(view);
            await view.LoadData();
            var row = view.List.Items[0];
            Assert.Equal("20", row.SubItems[7].Text);
            Assert.Equal("400.00", row.SubItems[9].Text);
            Shot(f, "wpb-reorder");
            view.Supplier.SelectedIndex = 1;
            await view.AddToOrder();
            Assert.Equal(20, _t.Count("SELECT qty FROM purchase_order_lines"));
            Assert.Empty(view.List.Items.Cast<ListViewItem>());
            Assert.True(view.Empty.Visible);
            Shot(f, "wpb-reorder-empty");

            var preparer = new ReorderView(await SignIn("preparer", "P1"));
            var f2 = Host(preparer);
            await preparer.LoadData();
            Assert.DoesNotContain("Estimate Rs", preparer.List.Columns.Cast<ColumnHeader>().Select(c => c.Text));
            Assert.DoesNotContain(Buttons(preparer), x => x.Text == "Add to PO");
            Shot(f2, "wpb-reorder-preparer");
            Assert.Empty(_errors);
        });

        [Fact]
        public void Price_update_previews_applies_and_compares_suppliers() => Sta(async () =>
        {
            var a = _t.Stock(price: 2500, cost: 2000);
            _t.Sql("UPDATE grn_lines SET retail_price_cents=2500, retail_per_unit=1");
            var view = new PriceUpdateView(await SignIn("owner", "O1"));
            var f = Host(view);
            await view.LoadData();
            view.All.Checked = true;
            view.Selling.Text = "-30";
            await view.ShowPreview();
            Assert.Equal("17.50", view.Preview.Items[0].SubItems[4].Text);
            Assert.Equal("Below cost, Off retail", view.Preview.Items[0].SubItems[8].Text);
            Shot(f, "wpb-price-preview-below-cost");
            view.Selling.Text = "+10";
            Assert.Empty(view.Preview.Items.Cast<ListViewItem>());       // a change needs a new preview
            await view.ShowPreview();
            await view.Apply();
            Assert.Equal(2750, _t.Count("SELECT selling_price_cents FROM item_prices ORDER BY id DESC LIMIT 1"));
            Assert.StartsWith("1 price(s) changed", view.Summary.Text);
            Shot(f, "wpb-price-applied");

            view.Tabs.Current = "compare";
            await view.ShowTab();
            Assert.Equal("Cheapest", view.Compare.Items[0].SubItems[7].Text);
            Assert.Equal("20.00", view.Compare.Items[0].SubItems[3].Text);
            Shot(f, "wpb-price-comparison");
            view.Tabs.Current = "";
            await view.ShowTab();
            f.ClientSize = new Size(800, 560);
            Shot(f, "wpb-price-small");
            Assert.Empty(_errors);
        });
    }
}
