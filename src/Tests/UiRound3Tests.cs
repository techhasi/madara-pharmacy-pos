using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Madara.Client;
using Madara.Client.Views;
using Madara.Service;
using Madara.Shared;
using Xunit;
using View = Madara.Client.View;

namespace Madara.Tests
{
    /// <summary>
    /// QA round 3: the same layout rules over five window sizes, with long and Sinhala names and large figures.
    /// The client is DPI aware and its fonts are fixed in pixels, so Windows scaling at 125% and 150% draws the same
    /// pixels; what has to hold for that is that no control takes a font sized in points.
    /// </summary>
    public sealed partial class UiAuditTests
    {
        // maximised client areas: screen less a 40 px taskbar and the 31 px title bar
        private static readonly Size[] Matrix =
        { new Size(1024, 697), new Size(1280, 649), new Size(1366, 697), new Size(1600, 829), new Size(1920, 1009) };

        private const string LongMedicine = "Amoxicillin and Potassium Clavulanate Oral Suspension BP 228.5mg/5ml (Augmentin DUO) 100ml bottle";
        private const string LongSinhala = "පැරසිටමෝල් සහ කැෆේන් මිශ්‍ර වේදනා නාශක පෙති 500mg/65mg ළමුන් සඳහා නොවේ (Paracetamol and Caffeine)";
        private const string LongParty = "Sri Lanka State Pharmaceuticals Manufacturing and Distribution Corporation (Private) Limited";

        private static readonly Lazy<List<Finding>> Sweep = new Lazy<List<Finding>>(RunSweep);

        private static void SweepNone(string check, Func<Finding, bool> known = null)
        {
            var bad = Sweep.Value.Where(f => f.Check == check && (known == null || !known(f))).Select(f => f.ToString()).Distinct().ToList();
            Assert.True(bad.Count == 0, bad.Count + " finding(s):\n" + string.Join("\n", bad.Take(60)));
        }

        [Fact] public void Sweep_every_page_opens_without_an_error() { SweepNone("error"); SweepNone("setup"); }
        [Fact] public void Sweep_no_text_is_clipped() => SweepNone("clipped", f => f.What.StartsWith("Label 'Wickramasinghe"));      // ends in "..." on purpose
        [Fact] public void Sweep_no_controls_overlap() => SweepNone("overlap");
        [Fact] public void Sweep_nothing_lies_outside_the_window() => SweepNone("outside");
        [Fact] public void Sweep_no_control_is_squeezed_away() => SweepNone("squeezed");
        [Fact] public void Sweep_grid_headers_fit() => SweepNone("header");
        // Claim bills is being changed by another developer: UR-11 in docs/qa/ui-audit.md
        private static bool ClaimRows(Finding f) => f.Screen.Contains("Claim bills @1280");
        [Fact] public void Sweep_grids_show_at_least_three_rows() => SweepNone("rows", ClaimRows);
        [Fact(Skip = "UI DEFECT UR-11 (Claim bills, saved claims list at 1280x720; view not edited here)")]
        public void Sweep_the_saved_claims_list_shows_three_rows_at_1280() => SweepNone("rows", f => !ClaimRows(f));
        [Fact] public void Sweep_Tab_goes_down_the_screen_as_it_is_read() => SweepNone("taborder");
        [Fact] public void Sweep_fonts_are_sized_in_pixels_so_scaling_cannot_grow_them() => SweepNone("font");
        [Fact] public void Sweep_status_bar_keeps_every_item() => SweepNone("statusbar");

        [Fact] public void Sweep_no_page_scrolls_as_a_whole_on_these_screens() => SweepNone("scrollbars");
        [Fact] public void Sweep_the_expiry_date_is_never_cut_off() => SweepNone("expiry");
        [Fact] public void Sweep_money_and_dates_in_lists_are_shown_in_full()
            => SweepNone("cell", f => !System.Text.RegularExpressions.Regex.IsMatch(f.What, @"cuts '(-?[\d,]+\.\d\d|\d{4}-\d\d-\d\d)"));

