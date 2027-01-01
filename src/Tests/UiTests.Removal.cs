using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;
using Madara.Client;
using Madara.Client.Views;
using Madara.Shared;
using Xunit;

namespace Madara.Tests
{
    public sealed partial class UiTests
    {
        /// <summary>Puts the focus on a list with its first row chosen, then presses Del.</summary>
        private static async Task Del(Madara.Client.View view, ListView list, int row = 0)
        {
            list.Items[row].Selected = true;
            list.Focus();
            Application.DoEvents();
            Assert.True(view.HandleKey(Keys.Delete));
            await view.Pending;
        }

        /// <summary>Records each question and answers No, then checks it was one where No is the default.</summary>
        private static List<string> SayNo()
        {
            var asked = new List<string>();
            Ui.Confirm = question => { Assert.True(Ui.Destructive, "No is not the default: " + question); asked.Add(question); return false; };
            return asked;
        }

        private static void Key(Control screen, string text, string key) => Assert.Equal(key, Buttons(screen).Single(b => b.Text == text).Key);

        [Fact]
        public void Products_and_users_are_removed_with_a_button_or_Del_and_No_is_the_default() => Sta(async () =>
        {
            var owner = await SignIn("owner", "O1");
            await owner.Post<object>("items", new CreateItemRequest { Code = "GONE", Name = "Gone Balm" });
            var items = new ItemsView(owner);
            var f = Host(items);
            await items.LoadData();
            Key(items, "Remove", "Del");

            var asked = SayNo();
            await Del(items, items.List);
            Assert.Single(asked);
            Assert.Equal(1, _t.Count("SELECT active FROM items"));

            Ui.Confirm = _ => true;
            await Del(items, items.List);
            Assert.Equal(0, _t.Count("SELECT active FROM items"));

            var users = new UserView(owner);
            var f1 = Host(users);
            await users.LoadData();
            Key(users, "Remove user", "Del");
            int row = users.Users.Items.Cast<ListViewItem>().Single(r => r.Text == "assistant").Index;
            asked = SayNo();
            await Del(users, users.Users, row);
            Assert.Single(asked);
            Assert.Equal(1, _t.Count("SELECT active FROM users WHERE username='assistant'"));
            Ui.Confirm = _ => true;
            await Del(users, users.Users, row);
            Assert.Equal(0, _t.Count("SELECT active FROM users WHERE username='assistant'"));
            Assert.Empty(_errors);
        });

        [Fact]
        public void A_customer_is_removed_from_the_customer_screen() => Sta(async () =>
        {
            var owner = await SignIn("owner", "O1");
            await owner.Post<CustomerDto>("customers", new CustomerRequest { Name = "Kamala", ConsentHistory = true });
            var view = new CustomersView(owner);
            var f = Host(view);
            await view.LoadData();
            view.Customers.Items[0].Selected = true;

            var asked = SayNo();
            await view.Remove();
            Assert.Single(asked);
            Assert.Equal(1, _t.Count("SELECT active FROM customers"));

            Ui.Confirm = _ => true;
            Key(view, "Remove customer", "F8");
            Assert.True(view.HandleKey(Keys.F8));
            await view.Pending;
            Assert.Equal(0, _t.Count("SELECT active FROM customers"));
        });

        [Fact]
        public void A_quotation_is_removed_from_the_quote_list() => Sta(async () =>
        {
            var x = _t.Stock(qty: 5);
            var assistant = await SignIn("assistant", "A1");
            await assistant.Post<QuotationDto>("quotations", new CreateQuotationRequest { Lines = { new QuotationLineRequest { ItemId = x.Item, Qty = 1 } } });
            var sale = new SlipView(assistant);
            var f = Host(sale);

            var asked = SayNo();
            Answer(("action", "Remove"));
            await sale.Quotations();
            Assert.Single(asked);
            Assert.Equal(0, _t.Count("SELECT COUNT(*) FROM quotations WHERE removed_at IS NOT NULL"));

            Ui.Confirm = _ => true;
            Answer(("action", "Remove"));
            await sale.Quotations();
            Assert.Equal(1, _t.Count("SELECT COUNT(*) FROM quotations WHERE removed_at IS NOT NULL"));
        });

