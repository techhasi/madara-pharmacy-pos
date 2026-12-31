using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using System.Windows.Forms;
using Madara.Client;
using Madara.Client.Views;
using Madara.Shared;
using Xunit;
using View = Madara.Client.View;

namespace Madara.Tests
{
    /// <summary>Key badges, the status bar, the side-menu icons, the expiry bar and the Sale search columns.</summary>
    public sealed partial class UiTests
    {
        private static IEnumerable<FlatButton> Buttons(Control root)
            => root.Controls.Cast<Control>().SelectMany(c => (c is FlatButton b ? new[] { b } : new FlatButton[0]).Concat(Buttons(c)));

        private static void HasKey(Control screen, string text, string key)
            => Assert.Equal(key, Buttons(screen).Single(b => b.Text == text).Key);

        private static async Task Until(Func<bool> done)
        {
            for (int i = 0; i < 500 && !done(); i++) await Task.Delay(10);
            Assert.True(done(), "the screen did not finish");
        }

        [Fact]
        public void Buttons_show_their_keys() => Sta(async () =>
        {
            _t.Stock(qty: 5, barcode: "4790001");
            var sale = new SlipView(await SignIn("assistant", "S1"));
            var f = Host(sale);
            sale.Search.Text = "4790001";
            await sale.ScanOrPick();
            foreach (var (text, key) in new[] { ("Add", "F2"), ("Save slip", "F5"), ("Remove", "Del"), ("New sale", "Esc"), ("Return", "F9"),
                                                ("Batch", "F8"), ("Alternatives", "F4"), ("Hold", "F6"), ("Held sales", "F7") })
            {
                HasKey(sale, text, key);
                var button = Buttons(sale).Single(b => b.Text == text);
                // the words and the badge both fit
                Assert.True(TextRenderer.MeasureText(text, button.Font).Width + TextRenderer.MeasureText(key, Theme.Small).Width <= button.Width, text + " is cut off");
                // the badge must not widen the button again at each layout
                if (button.AutoSize && button.Dock == DockStyle.None)
                    Assert.True(button.Width <= 200, text + " has grown to " + button.Width);
            }
            var strip = (Label)sale.Controls["keys"];
            foreach (var key in new[] { "F2", "F3", "F4", "F5", "F6", "F7", "F8", "F9", "F10", "Del", "Esc" }) Assert.Contains(key, strip.Text);
            Assert.True(TextRenderer.MeasureText(strip.Text, strip.Font).Width <= strip.Width, "the key strip is cut off");
            Shot(f, "shell-keys-sale");

            f.ClientSize = new Size(800, 580);                     // the room a screen has in the smallest main window
            Application.DoEvents();
            Assert.True(TextRenderer.MeasureText(strip.Text, strip.Font).Width <= strip.Width, "the key strip is cut off in a small window");
            var add = Buttons(sale).Single(b => b.Text == "Add");
            Assert.True(add.Top < 40 && add.Right <= add.Parent.Width, "Add has left the entry line");
            Shot(f, "shell-keys-sale-small");

            var dispense = new DispenseView(await SignIn("pharmacist", "P1"));
            var f2 = Host(dispense);
            HasKey(dispense, "Dispense", "F5");
            HasKey(dispense, "Load", "Enter");
            Shot(f2, "shell-keys-dispense");

            var owner = await SignIn("owner", "O1");
            var expiry = new ExpiryView(owner);
            var f3 = Host(expiry);
            await expiry.LoadData();
            HasKey(expiry, "Show", "Enter");
            Shot(f3, "shell-keys-expiry");

            var items = new ItemsView(owner);
            var f4 = Host(items);
            await items.LoadData();
            HasKey(items, "Batches", "Enter");
            Shot(f4, "shell-keys-items");

            using (var form = new ProductForm(owner, null) { StartPosition = FormStartPosition.Manual, Location = new Point(-4000, -4000), ShowInTaskbar = false })
            {
                form.Show();
                HasKey(form, "Save", "Enter");
                HasKey(form, "Cancel", "Esc");
                Shot(form, "shell-keys-product");
            }

            var plain = Make.Button("Save", () => { });
            int without = plain.GetPreferredSize(Size.Empty).Width;
            Assert.True(Theme.KeyHint(plain, "F5").GetPreferredSize(Size.Empty).Width > without);
            Assert.Equal("Save", plain.Text);
            Assert.Empty(_errors);
        });