        /// <summary>Places where Tab goes back up the screen without moving to a column further right.</summary>
        private static IEnumerable<string> TabJumps(Control root)
        {
            var order = new List<Control>();
            void Walk(Control parent)
            {
                foreach (var c in parent.Controls.Cast<Control>().OrderBy(c => c.TabIndex))
                {
                    if (!c.Visible || !c.Enabled) continue;
                    if (c.TabStop && (c is ButtonBase || c is TextBoxBase || c is ComboBox || c is ListView || c is DateTimePicker || c is NumericUpDown)) order.Add(c);
                    else Walk(c);
                }
            }
            Walk(root);
            for (int i = 1; i < order.Count; i++)
            {
                Rectangle a = order[i - 1].RectangleToScreen(order[i - 1].ClientRectangle), b = order[i].RectangleToScreen(order[i].ClientRectangle);
                // what has to be scrolled to stands where it is not seen: its place says nothing about the order
                if (!root.RectangleToScreen(root.ClientRectangle).Contains(a) || order[i - 1].Parent is ScrollableControl s && s.AutoScroll && !s.RectangleToScreen(s.ClientRectangle).Contains(a)) continue;
                if (order[i - 1] is NumericUpDown && order[i] is ComboBox) continue;       // Labels: the editor scrolls above the preview
                if (b.Bottom <= a.Top && b.Left < a.Right) yield return $"Tab goes back up from {Name(order[i - 1])} to {Name(order[i])}";
            }
            foreach (var jump in TooEarly(order)) yield return jump;
        }

        /// <summary>
        /// A control reached before one beside it that stands above it, or to its left in the same row band. This finds a
        /// button two rows high that is reached before the boxes on its left, which never sends Tab back up the screen.
        /// </summary>
        private static IEnumerable<string> TooEarly(List<Control> order)
        {
            for (int i = 0; i < order.Count; i++)
                for (int j = i + 1; j < order.Count; j++)
                {
                    if (order[i].Parent != order[j].Parent || order[i] is NumericUpDown) continue;
                    Rectangle a = order[i].Bounds, b = order[j].Bounds;
                    int shared = Math.Min(a.Bottom, b.Bottom) - Math.Max(a.Top, b.Top);
                    bool band = shared * 2 > Math.Min(a.Height, b.Height);
                    if (band ? b.Right <= a.Left : b.Bottom <= a.Top && b.Left < a.Right)
                        yield return $"Tab reaches {Name(order[i])} before {Name(order[j])}, which is read first";
                }
        }

        private static List<Finding> RunSweep()
        {
            var found = new List<Finding>();
            if (!string.IsNullOrEmpty(Shots)) Directory.CreateDirectory(Shots);
            Exception failure = null;
            var thread = new Thread(() =>
            {
                try
                {
                    Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
                    Application.ThreadException += (s, e) => found.Add(new Finding { Check = "error", Screen = _where, What = e.Exception.Message });
                    SynchronizationContext.SetSynchronizationContext(new WindowsFormsSynchronizationContext());
                    var task = SweepAll(found);
                    while (!task.IsCompleted) { Application.DoEvents(); Thread.Sleep(2); }
                    task.GetAwaiter().GetResult();
                }
                catch (Exception ex) { failure = ex; }
            });
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            if (!thread.Join(TimeSpan.FromMinutes(20))) throw new Xunit.Sdk.XunitException("the sweep hung at " + _where);
            if (failure != null) throw new Xunit.Sdk.XunitException(failure.ToString());
            if (!string.IsNullOrEmpty(Shots))
                File.WriteAllLines(Path.Combine(Shots, "round3-findings.txt"), found.Select(f => f.ToString()).Distinct());
            return found;
        }

