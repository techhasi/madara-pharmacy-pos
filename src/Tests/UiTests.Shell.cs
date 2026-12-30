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
using Xunit;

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
        public void Every_side_menu_entry_has_its_own_icon() => Sta(async () =>
        {
            var pages = MainForm.ViewsFor(await SignIn("owner", "O1")).Select(v => (v.Title, MainForm.Place(v).Icon)).ToList();
            Assert.Equal(17, pages.Count);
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
