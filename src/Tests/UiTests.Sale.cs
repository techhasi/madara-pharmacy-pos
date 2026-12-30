using System;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using Madara.Client;
using Madara.Client.Views;
using Xunit;

namespace Madara.Tests
{
    /// <summary>The Sale screen's holds, quotations, wholesale, batch choice, alternatives and favourite buttons.</summary>
    public sealed partial class UiTests
    {
        private void Picks(string field, string startsWith)
        {
            var ask = Ui.Ask;
            Ui.Ask = (title, fields) =>
            {
                var choice = fields.FirstOrDefault(f => f.Name == field);
                if (choice == null) return ask(title, fields);
                Ui.Ask = ask;
                var given = ask(title, fields);
                given[field] = choice.Options.First(o => o.StartsWith(startsWith, StringComparison.Ordinal));
                return given;
            };
        }

        [Fact]
        public void A_sale_is_held_resumed_and_quoted() => Sta(async () =>
        {
            var x = _t.Stock(qty: 10, price: 2550, barcode: "4790001");
            var sale = new SlipView(await SignIn("assistant", "S1"));
            var f = Host(sale);
            sale.Search.Text = "4790001";
            await sale.ScanOrPick();

            await sale.Quotation();
            var quote = _printed.Last().Doc;
            Assert.Contains(quote, l => l.Left == "Quotation \u2014 not a bill");
            Assert.Contains(quote, l => l.Left.StartsWith("Valid until "));
            Assert.Contains(quote, l => l.Image != null);
            Assert.Single(sale.Lines);                                     // still on screen, nothing reserved
            Assert.Equal(0, _t.Count("SELECT COUNT(*) FROM stock_reservations"));
            Shot(quote, "40-quotation");

            Answer(("name", "Kumari"));
            Assert.True(sale.HandleKey(Keys.F6));
            await sale.Pending;
            Assert.Empty(sale.Lines);
            Assert.Equal(1, _t.Count("SELECT SUM(qty) FROM stock_reservations WHERE released_at IS NULL"));

            Answer(("action", "Resume"));
            await sale.HeldSales();
            Assert.Equal(1, sale.Lines.Single().Qty);
            Assert.Equal(1, _t.Count("SELECT COUNT(*) FROM stock_reservations WHERE released_at IS NULL"));
            await sale.Confirm();
            Assert.Equal(1, _t.Count("SELECT COUNT(*) FROM stock_reservations WHERE released_at IS NULL"));
            Assert.Equal(1, _t.Count("SELECT COUNT(*) FROM slips WHERE status='open' AND held_name IS NULL"));

            // a reprint, then the quotation put back on the screen after the price has moved
            Answer(("action", "Reprint"));
            await sale.Quotations();
            Assert.Contains(_printed.Last().Doc, l => l.Left.StartsWith("Quote no QT000001"));
            _t.Sql("UPDATE item_prices SET selling_price_cents=2600");
            Answer(("action", "Convert to slip"));
            await sale.Quotations();
            Assert.Equal(2600, sale.Lines.Single().Price);
            Assert.Contains("price is now 26.00, was 25.50", _infos.Last());
            Assert.Empty(_errors);
        });

        [Fact]
        public void Owner_marks_a_sale_wholesale_and_the_invoice_says_so() => Sta(async () =>
        {
            _t.Stock(qty: 10, price: 2500, barcode: "4790001");
            _t.Sql("UPDATE item_prices SET wholesale_price_cents=2000");
            var sale = new SlipView(await SignIn("owner", "O1"));
            var f = Host(sale);
            sale.Search.Text = "4790001";
            await sale.ScanOrPick();
            Answer(("buyer", "City Clinic"));
            sale.ToggleWholesale();
            Assert.Equal("Wholesale Rs 20.00", sale.Total.Text);
            Shot(f, "41-wholesale");
            await sale.Confirm();
            Assert.False(sale.Wholesale);                                 // the next sale is retail again

            var cashier = new CashierView(await SignIn("cashier", "C1"));
            var f2 = Host(cashier);
            Answer(("float", "0"));
            await cashier.OpenShift();
            cashier.SlipNo.Text = "SL000001";
            await cashier.LoadSlip();
            cashier.Cash.Text = "20";
            await cashier.Pay();
            var receipt = _printed.Last().Doc;
            Assert.Contains(receipt, l => l.Left == "WHOLESALE INVOICE");
            Assert.Contains(receipt, l => l.Left == "Buyer: City Clinic");
            Shot(receipt, "42-wholesale-invoice");
            Assert.Empty(_errors);

            var assistant = new SlipView(await SignIn("assistant", "S1"));
            var f3 = Host(assistant);
            Assert.DoesNotContain(Find<Button>(assistant), b => b.Text == "Wholesale");
        });