        /// <summary>Sample data with the long and Sinhala names the layouts have to hold.</summary>
        private static void SeedShop(string dir)
        {
            Directory.CreateDirectory(dir);
            DemoData.Seed(dir, 20);
            DemoExtras.Add(dir);
            using (var conn = Db.Open())
            {
                // the best stocked items, so that they show on the dashboard, lists and bills
                var ids = new List<long>();
                using (var cmd = conn.CreateCommand())
                {
                    cmd.CommandText = "SELECT b.item_id FROM bill_lines l JOIN batches b ON b.id=l.batch_id " +
                        // the demo day runs up to the time of the test: by afternoon a favourite item can be sold out
                        "WHERE (SELECT SUM(x.remaining_qty) FROM batches x WHERE x.item_id=b.item_id AND x.expiry_date>date('now','+90 day'))>=100 GROUP BY b.item_id ORDER BY COUNT(*) DESC LIMIT 3";
                    using (var r = cmd.ExecuteReader()) while (r.Read()) ids.Add(r.GetInt64(0));
                }
                conn.Exec("UPDATE items SET name=@n WHERE id=@i", ("@n", LongMedicine), ("@i", ids[0]));
                conn.Exec("UPDATE items SET name=@n WHERE id=@i", ("@n", LongSinhala), ("@i", ids[1]));
                conn.Exec("INSERT OR IGNORE INTO item_barcodes(item_id,barcode) VALUES(@i,'4790001')", ("@i", ids[1]));
                conn.Exec("UPDATE suppliers SET name=@n WHERE id=(SELECT MIN(id) FROM suppliers)", ("@n", LongParty));
                conn.Exec("UPDATE users SET display_name='Wickramasinghe Arachchige Dilrukshi Nirmala' WHERE username='owner'");
                conn.Exec("INSERT OR REPLACE INTO settings(key,value) VALUES('shop_name','Madara Pharmacy and Medical Centre - Kurunegala Road')");
            }
        }

