using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Madara.Client;
using Madara.Client.Payments;
using Madara.Client.Views;
using Madara.Shared;
using Xunit;

namespace Madara.Tests
{
    public class SavingTests
    {
        [Fact]
        public void Saving_is_the_amount_under_the_printed_price_plus_the_discount()
        {
            var lines = new (long? Mrp, long Price, int Qty)[]
            {
                (3000, 2500, 3),        // 500 under, three of them
                (2500, 2500, 2),        // at the printed price
                (2000, 2500, 4),        // above it: takes nothing away
                (null, 100, 5)          // no printed price recorded
            };
            Assert.Equal(1500, GrnMath.Saved(lines, 0));
            Assert.Equal(1733, GrnMath.Saved(lines, 233));
            Assert.Equal(0, GrnMath.Saved(new (long?, long, int)[] { (null, 100, 1) }, 0));
        }
    }

    public sealed partial class UiTests
    {
        [Fact]
        public void Bill_and_screen_show_what_was_saved_off_the_printed_price() => Sta(async () =>
        {
            var x = _t.Stock(qty: 20, discountBps: 500);
            // printed per pack of ten: 300.00 a pack is 30.00 a unit, and the unit sells at 25.00
            _t.Sql("UPDATE grn_lines SET retail_price_cents=30000, retail_per_unit=0, pack_size=10");
            var cashier = new CashierView(await SignIn("cashier", "C1"));
            var form = Host(cashier);
            await OpenShift(await SignIn("cashier", "C1"));
            cashier.SlipNo.Text = await MoneySlip(x, 2);
            await cashier.LoadSlip();
            Assert.Contains("You save 10.00", cashier.Totals.Text);
            cashier.DiscountType.SelectedItem = "percent";
            cashier.DiscountValue.Text = "5";
            cashier.DiscountReason.Text = "regular";
            Assert.Contains("You save 12.50", cashier.Totals.Text);
            Shot(form, "m10-cashier-saving");
            cashier.Cash.Text = "50";
            await cashier.Pay();
            Assert.Empty(_errors);
            var receipt = _printed.Last().Doc;
            Assert.Contains(receipt, l => l.Left == "You saved Rs 12.50");
            Assert.Contains(receipt, l => l.Left == "Discount" && l.Right == "-2.50");
            Shot(receipt, "m11-receipt-saving-mrp");
        });

        [Fact]
        public void Bill_with_nothing_saved_has_no_saving_line() => Sta(async () =>
        {
            var x = _t.Stock(qty: 20);
            var cashier = new CashierView(await SignIn("cashier", "C1"));
            var form = Host(cashier);
            await OpenShift(await SignIn("cashier", "C1"));
            cashier.SlipNo.Text = await MoneySlip(x, 1);
            await cashier.LoadSlip();
            Assert.DoesNotContain("You save", cashier.Totals.Text);
            cashier.Cash.Text = "25";
            await cashier.Pay();
            Assert.DoesNotContain(_printed.Last().Doc, l => l.Left.Contains("You saved") || l.Left.Contains("saving"));
        });

        [Fact]
        public void Payment_tiles_are_large_and_equal() => Sta(async () =>
        {
            var cashier = new CashierView(await SignIn("cashier", "C1"));
            var form = Host(cashier);
            var names = new[] { "Cash", "Card", "Pay later", "Cheque", "LankaQR", "Transfer", "Wallet", "Voucher" };
            foreach (var (width, height) in new[] { (1000, 590), (1166, 640), (1366, 697) })
            {
                form.ClientSize = new System.Drawing.Size(width, height);
                Application.DoEvents();
                var tiles = names.Select(n => Find<FlatButton>(cashier).Single(b => b.Text == n)).ToList();
                Assert.True(tiles.Max(t => t.Width) - tiles.Min(t => t.Width) <= 2 && tiles.Max(t => t.Height) - tiles.Min(t => t.Height) <= 2);
                Assert.True(tiles.Min(t => t.Width) >= 90 && tiles.Min(t => t.Height) >= 60, $"{width}: {tiles[0].Size}");
                Shot(form, "m12-tiles-" + width);
            }
            Assert.Equal(new[] { "F4", "F6", "F7" }, names.Take(3).Select(n => Find<FlatButton>(cashier).Single(b => b.Text == n).Key));
        });

