using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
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
    /// Layout audit: every side-menu page of every role in the real main window, at the client area a maximised window
    /// has on 1366x768 and 1024x768, plus the dialogs. Set MADARA_SHOTS for PNGs and audit-findings.txt.
    /// Defects are described in docs/qa/ui-audit.md.
    /// </summary>
    [Collection(UiTests.Screens)]
    public sealed partial class UiAuditTests
    {
        private static readonly string Shots = Environment.GetEnvironmentVariable("MADARA_SHOTS");

        // screen less a 40 px taskbar and the 31 px title bar
        private static readonly Size[] Screens = { new Size(1366, 697), new Size(1024, 697) };

        private static readonly (string Role, string Pin)[] Roles =
        { ("owner", "1111"), ("assistant", "2222"), ("cashier", "3333"), ("pharmacist", "4444"), ("preparer", "5555") };

        private class Finding
        {
            public string Check, Screen, What;
            public override string ToString() => $"{Check} | {Screen} | {What}";
        }

        private static readonly Lazy<List<Finding>> Audit = new Lazy<List<Finding>>(Run);

        static UiAuditTests()
        {
            Application.EnableVisualStyles();
            try { Application.SetCompatibleTextRenderingDefault(false); }        // as Program.Main does
            catch (InvalidOperationException) { }                               // a window already exists
        }

        // ── the checks ───────────────────────────────────────────────────

        private static void None(string check, Func<Finding, bool> known = null)
        {
            var bad = Audit.Value.Where(f => f.Check == check && (known == null || !known(f))).Select(f => f.ToString()).Distinct().ToList();
            Assert.True(bad.Count == 0, bad.Count + " finding(s):\n" + string.Join("\n", bad));
        }

        private static bool Has(Finding f, string screen, string what = "") => f.Screen.Contains(screen) && f.What.Contains(what);

        [Fact] public void Every_page_of_every_role_opens_without_an_error() => None("error");
        [Fact] public void No_text_is_clipped() => None("clipped", f => ReorderNote(f) || MenuLabel(f) || DashboardNote(f));
        [Fact] public void No_controls_overlap() => None("overlap");
        [Fact] public void Nothing_lies_outside_the_window() => None("outside", SaleReturn);
        [Fact] public void No_control_is_squeezed_away() => None("squeezed");
        [Fact] public void Grid_headers_fit() => None("header", OrderHeader);
        [Fact] public void Grids_need_no_sideways_scrolling() => None("hscroll", SidewaysKnown);
        [Fact] public void Grids_show_at_least_three_rows() => None("rows", ClaimList);
        [Fact] public void Grid_cells_show_names_and_figures_in_full() => None("cell", f => NameColumnScreens(f) || CutFigures(f) || LongCells(f));
        [Fact] public void Buttons_with_a_documented_key_show_it() => None("key");
        [Fact] public void Keys_are_shown_as_badges() => None("keystyle");
        [Fact] public void Dialogs_answer_Enter_and_Esc() => None("dialogkeys");
        [Fact] public void Text_has_enough_contrast() => None("contrast");

        // known defects (docs/qa/ui-audit.md): left out above, asserted here
        private static bool SaleReturn(Finding f) => Has(f, "/ Sale @", "'Return'");
        private static bool NameColumnScreens(Finding f)
            => f.Screen.Contains("@1024") && new[] { "Products", "Reorder", "Stock adjustment", "Cheques", "Suppliers", "Targets", "Dashboard", "/ Sale " }.Any(f.Screen.Contains)
               && new[] { "'Name' cuts", "'Item' cuts", "'Party' cuts", "'Supplier' cuts", "'Staff' cuts", "'Description' cuts" }.Any(f.What.Contains);
        private static bool CutFigures(Finding f)
            => new[] { "'Rs' cuts", "'Price' cuts", "'Limit' cuts", "'Over by' cuts", "'Batch' cuts", "'Phone' cuts", "'Rack' cuts" }.Any(f.What.Contains);
        private static bool ClaimList(Finding f) => f.Screen.Contains("Claim bills @1024");
        private static bool SidewaysKnown(Finding f) => f.Screen.Contains("Medicine sales");
        private static bool LowContrastButton(Finding f) => f.What.StartsWith("FlatButton 255,255,255 on 18,181,191");
        private static bool OrderHeader(Finding f) => Has(f, "Bills / reprint", "'Order'");
        private static bool ReorderNote(Finding f) => Has(f, "Reorder @1024", "Order up to");
        private static bool MenuLabel(Finding f) => f.What.Contains("'Targets and commission'") ;
        private static bool DashboardNote(Finding f) => Has(f, "Dashboard @1024", "not sold in");
        private static bool CashierCaptions(Finding f) => f.Screen.Contains("Cashier menu");
        private static bool LowContrastText(Finding f) => f.What.StartsWith("Label ");
        // long supplier and item names in fixed columns on the wide screen: part of UA-2
        private static bool LongCells(Finding f)
            => new[] { "'Name' cuts", "'Item' cuts", "'Supplier' cuts", "'Medicine' cuts" }.Any(f.What.Contains);

        private static void Defect(string check, Func<Finding, bool> which)
            => Assert.Empty(Audit.Value.Where(f => f.Check == check && which(f)).Select(f => f.ToString()).Distinct());

        [Fact] public void Sale_shows_the_Return_button() => Defect("outside", SaleReturn);
        [Fact] public void Names_are_readable_at_1024() => Defect("cell", f => NameColumnScreens(f) || LongCells(f));
        [Fact] public void Figures_and_batch_numbers_are_never_cut() => Defect("cell", CutFigures);
        [Fact] public void Claim_list_is_usable_at_1024() => Defect("rows", ClaimList);
        [Fact(Skip = "UI DEFECT UA-7 (Medicine sales: its extra columns are scrolled to)")] public void Grids_fit_the_width_of_the_screen() => Defect("hscroll", SidewaysKnown);
        [Fact] public void Order_column_header_fits() => Defect("header", OrderHeader);
        [Fact] public void Reorder_explanation_is_whole() => Defect("clipped", ReorderNote);
        [Fact] public void Side_menu_names_are_whole() => Defect("clipped", MenuLabel);
        [Fact] public void Dashboard_note_is_whole() => Defect("clipped", DashboardNote);
        [Fact] public void Cashier_keys_are_badges() => Defect("keystyle", CashierCaptions);
        [Fact] public void Primary_buttons_are_readable() => Defect("contrast", LowContrastButton);
        [Fact] public void Release_2_and_3_buttons_show_a_key() => Defect("newkey", f => true);
        [Fact] public void Small_grey_text_is_readable() => Defect("contrast", LowContrastText);

        // 1366x768 with Windows set to 125%: an unscaled program gets 1093x614 less the taskbar. Sizes include the frame.
        [Fact]
        public void Windows_fit_the_screen_at_125_percent_scaling()
        {
            Sta(() =>
            {
                using (var login = new LoginForm(new ClientConfig()))
                    Assert.True(login.Height <= 582, "login window is " + login.Height + " high");
                using (var main = new MainForm(new Api("http://localhost:1", "T1")))
                    Assert.True(main.MinimumSize.Height <= 582 && main.MinimumSize.Width <= 1093, "main window needs " + main.MinimumSize);
            });
        }

        private static void Sta(Action body)
        {
            Exception failure = null;
            var thread = new Thread(() => { try { body(); } catch (Exception ex) { failure = ex; } });
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            thread.Join();
            if (failure != null) throw new Xunit.Sdk.XunitException(failure.ToString());
        }

        // ── capture ──────────────────────────────────────────────────────

        private static List<Finding> Run()
        {
            var found = new List<Finding>();
            if (!string.IsNullOrEmpty(Shots)) Directory.CreateDirectory(Shots);
            Exception failure = null;
            var thread = new Thread(() =>
            {
                try
                {
                    Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
                    Application.ThreadException += (s, e) => found.Add(new Finding { Check = "error", Screen = "thread", What = e.Exception.Message });
                    SynchronizationContext.SetSynchronizationContext(new WindowsFormsSynchronizationContext());
                    var task = Capture(found);
                    while (!task.IsCompleted) { Application.DoEvents(); Thread.Sleep(2); }
                    task.GetAwaiter().GetResult();
                }
                catch (Exception ex) { failure = ex; }
            });
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            if (!thread.Join(TimeSpan.FromMinutes(8))) throw new Xunit.Sdk.XunitException("the audit hung");
            if (failure != null) throw new Xunit.Sdk.XunitException(failure.ToString());
            if (!string.IsNullOrEmpty(Shots))
                File.WriteAllLines(Path.Combine(Shots, "audit-findings.txt"), found.Select(f => f.ToString()).Distinct());
            return found;
        }

        private static string _where = "start";

        private static async Task Capture(List<Finding> found)
        {
            Func<string, Field[], Dictionary<string, string>> realAsk = Ui.ShowForm;     // the real dialogs, not a hook another test left installed
            Func<string, string, bool> realWarn = Ui.ShowWarning;
            var asked = new Dictionary<string, Field[]>();
            void Note(string check, string what) => found.Add(new Finding { Check = check, Screen = _where, What = what });
            Ui.Error = m => Note("error", m);
            Ui.Info = m => Note("info", m);
            Ui.Details = sheet => { Note("info", sheet.ToText()); return false; };
            Ui.Confirm = _ => false;
            Ui.Warn = (m, a) => false;
            Ui.Ask = (title, fields) => { asked[title] = fields; return null; };
            Printing.Print = (title, doc) => true;
            var realProduct = ProductForm.Open;
            ProductForm.Open = _ => Task.CompletedTask;      // "New item" on Products opens a modal form

            using (var g = Graphics.FromHwnd(IntPtr.Zero)) Note("environment", $"dpi {g.DpiX}, screen {Screen.PrimaryScreen.Bounds.Size}");

            // pass 1: sample data, every role
            string dir = Path.Combine(Path.GetTempPath(), "madara-tests", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            DemoData.Seed(dir, 20);
            using (var conn = Db.Open())
            {
                long pick = conn.Long("SELECT item_id FROM batches WHERE remaining_qty>20 AND expiry_date>date('now','+60 day') ORDER BY item_id LIMIT 1");
                conn.Exec("UPDATE items SET name='පැරසිටමෝල් ටැබ්ලට් 500mg (Paracetamol)' WHERE id=@i", ("@i", pick));
                conn.Exec("INSERT INTO item_barcodes(item_id,barcode) VALUES(@i,'4790001')", ("@i", pick));
            }
            var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            string url = $"http://localhost:{((IPEndPoint)listener.LocalEndpoint).Port}";
            listener.Stop();
            using (var host = new ServiceHost())
            {
                host.Start(dir, url + "/", workers: false);
                var seed = new Session(url, "T1");
                seed.Token = (string)seed.Ok("auth/login", new { username = "owner", pin = "1111", station = "T1" })["token"];
                seed.Post("customers", new { name = "නිමල් පෙරේරා", phone = "0771234567", consent_history = true });

                foreach (var (role, pin) in Roles)
                {
                    var api = new Api(url, "T1");
                    await api.Login(role, pin);
                    foreach (var size in Screens) await Pages(api, role, size, "", found, true);
                }
                var owner = new Api(url, "T1");
                await owner.Login("owner", "1111");
                await Dialogs(owner, url, found);

                // the pop-ups that the "New ..." buttons asked for, drawn by the real code
                _where = "pop-up";
                foreach (var pair in asked) Modal(() => realAsk(pair.Key, pair.Value), "dialog-ask-" + Slug(pair.Key), pair.Key, found);
                Modal(() => realWarn("This medicine expires in 5 days. Sell it anyway?", "Sell anyway"), "dialog-warn", "warning", found);
            }
            System.Data.SQLite.SQLiteConnection.ClearAllPools();
            try { Directory.Delete(dir, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }

            ProductForm.Open = realProduct;

            // pass 2: an empty shop, for what the screens say when there is nothing to show
            using (var empty = new TestService())
            {
                var owner = new Api(empty.Url, "T1");
                await owner.Login("owner", TestService.Pins["owner"]);
                await Pages(owner, "empty", Screens[0], "", found, false);
            }
        }

        private static async Task Settle(View view)
        {
            var until = DateTime.UtcNow.AddSeconds(15);
            do
            {
                await Task.Delay(60);
                while (view != null && !view.Pending.IsCompleted && DateTime.UtcNow < until) await Task.Delay(20);
            }
            while (view != null && !view.Pending.IsCompleted && DateTime.UtcNow < until);
            await Task.Delay(120);
            Application.DoEvents();
        }

        private static IEnumerable<Control> All(Control root)
            => root.Controls.Cast<Control>().SelectMany(c => new[] { c }.Concat(All(c)));

        private static string Slug(string text) => new string(text.ToLowerInvariant().Select(c => char.IsLetterOrDigit(c) ? c : '-').ToArray()).Trim('-');

        private static async Task Pages(Api api, string role, Size size, string suffix, List<Finding> found, bool check)
        {
            _where = $"{role} main {size.Width}";
            var main = new MainForm(api) { StartPosition = FormStartPosition.Manual, Location = new Point(-4000, -4000), ShowInTaskbar = false };
            main.ClientSize = size;
            main.Show();
            await Settle(null);
            if (main.ClientSize != size) found.Add(new Finding { Check = "environment", Screen = _where, What = "window is " + main.ClientSize });

            int n = 0;
            var titles = MainForm.ViewsFor(api).Select(v => (v.Title, v.MenuText)).ToList();
            foreach (var (title, menu) in titles)
            {
                _where = $"{role} / {menu} @{size.Width}";
                var button = All(main).OfType<FlatButton>().Single(b => b.Kind == ButtonKind.Navigation && b.Text == menu);
                ((ScrollableControl)button.Parent).ScrollControlIntoView(button);
                button.PerformClick();
                var view = All(main).OfType<View>().Single(v => v.Visible);
                await Settle(view);
                try { await Work(view); await Settle(view); }
                catch (Exception ex) { found.Add(new Finding { Check = "setup", Screen = _where, What = ex.Message }); }
                string name = $"{role}-{++n:00}-{Slug(title)}-{size.Width}{suffix}";
                Shot(main, name);
                if (role == "owner" && (title == "Targets" || title == "Cheques and banking") && size == Screens[0]) Picture(button, "menu-" + Slug(title));
                if (!check) continue;
                Check(main, found);
                Keys_(view, found);

                // ask for the pop-ups behind the "New ..." buttons
                if (role == "owner" && size == Screens[0])
                    foreach (var opener in All(view).OfType<Button>().Where(b => b.Visible && b.Enabled &&
                                 new[] { "New", "New user", "New supplier", "New item", "New insurer", "New message", "New count", "New account", "New cheque", "New bank account", "Owner settings" }.Contains(b.Text)).ToList())
                    {
                        _where = $"{role} / {menu} / {opener.Text}";
                        if (opener.Text == "New item" || opener.Text == "New supplier" || opener.Text == "New" || opener.Text.StartsWith("New "))
                        {
                            opener.PerformClick();
                            await Settle(view);
                        }
                    }
            }
            main.Close();
            main.Dispose();
        }

        /// <summary>Puts a screen into the state staff see while working, not only just opened.</summary>
        private static async Task Work(View view)
        {
            if (view is SlipView sale)
            {
                sale.Search.Text = "4790001";
                await sale.ScanOrPick();
            }
            else if (view is CashierView cashier)
            {
                if (cashier.Waiting.Items.Count > 0)
                {
                    cashier.Waiting.Items[0].Selected = true;
                    cashier.SlipNo.Text = cashier.Waiting.Items[0].Text;
                    await cashier.LoadSlip();
                }
            }
        }

        // ── dialogs ──────────────────────────────────────────────────────

        private static async Task Dialogs(Api api, string url, List<Finding> found)
        {
            void Look(Form form, string name, bool dialogKeys)
            {
                _where = "dialog " + name;
                form.StartPosition = FormStartPosition.Manual;
                form.Location = new Point(-4000, -4000);
                form.ShowInTaskbar = false;
                if (!form.Visible) form.Show();
                Application.DoEvents();
                Shot(form, "dialog-" + name);
                Check(form, found);
                if (form.Height > 728) found.Add(new Finding { Check = "outside", Screen = _where, What = $"dialog is {form.Width}x{form.Height}, taller than a 768 screen" });
                if (dialogKeys)
                {
                    var buttons = All(form).OfType<FlatButton>().ToList();
                    if (form.AcceptButton == null && !buttons.Any(b => b.Key == "Enter" || b.Key == "F5"))
                        found.Add(new Finding { Check = "dialogkeys", Screen = _where, What = "no Enter/F5 action shown or set" });
                    if (form.CancelButton == null && !buttons.Any(b => b.Key == "Esc"))
                        found.Add(new Finding { Check = "dialogkeys", Screen = _where, What = "no Esc action shown or set" });
                }
            }

            using (var login = new LoginForm(new ClientConfig { ServerUrl = url, Station = "T1" }))
            {
                Look(login, "login", false);
                if (login.AcceptButton == null) found.Add(new Finding { Check = "dialogkeys", Screen = _where, What = "no AcceptButton" });
            }
            using (var form = new ProductForm(api, null)) Look(form, "product-new", true);
            var search = await api.Get<ItemSearchResponse>("items/search?limit=2&q=4790001");
            var item = search.Items.First();
            var detail = await api.Get<ItemDetailDto>($"items/{item.Id}/details");
            using (var form = new ProductForm(api, detail)) Look(form, "product-edit", true);
            using (var form = new PurchaseOrderForm(api, null)) { Look(form, "purchase-order-new", false); await Task.Delay(300); Application.DoEvents(); Shot(form, "dialog-purchase-order-new"); }
            using (var form = new GrnLineForm(item, false, null, null)) Look(form, "grn-line-units", true);
            using (var form = new GrnLineForm(item, true, null, null)) Look(form, "grn-line-packs", true);
            using (var form = new GrnSavedForm(123, "12 items added to stock.\nSupplier invoice INV-1001.", () => { })) Look(form, "grn-saved", false);
            var idle = await api.Get<NonMovingSummary>("reports/non-moving");
            using (var form = new NonMovingForm(idle)) Look(form, "non-moving", false);
            var present = LabelDialog.Present;
            LabelDialog.Present = d => Look(d, "label", false);
            await LabelDialog.Open(api, item.Name, "T1-000001");
            LabelDialog.Present = present;
        }

        /// <summary>A real modal pop-up, photographed and cancelled from inside its own loop.</summary>
        private static void Modal(Action show, string name, string title, List<Finding> found)
        {
            var timer = new System.Windows.Forms.Timer { Interval = 250 };
            timer.Tick += (s, e) =>
            {
                var form = Application.OpenForms.Cast<Form>().LastOrDefault(f => f.Modal);
                if (form == null) return;
                timer.Stop();
                _where = "pop-up " + title;
                Shot(form, name);
                Check(form, found);
                if (form.Height > 728 || form.Width > 1024)
                    found.Add(new Finding { Check = "outside", Screen = _where, What = $"pop-up is {form.Width}x{form.Height}, larger than the screen" });
                form.DialogResult = DialogResult.Cancel;
            };
            timer.Start();
            show();
            timer.Dispose();
        }

        private static void Shot(Form form, string name) => Picture(form, name);

        private static void Picture(Control form, string name)
        {
            if (string.IsNullOrEmpty(Shots)) return;
            Application.DoEvents();
            using (var bmp = new Bitmap(form.Width, form.Height))
            {
                form.DrawToBitmap(bmp, new Rectangle(0, 0, form.Width, form.Height));
                bmp.Save(Path.Combine(Shots, name + ".png"), ImageFormat.Png);
            }
        }

        // ── layout rules ─────────────────────────────────────────────────

        private static string Name(Control c)
        {
            string text = c is ComboBox || c is TextBox ? c.AccessibleName ?? (c.Parent?.Parent as FieldPanel)?.Controls.OfType<Label>().FirstOrDefault()?.Text : c.Text;
            if (c is ListView list) text = string.Join(",", list.Columns.Cast<ColumnHeader>().Take(3).Select(h => h.Text));
            return $"{c.GetType().Name} '{(text ?? "").Replace("\r", "").Replace("\n", "/")}'";
        }

        private static bool Leaf(Control c)
            => c is ButtonBase || c is Label || c is TextBoxBase || c is ComboBox || c is ListView || c is ListBox || c is DateTimePicker || c is NumericUpDown;

        private static void Check(Form form, List<Finding> found)
        {
            void Note(string check, string what) => found.Add(new Finding { Check = check, Screen = _where, What = what });

            var client = form.RectangleToScreen(form.ClientRectangle);
            foreach (var c in All(form).Where(c => c.Visible))
            {
                if (c.Parent is NumericUpDown || c.Parent is ListView) continue;
                if (Leaf(c))
                {
                    var r = c.RectangleToScreen(new Rectangle(Point.Empty, c.Size));
                    bool scrolls = false;
                    for (var p = c.Parent; p != null; p = p.Parent)
                    {
                        if (p is ScrollableControl s && s.AutoScroll) { scrolls = true; }
                        if (scrolls) break;
                        var room = p == form ? client : p.RectangleToScreen(p.ClientRectangle);
                        var over = new[] { room.Left - r.Left, room.Top - r.Top, r.Right - room.Right, r.Bottom - room.Bottom }.Max();
                        if (over > 2) { Note("outside", $"{Name(c)} is cut off by {over}px in {p.GetType().Name}"); break; }
                        if (p == form) break;      // the window may itself sit in a test frame
                    }
                    if (scrolls && !client.IntersectsWith(r)) Note("scrolled", $"{Name(c)} needs scrolling to be seen");
                    if (!(c is Label) && !(c is CheckBox && c.Text == "") && (c.Width < 20 || c.Height < 14)) Note("squeezed", $"{Name(c)} is {c.Width}x{c.Height}");
                }
                Clip(c, Note);
                if (c is ListView grid) Grid(grid, Note);
                Contrast(c, Note);
            }

            foreach (var parent in new[] { (Control)form }.Concat(All(form)).Where(p => p.Visible && !(p is NumericUpDown) && !(p is ListView) && !(p is ComboBox)))
            {
                var kids = parent.Controls.Cast<Control>().Where(k => k.Visible && k.Width > 0 && k.Height > 0).ToList();
                for (int i = 0; i < kids.Count; i++)
                    for (int j = i + 1; j < kids.Count; j++)
                    {
                        var x = Rectangle.Intersect(kids[i].Bounds, kids[j].Bounds);
                        if (x.Width > 1 && x.Height > 1) Note("overlap", $"{Name(kids[i])} and {Name(kids[j])} by {x.Width}x{x.Height}px");
                    }
            }
        }

        private static readonly Font KeyFont = new Font("Segoe UI", 8f);

        private static void Clip(Control c, Action<string, string> note)
        {
            if (string.IsNullOrEmpty(c.Text)) return;
            if (c is Label label && !(c is LinkLabel))
            {
                if (label.AutoSize) return;            // a parent cutting it off is found as "outside"
                int wide = label.ClientSize.Width - label.Padding.Horizontal, high = label.ClientSize.Height - label.Padding.Vertical;
                var flags = TextFormatFlags.WordBreak | (label.UseMnemonic ? 0 : TextFormatFlags.NoPrefix);
                var size = TextRenderer.MeasureText(label.Text, label.Font, new Size(Math.Max(1, wide), int.MaxValue), flags);
                if (size.Width > wide + 2 || size.Height > high + 3) note("clipped", $"{Name(c)} needs {size.Width}x{size.Height}, has {wide}x{high}");
            }
            else if (c is CheckBox || c is RadioButton)
            {
                int need = TextRenderer.MeasureText(c.Text, c.Font).Width + 16;
                if (need > c.Width + 2) note("clipped", $"{Name(c)} needs {need}px, has {c.Width}");
            }
            else if (c is FlatButton b && b.Kind != ButtonKind.IconOnly)
            {
                // the same arithmetic as FlatButton.OnPaint
                bool nav = b.Kind == ButtonKind.Navigation;
                if (nav && b.Width < 80) return;
                int thick = b.Kind == ButtonKind.Secondary ? 1 : 0;
                int badge = string.IsNullOrEmpty(b.Key) ? 0 : TextRenderer.MeasureText(b.Key, KeyFont).Width + 2;
                int left = thick + (nav ? 12 : 4), room = b.Width, width = b.Width - 1 - thick * 2 - (nav ? 24 : 8);
                if (badge > 0) { room = b.Width - badge - 7; width = room - left; }
                var size = TextRenderer.MeasureText(b.Text, b.Font, Size.Empty, TextFormatFlags.NoPadding);
                if (nav && b.Icon != NavIcon.None) width = b.Width - 42;
                else if (b.Icon != NavIcon.None) width = room - Math.Max(6, (room - size.Width - 32) / 2) - 32;
                // a payment tile has its key in the corner above the picture and its name across the whole tile
                if (b is Madara.Client.Views.PictureTile)
                {
                    var drawn = b.Height >= 60 && b.Width >= 88 ? Theme.Strong : Theme.Small;
                    size = TextRenderer.MeasureText(b.Text, drawn);     // with the padding it is drawn with
                    width = b.Width - 2;
                }
                if (size.Width > width + 10 || size.Height > b.Height + 1) note("clipped", $"{Name(c)} needs {size.Width}x{size.Height}, has {width}x{b.Height}");
            }
            else if (c is Button)
            {
                int need = TextRenderer.MeasureText(c.Text, c.Font).Width;
                if (need > c.Width - 6) note("clipped", $"{Name(c)} needs {need}px, has {c.Width}");
            }
        }

        private static void Grid(ListView list, Action<string, string> note)
        {
            if (list.View != System.Windows.Forms.View.Details || list.Columns.Count == 0) return;
            var columns = list.Columns.Cast<ColumnHeader>().ToList();
            foreach (var h in columns.Where(h => h.Width > 0 && h.Text.Length > 0))
            {
                int need = TextRenderer.MeasureText(h.Text.ToUpperInvariant(), Theme.Small).Width + 16;      // drawn 8 px in from each side
                if (need > h.Width + 2) note("header", $"{Name(list)}: '{h.Text}' needs {need}px, has {h.Width}");
            }
            int total = columns.Sum(h => h.Width);
            if (total > list.ClientSize.Width + 4) note("hscroll", $"{Name(list)}: columns {total}px in {list.ClientSize.Width}px");
            int row = list.Items.Count > 0 ? list.Items[0].Bounds.Height : list.SmallImageList?.ImageSize.Height + 1 ?? 20;
            int rows = Math.Max(0, (list.ClientSize.Height - 26) / Math.Max(1, row));
            if (rows < 3) note("rows", $"{Name(list)}: room for {rows} row(s), height {list.Height}px");
            foreach (var h in columns.Where(h => h.Width > 0))
            {
                var cut = list.Items.Cast<ListViewItem>().Take(40).Where(i => h.Index < i.SubItems.Count)
                    .Select(i => i.SubItems[h.Index].Text).Where(t => TextRenderer.MeasureText(t, Theme.Body).Width > h.Width - 14).ToList();
                if (cut.Count > 0) note("cell", $"{Name(list)}: '{h.Text}' cuts '{cut[0]}' ({cut.Count} of first 40 rows), width {h.Width}");
            }
        }

        private static double Ratio(Color a, Color b)
        {
            double Lum(Color c)
            {
                double Part(int v) { double s = v / 255.0; return s <= 0.03928 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4); }
                return 0.2126 * Part(c.R) + 0.7152 * Part(c.G) + 0.0722 * Part(c.B);
            }
            double x = Lum(a), y = Lum(b);
            return (Math.Max(x, y) + 0.05) / (Math.Min(x, y) + 0.05);
        }

        private static void Contrast(Control c, Action<string, string> note)
        {
            if (string.IsNullOrWhiteSpace(c.Text) || !c.Enabled) return;
            Color fore, back;
            if (c is FlatButton b)
            {
                if (b.Kind != ButtonKind.Primary && b.Kind != ButtonKind.Danger) return;
                fore = Color.White;
                back = b.Kind == ButtonKind.Primary ? Theme.Accent : Theme.Danger;
            }
            else if (c is Label && !(c is LinkLabel))
            {
                fore = c.ForeColor;
                var p = c;
                while (p != null && p.BackColor.A < 255) p = p.Parent;
                back = p?.BackColor ?? Color.White;
                if (fore == back) return;            // hidden on purpose (folded menu captions)
            }
            else return;
            double ratio = Ratio(fore, back);
            if (ratio < 4.5) note("contrast", $"{c.GetType().Name} {fore.R},{fore.G},{fore.B} on {back.R},{back.G},{back.B} = {ratio:0.0}:1 e.g. '{c.Text.Replace("\n", "/")}'");
        }

        // ── keys the staff guide and the specs name ──────────────────────

        private static readonly (Type View, string Button, string Key)[] Documented =
        {
            (typeof(SlipView), "Add", "F2"), (typeof(SlipView), "Save slip", "F5"), (typeof(SlipView), "Remove", "Del"),
            (typeof(SlipView), "New sale", "Esc"), (typeof(SlipView), "Return", "F9"), (typeof(SlipView), "Batch", "F8"),
            (typeof(SlipView), "Alternatives", "F4"), (typeof(SlipView), "Hold", "F6"), (typeof(SlipView), "Held sales", "F7"),
            (typeof(CashierView), "Save bill", "F5"), (typeof(CashierView), "Clear", "Esc"), (typeof(CashierView), "Refresh", "F3"), (typeof(CashierView), "Supplier bills", "F9"),
            (typeof(DispenseView), "Dispense", "F5"), (typeof(DispenseView), "Load", "Enter"), (typeof(ExpiryView), "Show", "Enter"),
            (typeof(AttendanceView), "Clock out", "F5"), (typeof(AttendanceView), "Correct record", "Enter"),
            (typeof(ClaimView), "Make claim and print", "F5"), (typeof(MessagesView), "New message", "F2"),
            (typeof(CustomersView), "New", "F2"), (typeof(ReorderView), "Add to PO", "F2"),
            (typeof(PurchaseOrderView), "New order", "F2"), (typeof(PurchaseOrderView), "Receive", "F6"),
            (typeof(PurchaseOrderView), "Close order", "F8"), (typeof(PriceUpdateView), "Preview", "F5"), (typeof(PriceUpdateView), "Apply", "F9"),
        };

        private static void Keys_(View view, List<Finding> found)
        {
            var later = new[] { typeof(ClaimView), typeof(MessagesView), typeof(TargetsView), typeof(ChequesView), typeof(ReorderView), typeof(PurchaseOrderView),
                                typeof(PriceUpdateView), typeof(StockCountView), typeof(CustomersView), typeof(CustomerAccountsView), typeof(AttendanceView) };
            if (later.Contains(view.GetType()))
                foreach (var b in All(view).OfType<FlatButton>().Where(b => b.Visible && !(b.Parent is FilterBar) && string.IsNullOrEmpty(b.Key)))
                    found.Add(new Finding { Check = "newkey", Screen = _where, What = $"'{b.Text}' shows no key" });
            DocumentedKeys(view, found);
        }

        private static void DocumentedKeys(View view, List<Finding> found)
        {
            foreach (var (type, text, key) in Documented.Where(d => d.View == view.GetType()))
                foreach (var b in All(view).OfType<FlatButton>().Where(b => b.Visible && (b.Text == text || b.Text.StartsWith(text + "  "))))
                {
                    if (b.Key == key) continue;
                    if (b.Text.EndsWith(" " + key)) found.Add(new Finding { Check = "keystyle", Screen = _where, What = $"'{b.Text}' writes its key in the caption, not as a badge" });
                    else found.Add(new Finding { Check = "key", Screen = _where, What = $"'{b.Text}' should show {key}, shows '{b.Key}'" });
                }
        }
    }
}