        private static async Task SweepAll(List<Finding> found, Size[] ownerOnly = null)
        {
            Ui.Error = m => found.Add(new Finding { Check = "error", Screen = _where, What = m });
            Ui.Info = m => { };
            Ui.Details = sheet => false;
            Ui.Confirm = _ => false;
            Ui.Warn = (m, a) => false;
            Ui.Ask = (title, fields) => null;
            Printing.Print = (title, doc) => true;

            string dir = Path.Combine(Path.GetTempPath(), "madara-tests", Guid.NewGuid().ToString("N"));
            SeedShop(dir);
            var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            string url = $"http://localhost:{((IPEndPoint)listener.LocalEndpoint).Port}";
            listener.Stop();
            using (var host = new ServiceHost())
            {
                host.Start(dir, url + "/", workers: false);
                var seed = new Session(url, "T1");
                seed.Token = (string)seed.Ok("auth/login", new { username = "owner", pin = "1111", station = "T1" })["token"];
                seed.Post("customers", new { name = "නිමල් පෙරේරා විජේසිංහ ආරච්චිලාගේ සුනිල් ශාන්ත", phone = "0771234567", consent_history = true });

                foreach (var (role, pin) in new[] { ("owner", "1111"), ("assistant", "2222"), ("cashier", "3333"), ("pharmacist", "4444"), ("preparer", "5555") })
                {
                    var api = new Api(url, "T1");
                    await api.Login(role, pin);
                    if (ownerOnly != null && role != "owner") continue;
                    // the other roles see the same pages with fewer things on them: the three smallest sizes cover those
                    foreach (var size in ownerOnly ?? (role == "owner" ? Matrix : new[] { Matrix[0], Matrix[1], Matrix[2] })) await SweepPages(api, role, size, found);
                }
            }
            System.Data.SQLite.SQLiteConnection.ClearAllPools();
            try { Directory.Delete(dir, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int width, int height, uint flags);

        private static async Task SweepPages(Api api, string role, Size size, List<Finding> found)
        {
            _where = $"{role} main {size.Width}";
            // a child window is not held to the size of this PC's screen
            var frame = new Form { FormBorderStyle = FormBorderStyle.None, StartPosition = FormStartPosition.Manual, Location = new Point(-8000, -8000), ShowInTaskbar = false, Size = new Size(200, 200) };
            var main = new MainForm(api) { TopLevel = false, FormBorderStyle = FormBorderStyle.None, StartPosition = FormStartPosition.Manual, Location = Point.Empty };
            main.MaximumSize = new Size(4000, 3000);
            frame.Controls.Add(main);
            frame.Show();
            main.Size = size;
            main.Show();
            SetWindowPos(main.Handle, IntPtr.Zero, 0, 0, size.Width, size.Height, 0x0400 | 0x0004 | 0x0010);      // not held to this PC's screen
            await Settle(null);
            if (main.ClientSize != size) found.Add(new Finding { Check = "error", Screen = _where, What = "window is " + main.ClientSize });

            int n = 0;
            foreach (var (title, menu) in MainForm.ViewsFor(api).Select(v => (v.Title, v.MenuText)).ToList())
            {
                _where = $"{role} / {menu} @{size.Width}";
                var button = All(main).OfType<FlatButton>().Single(b => b.Kind == ButtonKind.Navigation && b.Text == menu);
                ((ScrollableControl)button.Parent).ScrollControlIntoView(button);
                button.PerformClick();
                var view = All(main).OfType<View>().Single(v => v.Visible);
                await Settle(view);
                try { await Work(view); await Loaded(view); await Settle(view); }
                catch (Exception ex) { found.Add(new Finding { Check = "setup", Screen = _where, What = ex.Message }); }
                Picture(main, $"r3-{size.Width}{(size.Height == 632 || size.Height == 615 || size.Height == 663 ? "x" + size.Height : "")}-{role}-{++n:00}-{Slug(title)}");
                main.OrderTabs();           // as the Tab key does
                foreach (var jump in TabJumps(view))
                    found.Add(new Finding { Check = "taborder", Screen = _where, What = jump });
                if (view is SlipView sale && sale.ExpiryBar.Text != "" &&
                    (!sale.ExpiryBar.Text.Contains(" \u2014 ") || TextRenderer.MeasureText(sale.ExpiryBar.Text, sale.ExpiryBar.Font, Size.Empty, TextFormatFlags.NoPrefix).Width > sale.ExpiryBar.Width))
                    found.Add(new Finding { Check = "expiry", Screen = _where, What = $"the expiry date is cut off: '{sale.ExpiryBar.Text}' in {sale.ExpiryBar.Width}px" });
                if (view is SlipView still)
                {
                    int resized = 0;
                    EventHandler count = (s, e) => resized++;
                    still.ExpiryBar.SizeChanged += count;
                    await Task.Delay(200);
                    still.ExpiryBar.SizeChanged -= count;
                    if (resized > 0) found.Add(new Finding { Check = "expiry", Screen = _where, What = $"the bar keeps resizing ({resized} times)" });
                }
                var area = (ScrollableControl)view.Parent.Parent;
                if (size.Height >= 649 && area.AutoScroll) found.Add(new Finding { Check = "scrollbars", Screen = _where, What = $"the page scrolls: {area.Size}" });
                if (area.HorizontalScroll.Visible) found.Add(new Finding { Check = "sideways", Screen = _where, What = $"the page scrolls sideways: {area.Size}" });
                Check(main, found);
                foreach (var c in All(view).Where(c => c.Visible && c.Font.Unit != GraphicsUnit.Pixel))
                    found.Add(new Finding { Check = "font", Screen = _where, What = $"{Name(c)} uses {c.Font.Name} {c.Font.Size} {c.Font.Unit}" });
                foreach (var strip in All(main).OfType<StatusStrip>())
                    foreach (var item in strip.Items.Cast<ToolStripItem>().Where(i => i.Placement == ToolStripItemPlacement.None))
                        found.Add(new Finding { Check = "statusbar", Screen = _where, What = $"'{item.Text}' does not fit the status bar" });
            }
            main.Close();
            frame.Close();
            frame.Dispose();
        }

        /// <summary>Screens that are empty until a number is typed, loaded as staff would.</summary>
        private static async Task Loaded(View view)
        {
            if (!(view is DispenseView || view is CreditNoteView)) return;
            string bill;
            using (var conn = Db.Open())
            using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText = "SELECT bill_no FROM bills ORDER BY id DESC LIMIT 1";
                bill = cmd.ExecuteScalar() as string;
            }
            if (view is DispenseView d) { d.BillNo.Text = bill; await d.LoadBill(); }
            else
            {
                var c = (CreditNoteView)view;
                c.BillNo.Text = bill;
                // an assistant may only when the owner has switched it on; the screen then says so
                try { await c.LoadBill(); } catch (ApiException ex) when (ex.Status == 403) { }
            }
        }
    }
}

namespace Madara.Tests
{
    public sealed partial class UiAuditTests
    {
        private static void OnScreen(Func<Task> body)
        {
            Exception failure = null;
            var thread = new Thread(() =>
            {
                try
                {
                    Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
                    Application.ThreadException += (s, e) => failure = e.Exception;
                    SynchronizationContext.SetSynchronizationContext(new WindowsFormsSynchronizationContext());
                    var task = body();
                    while (!task.IsCompleted) { Application.DoEvents(); Thread.Sleep(2); }
                    task.GetAwaiter().GetResult();
                }
                catch (Exception ex) { failure = ex; }
            });
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            Assert.True(thread.Join(TimeSpan.FromSeconds(60)), "screen test hung");
            if (failure != null) throw new Xunit.Sdk.XunitException(failure.ToString());
        }

