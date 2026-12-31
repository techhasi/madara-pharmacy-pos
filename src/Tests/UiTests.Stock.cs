using System.Drawing;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;
using Madara.Client;
using Madara.Client.Views;
using Xunit;

namespace Madara.Tests
{
    public sealed partial class UiTests
    {
        private static void Offscreen(Form form)
        {
            form.StartPosition = FormStartPosition.Manual;
            form.Location = new Point(-4000, -4000);
            form.Show();
            Application.DoEvents();
        }

        [Fact]
        public void Products_are_edited_and_made_in_the_product_form() => Sta(async () =>
        {
            var x = _t.Stock(qty: 10, price: 2550, barcode: "4790001");
            var items = new ItemsView(await SignIn("owner", "O1"));
            var f = Host(items);
            f.ClientSize = new Size(784, 525);
            await items.LoadData();
            items.List.Items[0].Selected = true;
            var open = ProductForm.Open;
            try
            {
                ProductForm.Open = async form =>
                {
                    Offscreen(form);
                    Assert.Equal("Medicine 1", form.ProductName.Text);
                    Assert.Equal("25.50", form.Selling.Text);
                    form.ProductName.Text = "Panadol 500mg";
                    form.Generic.Text = "Paracetamol";
                    form.Rack.Text = "A-3";
                    form.Min.Text = "20";
                    form.Selling.Text = "27.00";
                    form.Barcode.Text = "555";
                    form.AddBarcode();
                    Shot(form, "stock-1-edit-product");
                    var body = form.Controls.OfType<FlowLayoutPanel>().Single(p => p.AutoScroll);
                    body.AutoScrollPosition = new Point(0, 1000);
                    Shot(form, "stock-2-edit-product-scrolled");
                    await form.Save();
                };
                await items.Edit();
                Assert.Empty(_errors);
                Assert.Equal("Panadol 500mg", items.List.Items[0].SubItems[1].Text);
                Assert.Equal(2700, _t.Count("SELECT selling_price_cents FROM item_prices ORDER BY id DESC LIMIT 1"));
                Assert.Equal(2, _t.Count($"SELECT COUNT(*) FROM item_barcodes WHERE item_id={x.Item}"));
                Shot(f, "stock-3-products-small");

                ProductForm.Open = async form =>
                {
                    Offscreen(form);
                    form.Code.Text = "NEW1";
                    form.ProductName.Text = "Amoxicillin";
                    form.Rack.Text = "B-1";
                    form.Selling.Text = "12.50";
                    Shot(form, "stock-4-new-product");
                    await form.Save();
                };
                await items.Add();
                Assert.Empty(_errors);
                Assert.Equal(1, _t.Count("SELECT COUNT(*) FROM items WHERE code='NEW1' AND rack_location='B-1'"));
            }
            finally { ProductForm.Open = open; }
        });

        [Fact]
        public void Stock_is_adjusted_on_its_screen() => Sta(async () =>
        {
            var x = _t.Stock(qty: 10, barcode: "4790001");
            var view = new StockAdjustmentView(await SignIn("owner", "O1"));
            var f = Host(view);
            await view.LoadData();
            view.Search.Text = "4790001";
            await view.Find();
            Assert.Equal("10", view.Current.Text);
            view.Counted.Text = "8";
            Assert.Equal("-2", view.Difference.Text);
            view.Reason.SelectedItem = "Damaged";
            view.Note.Text = "broken strip";
            await view.Save();
            Assert.Empty(_errors);
            Assert.Equal(8, _t.Remaining(x));
            Assert.Equal("8", view.Current.Text);
            Assert.Equal("-2", view.Recent.Items[0].SubItems[5].Text);
            view.Counted.Text = "7";
            Shot(f, "stock-5-adjustment");
            f.ClientSize = new Size(784, 525);
            Application.DoEvents();
            Shot(f, "stock-6-adjustment-small");

            // someone else changes the batch while the screen still shows 8
            _t.Sql("UPDATE batches SET remaining_qty=6");
            await Assert.ThrowsAsync<ApiException>(() => view.Save());
            Assert.Equal("6", view.Current.Text);
            Assert.Equal(6, _t.Remaining(x));
        });

        [Fact]
        public void Expiry_screen_filters_by_band() => Sta(async () =>
        {
            foreach (int days in new[] { 3, 20, 45, 80, 150, 300 }) _t.Stock(expiryDays: days);
            var view = new ExpiryView(await SignIn("owner", "O1"));
            var f = Host(view);
            f.ClientSize = new Size(784, 525);
            await view.LoadData();
            Assert.Equal(6, view.Batches.Items.Count);
            Shot(f, "stock-7-expiry-all-small");
            view.Bands.Controls.OfType<Button>().Single(b => b.Text.StartsWith("31-60")).PerformClick();
            await view.Pending;
            Assert.Equal("31-60 days", Assert.Single(view.Batches.Items.Cast<ListViewItem>()).SubItems[5].Text);
            view.Days.Text = "25";
            await view.LoadData();
            Assert.Equal(2, view.Batches.Items.Count);
            Shot(f, "stock-8-expiry-days-small");
        });

        [Fact]
        public void Chosen_staff_get_the_stock_screens_and_the_owner_sets_who() => Sta(async () =>
        {
            var users = new UserView(await SignIn("owner", "O1"));
            var f = Host(users);
            await users.LoadData();
            users.Users.Items.Cast<ListViewItem>().Single(r => r.Text == "cashier").Selected = true;
            Answer(("stock", "1"));
            await users.Edit();
            Assert.Equal(1, _t.Count("SELECT can_manage_stock FROM users WHERE username='cashier'"));
            Shot(f, "stock-9-users");

            var api = await SignIn("cashier", "C1");
            // owner's rule: chosen staff also receive goods
            Assert.Equal("Slip,Cashier,Returns,Bills,Claim bills,Customers,Accounts,Items,Stock adjustment,Stock count,Goods received,Purchase orders,Reorder,Price update,Attendance", string.Join(",", MainForm.ViewsFor(api).Select(v => v.Title)));
        });
    }
}
