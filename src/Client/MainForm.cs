using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;
using Madara.Client.Views;
using Madara.Shared;
using Newtonsoft.Json.Linq;

namespace Madara.Client
{
    /// <summary>One window for every role; the tabs are what the role may do.</summary>
    public class MainForm : Form, IMessageFilter
    {
        private readonly Api _api;
        private readonly Panel _content = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Page };
        private readonly Label _heading = new Label { Dock = DockStyle.Top, Height = 46, Font = Theme.PageTitle, TextAlign = ContentAlignment.BottomLeft, Padding = new Padding(16, 0, 0, 2) };
        /// <summary>Holds the screens: the size of the content area, or larger and scrolled when that is too small.</summary>
        private readonly Panel _sheet = new Panel();
        private readonly FlowLayoutPanel _menu;
        private readonly Panel _side;
        private readonly System.Collections.Generic.List<Label> _groups = new System.Collections.Generic.List<Label>();
        private FormWindowState _before;
        private readonly List<(View View, FlatButton Button)> _pages = new List<(View, FlatButton)>();
        private View _current;
        private readonly ToolStripStatusLabel _status = new ToolStripStatusLabel("Ready") { Spring = true, TextAlign = ContentAlignment.MiddleLeft };
        // the status bar: shop, who, shift, connection, date and time, version
        internal readonly ToolStripStatusLabel ShopName = new ToolStripStatusLabel(), Who = new ToolStripStatusLabel(),
            ShiftState = new ToolStripStatusLabel("No shift"), Online = new ToolStripStatusLabel("Connected") { ForeColor = Theme.Good },
            Clock = new ToolStripStatusLabel(), Version = new ToolStripStatusLabel();
        private readonly Timer _tick = new Timer { Interval = 1000 };
        private int _untilPing = 10;
        private bool _pinging;
        private NotifyIcon _tray;
        private bool _backupAlerted;
        private int _ticks;
        /// <summary>Seconds a status bar message stays before it gives way to "Ready".</summary>
        internal const int MessageSeconds = 30;
        private int _messageLeft;

        public bool LoggedOut { get; private set; }

        /// <summary>
        /// The screen opened after login (owner, 2027-01-01): owner the dashboard, cashier the cashier menu, preparer goods
        /// received, assistant the sale. One person with several roles gets the first that fits in that order; anyone else,
        /// or a preparer without stock rights, the first screen of the menu.
        /// </summary>
        internal static View StartPage(Api api, IList<View> views)
        {
            var wanted = new (string Role, Type View)[]
            {
                ("owner", typeof(DashboardView)), ("cashier", typeof(CashierView)),
                ("preparer", typeof(GrnView)), ("assistant", typeof(SlipView)),
            };
            foreach (var (role, type) in wanted)
            {
                if (!api.Is(role)) continue;
                var view = views.FirstOrDefault(v => v.GetType() == type);
                if (view != null) return view;
            }
            return views.FirstOrDefault();
        }

        internal static IEnumerable<View> ViewsFor(Api api)
        {
            bool Is(params string[] roles) => api.Is(roles);
            if (Is("owner")) yield return new DashboardView(api);
            if (Is("assistant", "preparer", "cashier", "owner")) yield return new SlipView(api);
            if (Is("cashier", "owner")) yield return new CashierView(api);
            if (Is("pharmacist", "owner")) yield return new DispenseView(api);
            if (Is("assistant", "cashier", "owner")) yield return new CreditNoteView(api);
            if (Is("cashier", "pharmacist", "owner")) yield return new BillsView(api);
            if (Is("cashier", "pharmacist", "owner")) yield return new ClaimView(api);
            if (Is("assistant", "preparer", "pharmacist", "owner")) yield return new LabelView(api);
            if (Is("assistant", "cashier", "pharmacist", "owner")) yield return new CustomersView(api);
            if (Is("cashier", "pharmacist", "owner")) yield return new CustomerAccountsView(api);
            if (Is("preparer", "pharmacist", "owner") || api.CanManageStock) yield return new ItemsView(api);
            if (api.CanManageStock) yield return new StockAdjustmentView(api);
            if (Is("preparer", "pharmacist", "owner") || api.CanManageStock) yield return new StockCountView(api);
            if (api.CanManageStock) yield return new GrnView(api);       // owner and chosen staff (owner's rule)
            if (api.CanManageStock) yield return new PurchaseOrderView(api);
            if (api.CanManageStock || Is("preparer")) yield return new ReorderView(api);      // no cost unless chosen
            if (api.CanManageStock) yield return new PriceUpdateView(api);
            if (Is("preparer", "owner")) yield return new SuppliersView(api);
            if (Is("preparer", "pharmacist", "owner")) yield return new ExpiryView(api);
            if (Is("pharmacist", "owner")) yield return new PrescriptionView(api);
            if (Is("preparer", "owner")) yield return new ChequesView(api);     // a preparer only marks not paid (OQ-151)
            yield return new AttendanceView(api);
            if (Is("owner")) yield return new TargetsView(api);
            if (Is("owner"))
            {
                yield return new ReportView(api);
                yield return new MedicineSalesView(api);
                yield return new UserView(api);
                yield return new SettingsView(api);
                yield return new MessagesView(api);
            }
        }