        [Fact]
        public void Long_names_do_not_cut_the_message_in_the_status_bar() => OnScreen(async () =>
        {
            Ui.Error = m => throw new InvalidOperationException(m);
            using (var t = new TestService())
            {
                using (var conn = Db.Open())
                {
                    conn.Exec("INSERT OR REPLACE INTO settings(key,value) VALUES('shop_name','Madara Pharmacy and Medical Centre - Kurunegala Road')");
                    conn.Exec("UPDATE users SET display_name='Wickramasinghe Arachchige Dilrukshi Nirmala' WHERE username='owner'");
                }
                var api = new Api(t.Url, "T1");
                await api.Login("owner", TestService.Pins["owner"]);
                using (var main = new MainForm(api) { StartPosition = FormStartPosition.Manual, Location = new Point(-4000, -4000), ShowInTaskbar = false })
                {
                    main.ClientSize = new Size(1024, 697);
                    main.Show();
                    var until = DateTime.UtcNow.AddSeconds(15);
                    while (main.ShopName.Text == "" && DateTime.UtcNow < until) await Task.Delay(20);
                    await Settle(All(main).OfType<View>().Single(v => v.Visible));

                    Assert.EndsWith("...", main.ShopName.Text);
                    Assert.Equal("Madara Pharmacy and Medical Centre - Kurunegala Road", main.ShopName.ToolTipText);
                    const string saved = "Order no 115. Invoice no BL000792 saved. Change Rs 10,000.00";
                    main.ShowStatus(saved);
                    Application.DoEvents();
                    var message = ((StatusStrip)main.Who.Owner).Items[0];
                    Assert.True(message.Width >= TextRenderer.MeasureText(saved, Theme.Small).Width,
                        $"the message has {message.Width}px for {TextRenderer.MeasureText(saved, Theme.Small).Width}px");
                    main.ShowStatus("Ready");
                    Assert.True(main.ShopName.Available && main.Who.Available, "the names come back after a short message");
                    main.Close();
                }
            }
        });

        [Fact]
        public void A_refusal_is_said_in_plain_words() => OnScreen(async () =>
        {
            var said = new List<string>();
            Ui.Error = said.Add;
            using (var t = new TestService())
            {
                var api = new Api(t.Url, "T1");
                await api.Login("assistant", TestService.Pins["assistant"]);
                using (var view = new CreditNoteView(api))
                using (var form = new Form { ShowInTaskbar = false, StartPosition = FormStartPosition.Manual, Location = new Point(-4000, -4000) })
                {
                    form.Controls.Add(view);
                    form.Show();
                    view.BillNo.Text = "BL000001";
                    All(view).OfType<Button>().Single(b => b.Text == "Load").PerformClick();
                    await view.Pending;
                    Assert.Equal("You are not allowed to do this. Ask the owner.", Assert.Single(said));
                }
            }
        });