        [Fact]
        public void Card_companies_are_buttons_and_the_amount_follows() => Sta(async () =>
        {
            var x = _t.Stock(qty: 20);
            var cashier = new CashierView(await SignIn("cashier", "C1"));
            var form = Host(cashier);
            form.ClientSize = new System.Drawing.Size(1166, 640);
            await OpenShift(await SignIn("cashier", "C1"));
            await cashier.LoadCardCompanies();
            cashier.SlipNo.Text = await MoneySlip(x, 2);
            await cashier.LoadSlip();
            FlatButton Named(string text) => Find<FlatButton>(cashier).Single(b => b.Text == text);

            Press(cashier, Keys.F6);
            Assert.Equal("50.00", cashier.Other.Text);
            Assert.Equal(new[] { "Alt+1", "Alt+2", "Alt+3", "Alt+4" }, new[] { "Visa", "Mastercard", "Amex", "Other" }.Select(n => Named(n).Key));
            Press(cashier, Keys.Alt | Keys.D2);
            Assert.Equal("Mastercard", cashier.CardCompany.SelectedItem);
            Assert.True(Named("Mastercard").Current);
            Assert.True(cashier.CardLast4.Focused);
            Assert.False(cashier.HandleKey(Keys.D3));               // a plain digit is typing
            Application.DoEvents();
            Assert.True(Named("Visa").Height >= 70 && Named("Visa").Bottom <= Named("Visa").Parent.Height, "card buttons " + Named("Visa").Parent.Size + " tile " + Named("Visa").Bounds);
            Assert.True(cashier.CardLast4.Parent.Parent.Height >= 40, "card details row is flattened");
            Shot(form, "m13-cashier-card-buttons");
            // every button is whole and inside its row, in a small window too
            foreach (var size in new[] { new System.Drawing.Size(800, 580), new System.Drawing.Size(1366, 697), new System.Drawing.Size(1166, 640) })
            {
                form.ClientSize = size;
                Application.DoEvents();
                foreach (var tile in new[] { "Visa", "Mastercard", "Amex", "Other" }.Select(Named))
                    Assert.True(tile.Height >= 70 && tile.Width >= 60 && tile.Bottom <= tile.Parent.Height && tile.Right <= tile.Parent.Width, size + ": " + tile.Bounds);
                var need = TextRenderer.MeasureText(cashier.Change.Text, cashier.Change.Font, new System.Drawing.Size(cashier.Change.Width, int.MaxValue), TextFormatFlags.WordBreak);
                Assert.True(need.Width <= cashier.Change.Width && need.Height <= cashier.Change.Height, size + " change needs " + need + " has " + cashier.Change.Size + " " + cashier.Change.Font.Size + " " + cashier.Change.Parent.Size);
                Shot(form, "m14-card-buttons-" + size.Width);
            }
            cashier.CardLast4.Focus();

            Named("Amex").Focus();
            Press(cashier, Keys.Left);
            Assert.True(Named("Mastercard").Focused);
            Named("Visa").PerformClick();
            Assert.Equal("Visa", cashier.CardCompany.SelectedItem);

            // back to cash: the filled-in card amount goes; an amount typed by hand stays
            Press(cashier, Keys.F4);
            Assert.Equal("", cashier.Other.Text);
            cashier.Cash.Text = "20";
            Press(cashier, Keys.F6);
            Assert.Equal("30.00", cashier.Other.Text);
            cashier.Other.Text = "10";
            Press(cashier, Keys.F4);
            Assert.Equal("10", cashier.Other.Text);

            await cashier.Pay();
            Assert.Equal("Not enough paid. Rs 20.00 is still due.", _errors.Single());
            Assert.Equal(0, _t.Count("SELECT COUNT(*) FROM bills"));
            _errors.Clear();

            cashier.Cash.Text = "";
            Press(cashier, Keys.F6);
            Named("Visa").PerformClick();
            cashier.Other.Text = "50";
            cashier.CardLast4.Text = "1234";
            await cashier.Pay();
            Assert.Empty(_errors);
            Assert.Equal(1, _t.Count("SELECT COUNT(*) FROM bill_payments WHERE card_company='Visa' AND card_last4='1234' AND amount_cents=5000"));

            // companies the owner adds get a button too, after the four
            _t.Sql("UPDATE settings SET value=value || char(10) || 'UnionPay' WHERE key='card_companies'");
            await cashier.LoadCardCompanies();
            Assert.Equal("Alt+5", Named("UnionPay").Key);
            foreach (var name in new[] { "Visa", "Mastercard", "Amex", "Other" }) Assert.NotNull(Named(name));
        });