        [Fact]
        public void Status_bar_shows_who_shift_connection_shop_time_and_version() => Sta(async () =>
        {
            var api = await SignIn("owner", "O1");
            var main = new MainForm(api) { StartPosition = FormStartPosition.Manual, Location = new Point(-4000, -4000), ShowInTaskbar = false };
            main.ClientSize = new Size(1000, 640);
            main.Show();
            await Until(() => main.ShopName.Text == "Madara Pharmacy");
            Assert.Equal("owner (owner)", main.Who.Text);
            Assert.Equal("No shift", main.ShiftState.Text);
            Assert.Equal("Connected", main.Online.Text);
            Assert.StartsWith("v", main.Version.Text);
            main.ShowClock(new DateTime(2026, 12, 30, 14, 5, 0));
            Assert.Equal("Wed 30 Dec 2026  14:05", main.Clock.Text);
            Shot(main, "shell-status-no-shift");

            await OpenShift(api);                              // the bar follows without any polling
            await Until(() => main.ShiftState.Text.StartsWith("Shift open since "));
            Assert.EndsWith("- 0 orders", main.ShiftState.Text);
            Application.DoEvents();
            var strip = (StatusStrip)main.Who.Owner;
            foreach (var item in new[] { main.ShopName, main.Who, main.ShiftState, main.Online, main.Clock, main.Version })
                Assert.True(item.Visible && item.Bounds.Right <= strip.Width, item.Text + " is off the bar");
            Shot(main, "shell-status-shift");

            main.ShowConnection(false);
            Assert.Equal("Reconnecting...", main.Online.Text);
            Shot(main, "shell-status-reconnecting");
            main.Close();
            Assert.Empty(_errors);
        });

        [Fact]
        public void Status_message_goes_when_the_page_changes() => Sta(async () =>
        {
            var main = new MainForm(await SignIn("owner", "O1")) { StartPosition = FormStartPosition.Manual, Location = new Point(-4000, -4000), ShowInTaskbar = false };
            main.Show();
            await Until(() => main.ShopName.Text == "Madara Pharmacy");
            main.ShowStatus("Slip SL000841 loaded.");
            Buttons(main).Single(b => b.Text == "Products").PerformClick();
            Assert.Equal("Ready", main.StatusText);
            main.ShowStatus("Saved.");
            await Task.Delay((MainForm.MessageSeconds + 2) * 1000);      // the window's own one-second timer
            Assert.Equal("Ready", main.StatusText);
            main.Close();
            Assert.Empty(_errors);
        });

        /// <summary>
        /// 125% scaling (120 DPI): the program is DPI aware and its fonts are sized in pixels, so nothing grows inside the
        /// pixel layout. The test machine's DPI cannot be changed, so this checks what makes the layout independent of it.
        /// </summary>
        [Fact]
        public void No_screen_font_grows_with_the_Windows_scale_and_small_windows_scroll() => Sta(async () =>
        {
            var api = await SignIn("owner", "O1");
            void Fixed(Control root)
            {
                foreach (Control c in root.Controls)
                {
                    Assert.True(c.Font.Unit == GraphicsUnit.Pixel, $"{c.GetType().Name} '{c.Text}' has a font in {c.Font.Unit}");
                    if (!(c is NumericUpDown)) Fixed(c);
                }
            }
            using (var login = new LoginForm(new ClientConfig()) { StartPosition = FormStartPosition.Manual, Location = new Point(-4000, -4000), ShowInTaskbar = false })
            {
                login.Show();
                Fixed(login);
                Assert.True(login.Height <= 582, "login window is " + login.Height + " high");
                foreach (Control c in Buttons(login))
                    Assert.True(login.RectangleToScreen(login.ClientRectangle).Contains(c.RectangleToScreen(c.ClientRectangle)), c.Text + " is off the login window");
                Shot(login, "shell-125-login");
            }
            var main = new MainForm(api) { StartPosition = FormStartPosition.Manual, Location = new Point(-4000, -4000), ShowInTaskbar = false };
            main.Size = main.MinimumSize;
            main.Show();
            await Until(() => main.ShopName.Text == "Madara Pharmacy");
            foreach (var view in MainForm.ViewsFor(api))
            {
                var entry = Buttons(main).Single(b => b.Kind == ButtonKind.Navigation && b.Text == view.MenuText);
                entry.PerformClick();
                var shown = Find<View>(main).Single(v => v.Visible);
                await Until(() => shown.Pending.IsCompleted);
                Fixed(main);
                Assert.True(shown.Height >= 480, view.Title + " is squeezed to " + shown.Height);
                // the chosen entry is scrolled into the menu, clear of its sides
                var menu = (ScrollableControl)entry.Parent;
                Assert.True(menu.ClientRectangle.Contains(entry.Bounds), view.Title + " is not visible in the menu");
                Assert.False(menu.HorizontalScroll.Visible, "the menu scrolls sideways");
            }
            Shot(main, "shell-125-min");
            main.ScrollMenu(100 * 120);
            var first = Buttons(main).First(b => b.Kind == ButtonKind.Navigation);
            Assert.True(first.Top >= 0, "the wheel does not reach the top of the menu");
            main.Close();
            Assert.Empty(_errors);
        });