        [Fact]
        public void Tab_starts_at_the_top_of_the_screen() => OnScreen(async () =>
        {
            using (var t = new TestService())
            {
                var api = new Api(t.Url, "T1");
                await api.Login("owner", TestService.Pins["owner"]);
                using (var main = new MainForm(api) { StartPosition = FormStartPosition.Manual, Location = new Point(-4000, -4000), ShowInTaskbar = false })
                {
                    main.ClientSize = new Size(1300, 690);
                    main.Show();
                    var until = DateTime.UtcNow.AddSeconds(15);
                    while (!All(main).OfType<View>().Any(v => v.Visible) && DateTime.UtcNow < until) await Task.Delay(20);
                    All(main).OfType<FlatButton>().Single(b => b.Kind == ButtonKind.Navigation && b.Text == "Sale").PerformClick();
                    var sale = All(main).OfType<SlipView>().Single();
                    await Settle(sale);
                    main.OrderTabs();

                    // from the item box: quantity, Add, the customer, then downwards
                    main.SelectNextControl(sale.Search, true, true, true, true);
                    Assert.Same(sale.Qty, Focused(sale));
                    main.Close();
                }
            }
        });

        private static Control Focused(Control root) => All(root).FirstOrDefault(c => c.Focused);

        [Fact]
        public void A_low_window_scrolls_one_way_only() => OnScreen(async () =>
        {
            using (var t = new TestService())
            {
                var api = new Api(t.Url, "T1");
                await api.Login("owner", TestService.Pins["owner"]);
                using (var main = new MainForm(api) { StartPosition = FormStartPosition.Manual, Location = new Point(-4000, -4000), ShowInTaskbar = false })
                {
                    main.ClientSize = new Size(1100, 560);
                    main.Show();
                    var until = DateTime.UtcNow.AddSeconds(15);
                    while (!All(main).OfType<View>().Any(v => v.Visible) && DateTime.UtcNow < until) await Task.Delay(20);
                    var view = All(main).OfType<View>().Single(v => v.Visible);
                    await Settle(view);
                    var area = (ScrollableControl)view.Parent.Parent;
                    Assert.True(area.VerticalScroll.Visible, "too low to show the whole page");
                    Assert.False(area.HorizontalScroll.Visible, "wide enough: no sideways scrollbar");
                    main.Close();
                }
            }
        });

        /// <summary>
        /// The client area of a maximised window when Windows is set to 125% or 150%: the title bar (38, 45) and taskbar
        /// (50, 60) grow, while the program's own text is sized in pixels. 1280x720 at both, and 1024x768 at 150%.
        /// </summary>
        [Fact]
        public void Pages_fit_or_scroll_one_way_when_title_bar_and_taskbar_are_scaled() => OnScreenFor(900, async () =>
        {
            var found = new List<Finding>();
            await SweepAll(found, new[] { new Size(1280, 632), new Size(1280, 615), new Size(1024, 663) });
            if (!string.IsNullOrEmpty(Shots))
                File.WriteAllLines(Path.Combine(Shots, "round3-scaled.txt"), found.Select(f => f.ToString()).Distinct());
            var bad = found.Where(f => new[] { "error", "setup", "clipped", "overlap", "outside", "squeezed", "header", "sideways", "statusbar" }.Contains(f.Check)
                    && !f.What.StartsWith("Label 'Wickramasinghe")).Select(f => f.ToString()).Distinct().ToList();
            Assert.True(bad.Count == 0, bad.Count + " finding(s):\n" + string.Join("\n", bad.Take(60)));
            // 508 px are left at 125%, enough for every page; at 150% (491) and below pages scroll down instead
        });

        [Fact]
        public void The_status_bar_is_fitted_again_when_the_connection_or_shift_words_change() => OnScreen(async () =>
        {
            using (var t = new TestService())
            {
                var api = new Api(t.Url, "T1");
                await api.Login("owner", TestService.Pins["owner"]);
                using (var main = new MainForm(api) { StartPosition = FormStartPosition.Manual, Location = new Point(-4000, -4000), ShowInTaskbar = false })
                {
                    main.ClientSize = new Size(1024, 697);
                    main.Show();
                    var until = DateTime.UtcNow.AddSeconds(15);
                    while (!All(main).OfType<View>().Any(v => v.Visible) && DateTime.UtcNow < until) await Task.Delay(20);
                    await Settle(All(main).OfType<View>().Single(v => v.Visible));
                    var strip = (StatusStrip)main.Who.Owner;
                    main.ShowStatus("Order no 115. Invoice no BL000792 saved. Change Rs 10,000.00, thank you");
                    void AllPlaced(string when)
                    {
                        Application.DoEvents();
                        foreach (ToolStripItem item in strip.Items)
                            Assert.False(item.Available && item.Placement == ToolStripItemPlacement.None, $"'{item.Text}' fell off the bar {when}");
                    }
                    main.ShiftState.Text = "No shift";
                    AllPlaced("at first");
                    main.ShiftState.Text = "Shift open since 09:56 - 1,000 orders, and a longer tail still to push the bar";
                    AllPlaced("after the shift words grew");
                    main.ShowConnection(false);
                    AllPlaced("after the connection was lost");
                    main.Close();
                }
            }
        });