        /// <summary>Which heading a screen sits under in the side menu, and its icon.</summary>
        internal static (string Group, NavIcon Icon) Place(View view)
        {
            switch (view.Title)
            {
                case "Dashboard": return ("OVERVIEW", NavIcon.Dashboard);
                case "Slip": return ("SALES", NavIcon.Slip);
                case "Cashier": return ("SALES", NavIcon.Cashier);
                case "Dispense": return ("SALES", NavIcon.Dispense);
                case "Returns": return ("SALES", NavIcon.Returns);
                case "Bills": return ("SALES", NavIcon.Bills);
                case "Labels": return ("SALES", NavIcon.Labels);
                case "Customers": return ("SALES", NavIcon.Customers);
                case "Accounts": return ("SALES", NavIcon.Accounts);
                case "Items": return ("STOCK", NavIcon.Items);
                case "Goods received": return ("STOCK", NavIcon.Goods);
                case "Purchase orders": return ("STOCK", NavIcon.PurchaseOrders);
                case "Reorder": return ("STOCK", NavIcon.Reorder);
                case "Price update": return ("STOCK", NavIcon.PriceUpdate);
                case "Stock adjustment": return ("STOCK", NavIcon.StockAdjust);
                case "Suppliers": return ("STOCK", NavIcon.Suppliers);
                case "Stock count": return ("STOCK", NavIcon.StockCount);
                case "Expiring": return ("STOCK", NavIcon.Expiring);
                case "Prescriptions": return ("RECORDS", NavIcon.Prescriptions);
                case "Cheques and banking": return ("MONEY", NavIcon.Banknote);
                case "Claim bills": return ("SALES", NavIcon.Claims);
                case "Attendance": return ("STAFF", NavIcon.Attendance);
                case "Targets": return ("STAFF", NavIcon.Targets);
                case "Messages": return ("ADMIN", NavIcon.Messages);
                case "Reports": return ("ADMIN", NavIcon.Reports);
                case "Medicine sales": return ("ADMIN", NavIcon.MedicineSales);
                case "Users": return ("ADMIN", NavIcon.Users);
                default: return ("ADMIN", NavIcon.Settings);
            }
        }