        private static Control Focus(Control root)
        {
            while (root is IContainerControl holder && holder.ActiveControl != null) root = holder.ActiveControl;
            return root;
        }

        /// <summary>Keys as a keyboard or scanner sends them: the screen first, then whatever has the focus.</summary>
        private static async Task Type(CashierView view, string text)
        {
            foreach (char c in text)
            {
                var key = c == '\n' ? Keys.Enter : char.IsDigit(c) ? Keys.D0 + (c - '0') : (Keys)char.ToUpperInvariant(c);
                if (view.HandleKey(key)) continue;
                var at = Focus(view);
                if (at is TextBox box)
                {
                    if (c == '\n') typeof(Control).GetMethod("OnKeyDown", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(box, new object[] { new KeyEventArgs(Keys.Enter) });
                    else if (box.MaxLength == 0 || box.TextLength - box.SelectionLength < box.MaxLength) box.SelectedText = c.ToString();
                }
                else if (c == '\n' && at is Button button) button.PerformClick();
                await view.Pending;
            }
            await view.Pending;
        }

        private async Task<(CashierView View, Form Form)> Counter((int Item, int Batch) x, int qty)
        {
            var cashier = new CashierView(await SignIn("cashier", "C1"));
            var form = Host(cashier);
            await OpenShift(await SignIn("cashier", "C1"));
            await cashier.LoadCardCompanies();
            cashier.SlipNo.Text = await MoneySlip(x, qty);
            await cashier.LoadSlip();
            return (cashier, form);
        }

        private static FlatButton Button(Control view, string text) => Find<FlatButton>(view).Single(b => b.Text == text);

        [Fact]
        public void A_scan_while_the_card_buttons_have_the_focus_goes_to_the_bill_number() => Sta(async () =>
        {
            var x = _t.Stock(qty: 20);
            var (cashier, form) = await Counter(x, 2);
            var next = await MoneySlip(x, 1);
            Press(cashier, Keys.F6);
            Assert.True(Button(cashier, "Visa").Focused);
            await Type(cashier, next + "\n");
            Assert.Equal(next, cashier.Slip.SlipNo);                // loaded, not paid
            Assert.Null(cashier.CardCompany.SelectedItem);
            Assert.Equal(0, _t.Count("SELECT COUNT(*) FROM bills"));

            // a number scanned there picks no card and saves nothing
            Press(cashier, Keys.F6);
            await Type(cashier, "4790001");
            Assert.Null(cashier.CardCompany.SelectedItem);
            Assert.Equal(0, _t.Count("SELECT COUNT(*) FROM bills"));

            // nor does a slip scanned into the last 4 or the reference
            foreach (var box in new[] { cashier.CardLast4, cashier.Reference })
            {
                Button(cashier, "Visa").PerformClick();
                box.Focus();
                await Type(cashier, next + "\n");
                Assert.Equal(next, cashier.Slip.SlipNo);
                Assert.Equal(0, _t.Count("SELECT COUNT(*) FROM bills"));
                Press(cashier, Keys.F6);
            }
            Assert.Empty(_errors);
        });

        [Fact]
        public void Digits_typed_in_the_last_4_are_digits_and_Enter_saves_once_all_four_are_there() => Sta(async () =>
        {
            var x = _t.Stock(qty: 20);
            var (cashier, form) = await Counter(x, 2);
            Press(cashier, Keys.F6);
            Press(cashier, Keys.Alt | Keys.D2);
            await Type(cashier, "12\n");
            await Type(cashier, "\n");
            Assert.Equal(0, _t.Count("SELECT COUNT(*) FROM bills"));
            await Type(cashier, "3456");                            // two too many: a scan, not the last 4
            await Type(cashier, "\n");
            Assert.Equal("", cashier.CardLast4.Text);
            Assert.Equal(0, _t.Count("SELECT COUNT(*) FROM bills"));
            Assert.Equal("Mastercard", cashier.CardCompany.SelectedItem);
            await Type(cashier, "1234\n");
            Assert.Empty(_errors);
            Assert.Equal(1, _t.Count("SELECT COUNT(*) FROM bill_payments WHERE card_company='Mastercard' AND card_last4='1234'"));
        });

        [Fact]
        public void Cash_keys_turn_the_screen_to_cash() => Sta(async () =>
        {
            var x = _t.Stock(qty: 20);
            var (cashier, form) = await Counter(x, 2);
            foreach (var key in new[] { "Exact", "+ Rs 500" })
            {
                Press(cashier, Keys.F6);
                Button(cashier, key).PerformClick();
                Assert.True(Button(cashier, "Cash").Current);
                Assert.False(Button(cashier, "Card").Current);
                Assert.Equal("", cashier.Other.Text);
                cashier.Cash.Clear();
            }
            Press(cashier, Keys.F6);
            Button(cashier, "Exact").PerformClick();
            await cashier.Pay();
            Assert.Empty(_errors);
            Assert.Equal(1, _t.Count("SELECT COUNT(*) FROM bill_payments"));
            Assert.Equal(1, _t.Count("SELECT COUNT(*) FROM bill_payments WHERE method='cash' AND amount_cents=5000"));
        });

        [Fact]
        public void Enter_moves_down_the_discount_to_the_cash_and_saves() => Sta(async () =>
        {
            var x = _t.Stock(qty: 20, discountBps: 500);
            var (cashier, form) = await Counter(x, 2);
            cashier.DiscountType.SelectedItem = "percent";
            cashier.DiscountValue.Focus();
            await Type(cashier, "5\n");
            Assert.True(cashier.DiscountReason.Focused);
            await Type(cashier, "staff\n");
            Assert.True(cashier.Cash.Focused);
            await Type(cashier, "50\n");
            Assert.Empty(_errors);
            Assert.Equal(1, _t.Count("SELECT COUNT(*) FROM bills WHERE net_cents=4750 AND change_cents=250"));
        });

        [Fact]
        public void A_filled_amount_follows_a_later_discount() => Sta(async () =>
        {
            var x = _t.Stock(qty: 20, discountBps: 500);
            var (cashier, form) = await Counter(x, 2);
            Press(cashier, Keys.F6);
            Assert.Equal("50.00", cashier.Other.Text);
            cashier.DiscountType.SelectedItem = "percent";
            cashier.DiscountValue.Text = "5";
            Assert.Equal("47.50", cashier.Other.Text);
            cashier.DiscountType.SelectedItem = "none";
            Assert.Equal("50.00", cashier.Other.Text);
        });

        [Fact]
        public void An_approved_amount_stays_when_the_owner_override_is_cancelled() => Sta(async () =>
        {
            var x = _t.Stock(qty: 20, discountBps: 500);
            var fake = new FakeTerminal();
            string file = TerminalChoice.FilePath;
            TerminalChoice.FilePath = System.IO.Path.Combine(_t.DataDir, "devices.txt");
            PaymentDevices.CardDrivers["fake"] = () => fake;
            try
            {
                TerminalChoice.Save("fake", "");
                var (cashier, form) = await Counter(x, 2);
                Press(cashier, Keys.F6);
                Button(cashier, "Visa").PerformClick();
                cashier.DiscountType.SelectedItem = "percent";
                cashier.DiscountValue.Text = "20";                  // over the limit: the owner is asked
                cashier.DiscountReason.Text = "regular";
                var ask = Ui.Ask;
                Ui.Ask = (title, fields) => null;
                try { await cashier.Pay(); }
                finally { Ui.Ask = ask; }
                Assert.Equal(1, fake.Charges);
                Press(cashier, Keys.F4);
                Button(cashier, "Exact").PerformClick();
                cashier.DiscountValue.Text = "5";
                Assert.Equal("40.00", cashier.Other.Text);          // the money taken is still on the bill
            }
            finally
            {
                PaymentDevices.CardDrivers.Remove("fake");
                TerminalChoice.FilePath = file;
            }
        });

        [Fact]
        public void Cancelling_a_card_bill_offers_no_cash() => Sta(async () =>
        {
            var x = _t.Stock(qty: 20);
            var (cashier, form) = await Counter(x, 1);
            Press(cashier, Keys.F6);
            Button(cashier, "Visa").PerformClick();
            await cashier.Pay();
            var owner = await SignIn("owner", "O1");
            Answer(("reason", "wrong"), ("stock", "1"));
            Assert.True(await BillActions.Cancel(owner, await BillActions.ByInvoice(owner, "BL000001")));
            Assert.Contains("No cash refund on money paid by card or pay later.", _infos.Last());
            Assert.DoesNotContain("refund it against", _infos.Last());
        });

        [Fact]
        public void A_reprint_keeps_the_printed_price_of_the_deliveries_confirmed_before_the_sale() => Sta(async () =>
        {
            var x = _t.Stock(qty: 20);
            _t.Sql("UPDATE grn_lines SET retail_price_cents=3000, retail_per_unit=1");
            var owner = _t.Login("owner", "O1");
            // a second delivery of the same batch, entered now with a higher printed price and confirmed only after the sale
            var first = await (await SignIn("owner", "O1")).Get<Newtonsoft.Json.Linq.JObject>($"items/{x.Item}/batches");
            var batch = first["batches"][0];
            var grn = owner.Ok("grns", new
            {
                supplier_id = (int)_t.Count("SELECT id FROM suppliers LIMIT 1"), invoice_no = "LATER", invoice_date = TestService.Date(0),
                invoice_gross_cents = 2000, invoice_discount_cents = 0, invoice_total_cents = 2000,
                lines = new[] { new { item_id = x.Item, batch_no = (string)batch["batch_no"], expiry_date = (string)batch["expiry_date"], ordered_qty = 1,
                                      received_qty = 1, free_qty = 0, unit_cost_cents = 2000, selling_price_cents = 2500, wholesale_price_cents = 2500,
                                      retail_price_cents = 4000, retail_per_unit = true } }
            });
            var (cashier, form) = await Counter(x, 2);
            cashier.Cash.Text = "50";
            await cashier.Pay();
            Assert.Contains(_printed.Last().Doc, l => l.Left == "You saved Rs 10.00");

            Thread.Sleep(1100);                                     // times are kept to the second
            owner.Ok($"grns/{grn["id"]}/confirm");
            var api = await SignIn("cashier", "C1");
            var bill = await BillActions.ByInvoice(api, "BL000001");
            Assert.Contains(Printing.Receipt(bill, copy: true), l => l.Left == "You saved Rs 10.00");
            cashier.SlipNo.Text = await MoneySlip(x, 2);
            await cashier.LoadSlip();
            Assert.Contains("You save 30.00", cashier.Totals.Text);       // the next sale takes the new price
            Assert.Empty(_errors);
        });
    }
}