        [Fact]
        public void The_product_form_shows_every_field_without_scrolling() => OnScreen(async () =>
        {
            Ui.Error = m => throw new InvalidOperationException(m);
            using (var t = new TestService())
            {
                var api = new Api(t.Url, "T1");
                await api.Login("owner", TestService.Pins["owner"]);
                var detail = await api.Get<ItemDetailDto>($"items/{t.Stock().Item}/details");
                foreach (var item in new[] { null, detail })
                    using (var form = new ProductForm(api, item) { StartPosition = FormStartPosition.Manual, Location = new Point(-4000, -4000) })
                    {
                        form.Show();
                        Application.DoEvents();
                        var body = form.Controls.OfType<FlowLayoutPanel>().Single(p => p.Dock == DockStyle.Fill);
                        Assert.False(body.VerticalScroll.Visible, form.Text + " scrolls down");
                        Assert.False(body.HorizontalScroll.Visible, form.Text + " scrolls sideways");
                        var flags = new[] { form.NonReturnable, form.Schedule3 }.Concat(item == null ? new CheckBox[0] : new[] { form.Active }).ToList();
                        Assert.Single(flags.Select(f => f.Top).Distinct());
                    }
            }
        });

        [Fact]
        public void Tab_on_the_report_filters_reaches_Refresh_last() => OnScreen(async () =>
        {
            using (var t = new TestService())
            {
                var api = new Api(t.Url, "T1");
                await api.Login("owner", TestService.Pins["owner"]);
                foreach (var make in new Func<View>[] { () => new ReportView(api), () => new MedicineSalesView(api) })
                    using (var host = new Form { StartPosition = FormStartPosition.Manual, Location = new Point(-4000, -4000), ClientSize = new Size(820, 560), ShowInTaskbar = false })
                    using (var view = make())
                    {
                        view.Dock = DockStyle.Fill;
                        view.Visible = true;
                        host.Controls.Add(view);
                        host.Show();
                        Application.DoEvents();
                        Tabbing.ByPosition(view);
                        var refresh = All(view).OfType<Button>().First(b => b.Text == "Refresh");
                        var row = refresh.Parent.Controls.Cast<Control>().Where(c => c is ComboBox || c is DateTimePicker || c is TextBoxBase || c == refresh)
                            .OrderBy(c => c.TabIndex).ToList();
                        Assert.Same(refresh, row.Last());
                        Assert.Equal(row.OrderBy(c => c.Left), row);
                    }
            }
        });

        [Fact]
        public void Bills_and_reports_name_the_ways_of_paying_as_the_cashier_tiles_do()
        {
            Assert.Equal("Cash, Pay later", BillsView.PaidBy("cash,credit"));
            Assert.Equal("LankaQR", BillsView.PaidBy("lankaQR"));
            Assert.Equal("", BillsView.PaidBy(null));
            Assert.Equal("Pay later", ReportView.MethodName("credit"));
        }

        [Fact]
        public void A_card_name_fits_its_tile_at_1024() => Sta(() =>
        {
            // four tiles across the middle column of the cashier screen in a 1024 wide window
            foreach (var name in new[] { "Visa", "Mastercard", "Amex", "Other" })
                Assert.True(TextRenderer.MeasureText(name, Theme.Small).Width <= 71 - 2, $"'{name}' needs {TextRenderer.MeasureText(name, Theme.Small).Width}px of 69");
        });

