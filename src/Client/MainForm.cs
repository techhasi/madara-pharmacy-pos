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
    public class MainForm : Form
    {
        private readonly Api _api;
        private readonly Panel _content = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Page };
        private readonly Label _heading = new Label { Dock = DockStyle.Top, Height = 46, Font = Theme.PageTitle, TextAlign = ContentAlignment.BottomLeft, Padding = new Padding(16, 0, 0, 2) };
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

        public bool LoggedOut { get; private set; }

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
            if (Is("owner")) yield return new ChequesView(api);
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
            ClientSize = new Size(1180, 660);
            MinimumSize = new Size(1000, 640);
            StartPosition = FormStartPosition.CenterScreen;

            _menu = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoScroll = true, Padding = new Padding(10, 4, 0, 0) };
            var tips = new ToolTip();
            string group = null;
            foreach (var view in ViewsFor(api))
            {
                var place = Place(view);
                if (place.Group != group)
                {
                    var caption = new Label { Text = group = place.Group, Height = 20, Font = new Font("Segoe UI", 7.5f), ForeColor = Color.FromArgb(146, 156, 170), TextAlign = ContentAlignment.BottomLeft, Margin = new Padding(0), Padding = new Padding(9, 0, 0, 2) };
                    _groups.Add(caption);
                    _menu.Controls.Add(caption);
                }
                var button = new FlatButton { Text = view.MenuText, Icon = place.Icon, Kind = ButtonKind.Navigation, MinimumSize = new Size(0, 30), Margin = new Padding(0, 0, 0, 2) };
                tips.SetToolTip(button, view.MenuText);
                button.Click += (s, e) => Open(view);
                _menu.Controls.Add(button);
                _pages.Add((view, button));
                view.Visible = false;
                _content.Controls.Add(view);
                view.Status += m => _status.Text = _status.ToolTipText = m;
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
            _side = new Panel { Dock = DockStyle.Left, Width = 200, BackColor = Theme.Side };
            _side.Controls.Add(_menu);
            _menu.SizeChanged += (s, e) => SizeMenu();

            var strip = StatusBar();

            Controls.Add(_content);
            Controls.Add(_heading);
            Controls.Add(_side);
            Controls.Add(TopBar(tips));
            Controls.Add(strip);

            _tick.Tick += async (s, e) =>
            {
                ShowClock(DateTime.Now);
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
                if (_pages.Count > 0) Open(_pages[0].View);
                CheckBackup();
                await LoadShopName();
            };
            FormClosed += (s, e) => { _api.ShiftChanged -= shiftChanged; _tick.Dispose(); tips.Dispose(); _tray?.Dispose(); };
        }

        private StatusStrip StatusBar()
        {
            var strip = new StatusStrip { BackColor = Theme.Card, SizingGrip = false, Font = Theme.Small, ShowItemToolTips = true };
            _status.TextAlign = ContentAlignment.MiddleLeft;
            Who.Text = $"{_api.DisplayName} ({string.Join(", ", _api.Roles)})";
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
            return strip;
        }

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
                if (!IsDisposed) ShopName.Text = (shop?.Name ?? "").Replace("&", "&&");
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

        /// <summary>Brand and menu button on the left; full screen, who is signed in and Log out on the right.</summary>
        private Panel TopBar(ToolTip tips)
        {
            var bar = new Panel { Dock = DockStyle.Top, Height = 56, BackColor = Theme.Card, Padding = new Padding(0, 0, 0, 1) };
            bar.Paint += (s, e) =>
            {
                using (var pen = new Pen(Theme.Line)) e.Graphics.DrawLine(pen, 0, bar.Height - 1, bar.Width, bar.Height - 1);
            };

            var mark = new PictureBox { Size = new Size(42, 42), Image = Brand.Rounded(42), Margin = new Padding(0, -3, 10, 0), AccessibleName = "Madara Pharmacy logo" };
            var menuButton = new FlatButton { Kind = ButtonKind.IconOnly, Icon = NavIcon.Menu, Size = new Size(36, 36), Margin = new Padding(14, 0, 0, 0), AccessibleName = "Show or fold the menu" };
            menuButton.Click += (s, e) => ToggleMenu();
            tips.SetToolTip(menuButton, menuButton.AccessibleName);
            var left = new FlowLayoutPanel { Dock = DockStyle.Left, Width = 320, WrapContents = false, Padding = new Padding(16, 9, 0, 0) };
            left.Controls.Add(mark);
            left.Controls.Add(new Label { Text = "Madara Pharmacy", AutoSize = true, Font = Theme.Heading, Margin = new Padding(0, 5, 0, 0) });
            left.Controls.Add(menuButton);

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

        /// <summary>Rows are 38 px, shorter when the window is too low to show them all.</summary>
        private void SizeMenu()
        {
            if (_pages.Count == 0) return;
            bool folded = _side.Width < 100;
            int width = folded ? 38 : 180;
            int room = _menu.Height - _menu.Padding.Vertical - _groups.Count * 20;
            int height = Math.Max(30, Math.Min(38, room / _pages.Count - 2));
            _menu.SuspendLayout();
            foreach (var caption in _groups) { caption.Width = width; caption.ForeColor = folded ? Theme.Side : Color.FromArgb(146, 156, 170); }
            foreach (var page in _pages) page.Button.Size = new Size(width, height);
            _menu.ResumeLayout();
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
            foreach (var page in _pages) { page.Button.Current = page.View == view; page.View.Visible = page.View == view; }
            _heading.Text = view.MenuText;
            view.Activated();
            _ = RefreshShift();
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

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (_current != null && _current.HandleKey(keyData)) return true;
            return base.ProcessCmdKey(ref msg, keyData);
        }
    }
}