        [Fact]
        public void The_owner_reverses_a_paid_out_and_the_cashier_cancels_a_slip() => Sta(async () =>
        {
            var x = _t.Stock(qty: 5);
            var till = _t.Till("C1");
            int shift = (int)till.Get("shifts/current").Body["id"];
            till.Ok($"shifts/{shift}/cash-movements", new { type = "paid_out", amount_cents = 500, reason = "courier" });
            var view = new CashierView(await SignIn("owner", "O1"));
            var f = Host(view);

            var asked = SayNo();
            Answer(("reason", "typed by mistake"));
            await view.ReverseCashMovement();
            Assert.Single(asked);
            Assert.Equal(1, _t.Count("SELECT COUNT(*) FROM cash_movements"));

            Ui.Confirm = _ => true;
            Answer(("reason", "typed by mistake"));
            await view.ReverseCashMovement();
            Assert.Equal(2, _t.Count("SELECT COUNT(*) FROM cash_movements"));

            view.SlipNo.Text = await MoneySlip(x, 2);
            await view.LoadSlip();
            await view.RefreshWaiting();
            Key(view, "Cancel slip", "Del");
            asked = SayNo();
            await view.CancelSlip();
            Assert.Single(asked);
            Assert.Equal(1, _t.Count("SELECT COUNT(*) FROM slips WHERE status='open'"));
            Ui.Confirm = _ => true;
            await Del(view, view.Waiting);
            Assert.Equal(1, _t.Count("SELECT COUNT(*) FROM slips WHERE status='cancelled'"));
            Assert.Empty(view.Waiting.Items);
            Assert.Empty(_errors);
        });

        [Fact]
        public void Lines_being_typed_in_are_removed_with_Del() => Sta(async () =>
        {
            var x = _t.Stock(qty: 10, barcode: "4790009");
            var owner = await SignIn("owner", "O1");

            var returns = new CreditNoteView(owner);
            var f = Host(returns);
            returns.Item.Text = "IT1";
            Answer(("qty", "1"));
            await returns.AddWithoutBill();
            Key(returns, "Remove line", "Del");
            await Del(returns, returns.Returns);
            Assert.Empty(returns.Chosen);
            Assert.Equal("Credit Rs 0.00", returns.Total.Text);

            var count = new StockCountView(owner);
            var f1 = Host(count);
            await count.LoadData();
            Answer(("name", "Shelf"), ("scope", "Everything"));
            await count.NewCount();
            count.Batches.Items[0].Selected = true;
            count.Counted.Text = "9";
            await count.Save();
            Key(count, "Remove figure", "Del");
            await Del(count, count.Batches);
            Assert.Equal(0, _t.Count("SELECT COUNT(*) FROM stock_count_lines"));
            Answer(("note", "Loose strip"), ("qty", "2"));
            await count.AddNote();
            await count.ToggleReview();
            await Del(count, count.Differences);
            Assert.Equal(0, _t.Count("SELECT COUNT(*) FROM stock_count_lines"));

            var form = new ProductForm(owner, null);
            form.Barcode.Text = "111";
            form.AddBarcode();
            Key(form, "Remove", "Del");
            form.Barcodes.SelectedIndex = 0;
            form.RemoveBarcode();
            Assert.Empty(form.Barcodes.Items);

            await owner.Put<object>("favourites", new FavouritesRequest { ItemIds = new List<int> { x.Item } });
            var settings = new SettingsView(owner);
            var f2 = Host(settings);
            await settings.LoadData();
            settings.Sections.Single(b => b.Text == "Favourite items").PerformClick();
            await settings.LoadFavouriteChoices();
            await Del(settings, settings.FavouriteChosen);
            Assert.Equal(0, _t.Count("SELECT COUNT(*) FROM favourite_keys"));

            settings.Sections.Single(b => b.Text == "Sales rules").PerformClick();
            var cards = settings.Inputs["card_companies"];
            cards.Text = "Visa\r\nMaster\r\nAmex";
            cards.SelectionStart = cards.Text.IndexOf("Master", StringComparison.Ordinal);
            Buttons(settings).Single(b => b.Text == "Remove line").PerformClick();
            Assert.Equal("Visa\r\nAmex", cards.Text);
        });

        [Fact]
        public void The_screens_with_lines_to_save_show_Del_on_their_remove_buttons() => Sta(async () =>
        {
            var owner = await SignIn("owner", "O1");
            Key(new GrnView(owner), "Remove line", "Del");
            Key(new SuppliersView(owner), "Remove from return", "Del");
        });
    }
}