        public MainForm(Api api)
        {
            _api = api;
            Text = $"Madara POS - {api.DisplayName} ({string.Join(", ", api.Roles)}) - {api.Station}";
            Icon = Brand.AppIcon;
            Font = Theme.Body;
            BackColor = Theme.Page;
            AutoScaleMode = AutoScaleMode.None;       // laid out in pixels, with pixel fonts (Theme.Px)
            ClientSize = new Size(1180, 680);     // room under the bar and heading for a whole screen (540) without scroll bars
            MinimumSize = new Size(1000, 560);        // fits 1366x768 even where Windows scales it by 125%
            StartPosition = FormStartPosition.CenterScreen;

            _menu = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoScroll = true, Padding = new Padding(4, 4, 0, 0) };
            var tips = new ToolTip();
            string group = null;
            foreach (var view in ViewsFor(api))
            {
                var place = Place(view);
                if (place.Group != group)
                {
                    var caption = new Label { Text = group = place.Group, Height = 20, Font = Theme.Small, ForeColor = Theme.Muted, TextAlign = ContentAlignment.BottomLeft, Margin = new Padding(0), Padding = new Padding(9, 0, 0, 2) };
                    _groups.Add(caption);
                    _menu.Controls.Add(caption);
                }
                var button = new FlatButton { Text = view.MenuText, Icon = place.Icon, Kind = ButtonKind.Navigation, MinimumSize = new Size(0, 30), Margin = new Padding(0, 0, 0, 2) };
                tips.SetToolTip(button, view.MenuText);
                button.Click += (s, e) => Open(view);
                _menu.Controls.Add(button);
                _pages.Add((view, button));
                view.Visible = false;
                _sheet.Controls.Add(view);
                view.Status += ShowStatus;
                view.Navigate += (title, filter) =>
                {
                    var target = _pages.Select(p => p.View).FirstOrDefault(v => v.Title == title);
                    if (target == null) return;
                    if (filter != null) target.Choose(filter);
                    Open(target);
                };
                view.SessionExpired += () =>
                {
                    Ui.Error("Your session has ended. Please log in again.");
                    LogOut();
                };
            }
            _menu.Controls.Add(new Panel { Size = new Size(1, 8), Margin = new Padding(0) });       // the last entry scrolls fully into view
            _side = new Panel { Dock = DockStyle.Left, Width = 200, BackColor = Theme.Side };
            _side.Controls.Add(_menu);
            _menu.SizeChanged += (s, e) => SizeMenu();

            var strip = StatusBar();

            Controls.Add(_content);
            Controls.Add(_heading);
            Controls.Add(_side);
            Controls.Add(TopBar(tips));
            Controls.Add(strip);

            // a window too low or narrow for a screen scrolls it; only then, so that nothing else is hidden by it
            _content.Controls.Add(_sheet);
            _content.ClientSizeChanged += (s, e) => SizeSheet();
            SizeSheet();      // the docking above has already given it its size: at the default size no change event follows
            Application.AddMessageFilter(this);