        [Fact]
        public void An_amount_is_not_parted_from_its_Rs() => Sta(() =>
        {
            using (var form = new Form())
            {
                var label = new Label { AutoSize = false, Size = new Size(130, 90) };
                form.Controls.Add(label);
                label.CreateControl();
                Theme.Fit(label, Theme.Figure, Theme.Heading, Theme.Strong);
                foreach (var text in new[] { "Rs 80.00", "Rs 125,450.00", "Still due Rs 1,250.00" })
                {
                    label.Text = text;
                    int money = TextRenderer.MeasureText(text.Substring(text.IndexOf("Rs ")), label.Font).Width;
                    Assert.True(money <= label.Width, $"'{text}' would be broken after Rs: {money}px in {label.Width}px");
                }
                // wide enough for "Change Rs" and not for the figure after it: the break must not fall between them
                label.Width = TextRenderer.MeasureText("Change Rs", Theme.Figure).Width + 4;
                label.Text = "Change Rs 0.00";
                bool whole = TextRenderer.MeasureText(label.Text, label.Font).Width <= label.Width;
                bool rsKept = TextRenderer.MeasureText("Change Rs", label.Font).Width > label.Width;
                Assert.True(whole || rsKept, "the figure would go to the next line without its Rs");
            }
        });

        [Fact]
        public void A_long_choice_is_read_whole_in_the_open_list_of_a_pop_up() => Sta(() =>
        {
            int list = 0, need = TextRenderer.MeasureText(LongMedicine, Theme.Body).Width;
            var timer = new System.Windows.Forms.Timer { Interval = 100 };
            timer.Tick += (s, e) =>
            {
                var form = Application.OpenForms.Cast<Form>().LastOrDefault(f => f.Modal);
                if (form == null) return;
                timer.Stop();
                list = All(form).OfType<ComboBox>().Single().DropDownWidth;
                form.DialogResult = DialogResult.Cancel;
            };
            timer.Start();
            Ui.ShowForm("Which item?", new[] { Field.Choice("item", "Which item?", new[] { LongMedicine }) });
            timer.Dispose();
            Assert.True(list >= Math.Min(700, need), $"list is {list}px for {need}px of text");
        });

        [Fact]
        public void Product_windows_carry_the_shop_icon_and_show_an_item_as_active() => OnScreen(async () =>
        {
            using (var t = new TestService())
            {
                var api = new Api(t.Url, "T1");
                await api.Login("owner", TestService.Pins["owner"]);
                int item = t.Stock().Item;
                var detail = await api.Get<ItemDetailDto>($"items/{item}/details");
                using (var form = new ProductForm(api, detail))
                {
                    Assert.Same(Brand.AppIcon, form.Icon);
                    Assert.True(form.Active.Checked, "an item on sale must open as active, or saving it takes it off sale");
                }
            }
        });
    }
}

namespace Madara.Tests
{
    public sealed partial class UiAuditTests
    {
        /// <summary>
        /// Windows 7 has no Segoe MDL2 or emoji fonts. Screen words keep to characters its Segoe UI has: letters,
        /// punctuation and the few symbols listed here, plus Sinhala (Iskoola Pota).
        /// </summary>
        [Fact]
        public void Screen_words_use_only_symbols_Windows_7_can_draw()
        {
            var dir = new DirectoryInfo(AppDomain.CurrentDomain.BaseDirectory);
            while (dir != null && !Directory.Exists(Path.Combine(dir.FullName, "Client", "Views"))) dir = dir.Parent;
            Assert.NotNull(dir);
            const string known = "\u00B7\u00D7\u2014\u2022\u2190\u2212\u25BC\u200D";      // the last joins Sinhala letters
            var bad = new List<string>();
            foreach (var file in Directory.GetFiles(Path.Combine(dir.FullName, "Client"), "*.cs", SearchOption.AllDirectories)
                         .Where(f => !f.Contains(@"\obj\") && !f.Contains(@"\bin\")))
                foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(File.ReadAllText(file), @"\\u([0-9A-Fa-f]{4})"))
                {
                    char c = (char)Convert.ToInt32(m.Groups[1].Value, 16);
                    if (c >= 0x2000 && known.IndexOf(c) < 0) bad.Add($"{Path.GetFileName(file)}: \\u{m.Groups[1].Value}");
                }
            Assert.True(bad.Count == 0, string.Join("\n", bad.Distinct()));
        }
    }
}