        [Fact]
        public void Another_batch_alternatives_and_favourites() => Sta(async () =>
        {
            var x = _t.Stock(qty: 5, price: 3000, expiryDays: 40, barcode: "4790001");
            _t.Sql($@"INSERT INTO batches(item_id,batch_no,expiry_date,received_qty,remaining_qty,cost_cents)
                      VALUES({x.Item},'LATER','{TestService.Date(400)}',5,5,100)");
            var cheap = _t.Stock(qty: 7, price: 1500);
            _t.Sql($"UPDATE items SET generic_name='Paracetamol 500mg' WHERE id IN ({x.Item},{cheap.Item})");
            var items = new[] { x.Item, cheap.Item }.Concat(Enumerable.Range(0, 10).Select(_ => _t.Stock().Item)).ToArray();

            // the owner picks the buttons in Settings
            var settings = new SettingsView(await SignIn("owner", "O1"));
            var f0 = Host(settings);
            await settings.LoadData();
            settings.Sections.Single(b => b.Text == "Favourite items").PerformClick();
            settings.FavouriteSearch.Text = "Medicine 2";
            await settings.FindFavourite();
            await settings.AddFavouriteChoice();
            await settings.RemoveFavourite();                              // the new one is left selected
            Assert.Empty(settings.FavouriteChosen.Items);
            await settings.AddFavouriteChoice();
            Assert.Single(settings.FavouriteChosen.Items);
            Shot(f0, "43-settings-favourites");
            await (await SignIn("owner", "O1")).Put<Newtonsoft.Json.Linq.JObject>("favourites", new Shared.FavouritesRequest { ItemIds = items.ToList() });

            var sale = new SlipView(await SignIn("assistant", "S1"));
            var f = Host(sale);
            await sale.LoadFavourites();
            Assert.Equal(12, sale.FavouriteButtons.Count);
            Assert.True(sale.HandleKey(Keys.Alt | Keys.D1));
            await sale.Pending;
            Assert.True(sale.HandleKey(Keys.F12));
            await sale.Pending;
            Assert.Equal(2, sale.Lines.Count);
            Shot(f, "44-favourites");

            // earliest expiry is the default; the seller may take the later batch
            sale.Cart.Items[0].Selected = true;
            Assert.Equal("B1", sale.Lines[0].BatchNo);
            Picks("batch", "LATER");
            Answer();
            await sale.ChangeBatch();
            Assert.Equal("LATER", sale.Lines[0].BatchNo);
            Assert.Equal(2, sale.Lines.Count);

            sale.Cart.Items[0].Selected = true;
            await sale.Alternatives();
            Assert.Equal("Medicine 2", sale.Items.Items.Cast<ListViewItem>().Single().SubItems[1].Text);
            Shot(f, "45-alternatives");

            // the smallest window keeps the bill lines and every button in reach
            f.ClientSize = new Size(784, 525);
            Application.DoEvents();
            Shot(f, "46-sale-small-alternatives");
            sale.HandleKey(Keys.Escape);
            await sale.Alternatives();                                     // nothing selected any more
            Assert.Contains("select a medicine", _errors.Single());
            await sale.AddFavourite(0);
            await sale.AddFavourite(1);
            Application.DoEvents();
            Assert.True(sale.Cart.Height >= 90, "bill lines are " + sale.Cart.Height + " px high");
            Shot(f, "47-sale-small");

            sale.Cart.Items[0].Selected = true;
            await sale.Confirm();
            Assert.Equal(1, _t.Count("SELECT COUNT(*) FROM slips"));
        });
    }
}