        [Fact]
        public void A_badged_F_key_presses_its_button() => Sta(async () =>
        {
            var main = new MainForm(await SignIn("owner", "O1")) { StartPosition = FormStartPosition.Manual, Location = new Point(-4000, -4000), ShowInTaskbar = false };
            main.Show();
            await Until(() => main.ShopName.Text == "Madara Pharmacy");
            Buttons(main).Single(b => b.Kind == ButtonKind.Navigation && b.Text.StartsWith("Targets")).PerformClick();
            var view = Find<View>(main).Single(v => v.Visible);
            await Until(() => view.Pending.IsCompleted);
            string asked = null;
            Ui.Ask = (title, fields) => { asked = title; return null; };
            var message = new Message();
            var press = typeof(MainForm).GetMethod("ProcessCmdKey", BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.True((bool)press.Invoke(main, new object[] { message, Keys.F2 }));
            await view.Pending;
            Assert.NotNull(asked);
            main.Close();
            Assert.Empty(_errors);
        });

        [Fact]
        public void Settings_take_a_percentage_rupees_and_ticks() => Sta(async () =>
        {
            _t.Sql("UPDATE settings SET value='550' WHERE key='max_discount_pct_bps'");
            var settings = new SettingsView(await SignIn("owner", "O1"));
            var form = Host(settings);
            await settings.LoadData();
            var discount = settings.Inputs["max_discount_pct_bps"];
            Assert.Equal("5.5", discount.Text);
            Shot(form, "shell-settings-sales");
            var tick = Find<CheckBox>(settings).First();
            tick.Checked = true;

            foreach (var bad in new[] { "101", "5.125", "-1", "five", "" })
            {
                discount.Text = bad;
                await settings.Save();
                Assert.Contains("percentage", _errors.Last());
            }
            Assert.Equal(1, _t.Count("SELECT COUNT(*) FROM settings WHERE key='max_discount_pct_bps' AND value='550'"));
            Assert.Equal(0, _t.Count("SELECT COUNT(*) FROM settings WHERE key='assistant_can_create_credit_notes' AND value='1'"));
            _errors.Clear();

            discount.Text = "7.25";
            settings.Inputs["loyalty_cents_per_point"].Text = "100";
            settings.Inputs["loyalty_point_value_cents"].Text = "1.5";
            await settings.Save();
            foreach (var (key, value) in new[] { ("max_discount_pct_bps", "725"), ("loyalty_cents_per_point", "10000"),
                                                 ("loyalty_point_value_cents", "150"), ("assistant_can_create_credit_notes", "1") })
                Assert.Equal(1, _t.Count($"SELECT COUNT(*) FROM settings WHERE key='{key}' AND value='{value}'"));
            Assert.Equal("1.50", settings.Inputs["loyalty_point_value_cents"].Text);
            Assert.Equal("100", settings.Inputs["loyalty_cents_per_point"].Text);
            settings.Sections.Single(b => b.Text == "Customers").PerformClick();
            foreach (var key in new[] { "loyalty_cents_per_point", "loyalty_point_value_cents", "receipt_show_customer" })
                Assert.Same(form, settings.Inputs[key].FindForm());     // the form survived the reload, tick box and all
            Shot(form, "shell-settings-customers");
            Assert.Empty(_errors);
        });

        [Fact]
        public void Every_side_menu_entry_has_its_own_icon() => Sta(async () =>
        {
            var pages = MainForm.ViewsFor(await SignIn("owner", "O1")).Select(v => (v.Title, MainForm.Place(v).Icon)).ToList();
            Assert.Equal(28, pages.Count);
            using (var sheet = new Bitmap(260, pages.Count * 24))
            using (var all = Graphics.FromImage(sheet))
            {
                all.Clear(Color.White);
                var seen = new Dictionary<string, string>();
                for (int i = 0; i < pages.Count; i++)
                {
                    using (var icon = new Bitmap(16, 16))
                    {
                        using (var g = Graphics.FromImage(icon)) { g.Clear(Color.White); NavIcons.Draw(g, pages[i].Icon, 0, 0, Color.Black); }
                        string pixels = string.Join("", Enumerable.Range(0, 256).Select(p => icon.GetPixel(p % 16, p / 16).R.ToString("x2")));
                        Assert.Contains(Enumerable.Range(0, 256), p => icon.GetPixel(p % 16, p / 16).R < 128);    // something is drawn
                        Assert.False(seen.TryGetValue(pixels, out var other), pages[i].Title + " has the same icon as " + other);
                        seen[pixels] = pages[i].Title;
                        NavIcons.Draw(all, pages[i].Icon, 8, i * 24 + 4, Theme.SideText);
                        TextRenderer.DrawText(all, pages[i].Title, Theme.Body, new Point(34, i * 24 + 3), Theme.SideText, Color.White);
                    }
                }
                if (!string.IsNullOrEmpty(Shots)) sheet.Save(Path.Combine(Shots, "shell-nav-icons.png"), ImageFormat.Png);
            }
        });

        [Fact]
        public void The_expiry_bar_is_coloured_by_the_shop_band() => Sta(async () =>
        {
            var soon = _t.Stock(qty: 5, expiryDays: 5, barcode: "4790001");
            _t.Stock(qty: 5, expiryDays: 45, barcode: "4790002");
            _t.Stock(qty: 5, expiryDays: 220, barcode: "4790003");
            _t.Sql($@"INSERT INTO batches(item_id,batch_no,expiry_date,received_qty,remaining_qty,cost_cents)
                      VALUES({soon.Item},'GONE','{TestService.Date(-1)}',5,5,100)");
            var sale = new SlipView(await SignIn("assistant", "S1"));
            var f = Host(sale);
            async Task Scan(string code, int days, Color tint, string ending, string shot)
            {
                sale.Search.Text = code;
                await sale.ScanOrPick();
                Assert.Contains($"Expires {TestService.Date(days)} \u2014 {ending}", sale.ExpiryBar.Text);
                Assert.Equal(tint.ToArgb(), sale.ExpiryBar.BackColor.ToArgb());
                Shot(f, shot);
            }
            await Scan("4790001", 5, Theme.TintRed, "5 days", "shell-expiry-red");
            await Scan("4790002", 45, Theme.TintYellow, "1 month", "shell-expiry-60");
            await Scan("4790003", 220, Theme.TintGrey, "7 months", "shell-expiry-365");
            Assert.DoesNotContain(sale.Lines, l => l.BatchNo == "GONE");
            sale.HandleKey(Keys.Escape);
            Assert.Equal("", sale.ExpiryBar.Text);
            Assert.Empty(_errors);
        });

        [Fact]
        public void Sale_search_shows_the_name_first_with_the_pack_size() => Sta(async () =>
        {
            var x = _t.Stock(qty: 5);
            _t.Sql($"UPDATE items SET pack_size=10, unit_name='tablet' WHERE id={x.Item}");
            var sale = new SlipView(await SignIn("assistant", "S1"));
            var f = Host(sale);
            await sale.DoSearch("Medicine");
            Assert.Equal(new[] { "Name", "Pack", "Code" }, sale.Items.Columns.Cast<ColumnHeader>().Take(3).Select(c => c.Text));
            var row = sale.Items.Items[0];
            Assert.Equal("Medicine 1", row.Text);
            Assert.Equal("10 tablet", row.SubItems[1].Text);
            Shot(f, "shell-search-results");
            Assert.Empty(_errors);
        });
    }
}