            _tick.Tick += async (s, e) =>
            {
                ShowClock(DateTime.Now);
                if (_messageLeft > 0 && --_messageLeft == 0) ShowStatus("Ready");
                if (--_untilPing > 0 || _pinging) return;
                _pinging = true;
                bool ok = await _api.Ping();
                _pinging = false;
                if (IsDisposed) return;
                ShowConnection(ok);
                _untilPing = ok ? 10 : 5;       // reconnect within 5 s (US-13)
                if (ok && ++_ticks % 30 == 0) CheckBackup();
            };
            Action shiftChanged = () => _ = RefreshShift();
            _api.ShiftChanged += shiftChanged;
            Shown += async (s, e) =>
            {
                _tick.Start();
                SizeMenu();
                var start = StartPage(_api, _pages.Select(p => p.View).ToList());
                if (start != null) Open(start);
                CheckBackup();
                await LoadShopName();
            };
            Disposed += (s, e) => Application.RemoveMessageFilter(this);
            FormClosed += (s, e) => { Application.RemoveMessageFilter(this); _api.ShiftChanged -= shiftChanged; _tick.Dispose(); tips.Dispose(); _tray?.Dispose(); };
        }

        private StatusStrip StatusBar()
        {
            var strip = new StatusStrip { BackColor = Theme.Card, SizingGrip = false, Font = Theme.Small, ShowItemToolTips = true };
            _status.TextAlign = ContentAlignment.MiddleLeft;
            Trim(Who, $"{_api.DisplayName} ({string.Join(", ", _api.Roles)})", WhoWidth);
            var version = typeof(MainForm).Assembly.GetName().Version;
            Version.Text = "v" + version.ToString(3);
            ShowClock(DateTime.Now);
            strip.Items.Add(_status);
            foreach (var item in new[] { ShopName, Who, ShiftState, Online, Clock, Version })
            {
                item.BorderSides = ToolStripStatusLabelBorderSides.Left;
                item.BorderStyle = Border3DStyle.Etched;
                if (item != Online) item.ForeColor = Theme.Muted;
                strip.Items.Add(item);
            }
            strip.SizeChanged += (s, e) => FitStatusBar();
            // "Reconnecting..." and an open shift are longer than what they replace
            Online.TextChanged += (s, e) => FitStatusBar();
            ShiftState.TextChanged += (s, e) => FitStatusBar();
            return strip;
        }

        internal void ShowStatus(string message)
        {
            _status.Text = _status.ToolTipText = message;
            _messageLeft = message == "Ready" ? 0 : MessageSeconds;
            FitStatusBar();
        }

        private const int ShopWidth = 200, WhoWidth = 190;

        /// <summary>A long name is cut short in the status bar; resting the pointer on it shows the whole.</summary>
        private static void Trim(ToolStripStatusLabel item, string text, int width)
        {
            string shown = text;
            for (int keep = text.Length - 1; keep > 0 && TextRenderer.MeasureText(shown, Theme.Small).Width > width; keep--)
                shown = text.Substring(0, keep).TrimEnd() + "...";
            item.ToolTipText = text.Replace("&&", "&");
            item.Text = shown;
        }

        /// <summary>
        /// The message (an invoice number, the change to give) comes first: where it would be cut off, the signed-in
        /// name and the shop name, both also shown at the top of the window, make way for it.
        /// </summary>
        private void FitStatusBar()
        {
            var strip = _status.Owner;
            if (strip == null) return;
            ShopName.Available = Who.Available = true;
            int need = TextRenderer.MeasureText(_status.Text, strip.Font).Width + 8;
            foreach (var item in new[] { Who, ShopName })
            {
                int taken = strip.Items.Cast<ToolStripItem>().Where(i => i != _status && i.Available)
                    .Sum(i => i.GetPreferredSize(Size.Empty).Width + i.Margin.Horizontal);
                if (need > strip.DisplayRectangle.Width - taken) item.Available = false;
            }
        }

        internal string StatusText => _status.Text;

        internal void ShowClock(DateTime now)
        {
            string text = now.ToString("ddd d MMM yyyy  HH:mm", CultureInfo.InvariantCulture);
            if (Clock.Text != text) Clock.Text = text;
        }

        internal void ShowConnection(bool ok)
        {
            Online.Text = ok ? "Connected" : "Reconnecting...";
            Online.ForeColor = ok ? Theme.Good : Theme.Danger;
        }

        private async Task LoadShopName()
        {
            try
            {
                var shop = await _api.Get<ShopDto>("shop");
                if (!IsDisposed) { Trim(ShopName, (shop?.Name ?? "").Replace("&", "&&"), ShopWidth); FitStatusBar(); }
            }
            catch (ApiException) { }        // shown by the connection indicator
        }

        /// <summary>
        /// The signed-in person's own shift. Asked when a screen is opened and after this PC changes a shift or a bill,
        /// never on the timer, so an unattended counter does not keep its sign-in alive.
        /// </summary>
        internal async Task RefreshShift()
        {
            try
            {
                var shift = await _api.Get<JObject>("shifts/current");
                if (IsDisposed) return;
                if ((int?)shift["id"] == null) { ShiftState.Text = "No shift"; return; }
                string opened = Fmt.Time((string)shift["opened_at"]);      // yyyy-MM-dd HH:mm, local
                int orders = (int)shift["bills_count"];
                ShiftState.Text = $"Shift open since {(opened.Length == 16 ? opened.Substring(11) : opened)} - {orders} order{(orders == 1 ? "" : "s")}";
            }
            catch (ApiException) { }        // shown by the connection indicator
        }

        /// <summary>Menu button and brand on the left; full screen, who is signed in and Log out on the right.</summary>
        private Panel TopBar(ToolTip tips)
        {
            var bar = new Panel { Dock = DockStyle.Top, Height = 56, BackColor = Theme.Card, Padding = new Padding(0, 0, 0, 1) };
            bar.Paint += (s, e) =>
            {
                using (var pen = new Pen(Theme.Line)) e.Graphics.DrawLine(pen, 0, bar.Height - 1, bar.Width, bar.Height - 1);
            };

            var mark = new PictureBox { Size = new Size(42, 42), Image = Brand.Rounded(42), Margin = new Padding(0, -3, 10, 0), AccessibleName = "Madara Pharmacy logo" };
            var menuButton = new FlatButton { Kind = ButtonKind.IconOnly, Icon = NavIcon.Menu, Size = new Size(36, 36), Margin = new Padding(0, 0, 12, 0), AccessibleName = "Show or fold the menu" };
            menuButton.Click += (s, e) => ToggleMenu();
            tips.SetToolTip(menuButton, menuButton.AccessibleName);
            var left = new FlowLayoutPanel { Dock = DockStyle.Left, Width = 320, WrapContents = false, Padding = new Padding(11, 9, 0, 0) };
            left.Controls.Add(menuButton);      // far left, above the menu it folds
            left.Controls.Add(mark);
            left.Controls.Add(new Label { Text = "Madara Pharmacy", AutoSize = true, Font = Theme.Heading, Margin = new Padding(0, 5, 0, 0) });

            var logout = new LinkLabel { Text = "Log out", AutoSize = true, LinkColor = Theme.AccentDark, ActiveLinkColor = Theme.Accent, LinkBehavior = LinkBehavior.HoverUnderline, Font = Theme.Strong, Margin = new Padding(14, 9, 0, 0) };
            logout.LinkClicked += async (s, e) => { await _api.Logout(); LogOut(); };
            var who = new Label { Text = _api.DisplayName + "\n" + string.Join(", ", _api.Roles) + "  -  " + _api.Station, AutoSize = true, ForeColor = Theme.Muted, Font = Theme.Small, TextAlign = ContentAlignment.MiddleRight, Margin = new Padding(14, 2, 0, 0), UseMnemonic = false };
            var full = new FlatButton { Kind = ButtonKind.IconOnly, Icon = NavIcon.FullScreen, Size = new Size(36, 36), Margin = new Padding(0), AccessibleName = "Full screen" };
            full.Click += (s, e) => ToggleFullScreen();
            tips.SetToolTip(full, full.AccessibleName);
            var right = new FlowLayoutPanel { Dock = DockStyle.Right, AutoSize = true, FlowDirection = FlowDirection.RightToLeft, WrapContents = false, Padding = new Padding(0, 9, 18, 0) };
            right.Controls.Add(logout);
            right.Controls.Add(who);
            right.Controls.Add(full);
            full.Margin = new Padding(14, 0, 0, 0);

            bar.Controls.Add(left);
            bar.Controls.Add(right);
            return bar;
        }

        /// <summary>
        /// Rows are 38 px, shorter when the window is too low to show them all. The owner's entries do not fit 768 even
        /// then, so the menu scrolls; the width leaves room for its scrollbar.
        /// </summary>
        private void SizeMenu()
        {
            if (_pages.Count == 0) return;
            bool folded = _side.Width < 100;
            int width = _side.Width - _menu.Padding.Horizontal - SystemInformation.VerticalScrollBarWidth - 1;
            int room = _menu.Height - _menu.Padding.Vertical - _groups.Count * 20;
            int height = Math.Max(30, Math.Min(38, room / _pages.Count - 2));
            _menu.SuspendLayout();
            foreach (var caption in _groups) { caption.Width = width; caption.ForeColor = folded ? Theme.Side : Theme.Muted; }
            foreach (var page in _pages) page.Button.Size = new Size(width, height);
            _menu.ResumeLayout();
            var current = _pages.FirstOrDefault(p => p.Button.Current).Button;
            if (current != null) Reveal(current);
        }

        /// <summary>Scrolls the menu no further than it takes to show the entry.</summary>
        private void Reveal(Control entry)
        {
            int by = entry.Top < 0 ? entry.Top : Math.Max(0, entry.Bottom - _menu.ClientSize.Height);
            if (by != 0) _menu.AutoScrollPosition = new Point(0, by - _menu.AutoScrollPosition.Y);
        }

        private void SizeSheet()
        {
            // about 524 is left of a maximised window on a 1280x720 screen, 508 at 125% scaling with its taller title bar and taskbar
            const int width = 760, height = 500;
            // decided from the whole area, so that the scrollbars this brings cannot change the decision
            bool low = _content.Height < height, narrow = _content.Width < width;
            _content.AutoScroll = low || narrow;
            // a scrollbar one way takes room the other way, which must not bring the second one
            int wide = Math.Max(width, _content.Width - (low ? SystemInformation.VerticalScrollBarWidth : 0));
            int high = Math.Max(height, _content.Height - (narrow ? SystemInformation.HorizontalScrollBarHeight : 0));
            _sheet.Bounds = new Rectangle(_content.AutoScrollPosition, _content.AutoScroll ? new Size(wide, high) : _content.Size);
        }

        private void ToggleMenu()
        {
            _side.Width = _side.Width < 100 ? 200 : 58;
            SizeMenu();
        }

        private void ToggleFullScreen()
        {
            if (FormBorderStyle == FormBorderStyle.None)
            {
                FormBorderStyle = FormBorderStyle.Sizable;
                WindowState = _before;
            }
            else
            {
                _before = WindowState;
                FormBorderStyle = FormBorderStyle.None;
                WindowState = FormWindowState.Normal;       // a maximised window must be restored first to cover the taskbar
                WindowState = FormWindowState.Maximized;
            }
        }

        private void Open(View view)
        {
            _current = view;
            ShowStatus("Ready");        // what the last screen said does not belong to this one
            foreach (var page in _pages)
            {
                page.Button.Current = page.View == view;
                page.View.Visible = page.View == view;
            }
            _heading.Text = view.MenuText;
            view.Activated();
            // focus left on another menu entry (hiding a screen puts it on the first) would scroll the menu back to it
            var entry = _pages.First(p => p.View == view).Button;
            if (_menu.Contains(ActiveControl)) ActiveControl = entry;
            Reveal(entry);
            _ = CheckSession();
        }

        /// <summary>Asked on each change of screen, between two pieces of work, so nothing being saved is cut off.</summary>
        private async Task CheckSession()
        {
            await RefreshShift();
            if (IsDisposed || LoggedOut || !_api.PermissionsChanged) return;
            Ui.Error("The owner changed what you can do. Please log in again.");
            LogOut();
        }

        private void LogOut()
        {
            LoggedOut = true;
            Close();
        }

        /// <summary>A failed backup raises a tray alert on the main PC (US-14).</summary>
        private async void CheckBackup()
        {
            if (!_api.BaseAddress.IsLoopback) return;
            try
            {
                var status = await _api.Get<JObject>("backup/status");
                bool failed = (string)status?["state"] == "failed";
                if (failed && !_backupAlerted)
                {
                    _tray = _tray ?? new NotifyIcon { Icon = SystemIcons.Warning, Text = "Madara POS" };
                    _tray.Visible = true;
                    _tray.ShowBalloonTip(15000, "Backup failed", "The last backup did not complete. Tell the owner.", ToolTipIcon.Warning);
                }
                else if (!failed && _tray != null) _tray.Visible = false;
                _backupAlerted = failed;
            }
            catch (ApiException) { }        // shown by the offline indicator
        }

        /// <summary>
        /// The mouse wheel scrolls the menu under the pointer. Windows 8.1 sends it to the box with the cursor instead,
        /// which must stay where it is for the scanner.
        /// </summary>
        bool IMessageFilter.PreFilterMessage(ref Message m)
        {
            const int MouseWheel = 0x20A;
            if (m.Msg != MouseWheel || ActiveForm != this || !_side.ClientRectangle.Contains(_side.PointToClient(MousePosition))) return false;
            ScrollMenu((short)((long)m.WParam >> 16));
            return true;
        }

        internal void ScrollMenu(int wheel)
            => _menu.AutoScrollPosition = new Point(0, Math.Max(0, -_menu.AutoScrollPosition.Y - wheel * 96 / 120));

        /// <summary>The F-key in a button's badge presses it, where the screen has no handling of its own for that key.</summary>
        private static bool Press(Control root, string key)
        {
            foreach (Control c in root.Controls)
            {
                if (c is FlatButton b && b.Key == key && b.CanSelect) { b.PerformClick(); return true; }
                if (Press(c, key)) return true;
            }
            return false;
        }

        /// <summary>
        /// Puts the open screen's Tab order into reading order. Done as Tab is pressed, because lists and rows of
        /// buttons move when a screen's records arrive or the window is resized.
        /// </summary>
        internal void OrderTabs()
        {
            if (_current != null) Tabbing.ByPosition(_current);
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if ((keyData & Keys.KeyCode) == Keys.Tab) OrderTabs();
            if (_current != null && _current.HandleKey(keyData)) return true;
            if (_current != null && keyData >= Keys.F1 && keyData <= Keys.F12 && Press(_current, keyData.ToString())) return true;
            return base.ProcessCmdKey(ref msg, keyData);
        }
    }
}
