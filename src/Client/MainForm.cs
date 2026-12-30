using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using Madara.Client.Views;
using Newtonsoft.Json.Linq;

namespace Madara.Client
{
    /// <summary>One window for every role; the tabs are what the role may do.</summary>
    public class MainForm : Form
    {
        private readonly Api _api;
        private readonly Panel _content = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Page };
        private readonly Label _heading = new Label { Dock = DockStyle.Top, Height = 52, Font = Theme.Heading, TextAlign = ContentAlignment.BottomLeft, Padding = new Padding(16, 0, 0, 4) };
        private readonly List<(View View, FlatButton Button)> _pages = new List<(View, FlatButton)>();
        private View _current;
        private readonly ToolStripStatusLabel _status = new ToolStripStatusLabel("Ready") { Spring = true, TextAlign = ContentAlignment.MiddleLeft };
        private readonly ToolStripStatusLabel _online = new ToolStripStatusLabel("Online") { ForeColor = Theme.Good };
        private readonly Timer _health = new Timer { Interval = 10000 };
        private NotifyIcon _tray;
        private bool _backupAlerted;
        private int _ticks;

        public bool LoggedOut { get; private set; }

        internal static IEnumerable<View> ViewsFor(Api api)
        {
            string role = api.Role;
            bool Is(params string[] roles) => roles.Contains(role);
            if (Is("owner")) yield return new DashboardView(api);
            if (Is("assistant", "preparer", "cashier")) yield return new SlipView(api);
            if (Is("cashier", "owner")) yield return new CashierView(api);
            if (Is("pharmacist", "owner")) yield return new DispenseView(api);
            if (Is("assistant", "cashier", "owner")) yield return new CreditNoteView(api);
            if (Is("cashier", "pharmacist", "owner")) yield return new BillsView(api);
            if (Is("preparer", "pharmacist", "owner")) yield return new ItemsView(api);
            if (Is("preparer", "owner")) yield return new GrnView(api);
            if (Is("preparer", "pharmacist", "owner")) yield return new ExpiryView(api);
            if (Is("assistant", "preparer", "pharmacist", "owner")) yield return new PrescriptionView(api);
            if (Is("owner"))
            {
                yield return new ReportView(api);
                yield return new UserView(api);
                yield return new SettingsView(api);
            }
        }

        /// <summary>Which heading a screen sits under in the side menu, and its icon.</summary>
        private static (string Group, NavIcon Icon) Place(View view)
        {
            switch (view.Title)
            {
                case "Dashboard": return ("OVERVIEW", NavIcon.Dashboard);
                case "Slip": return ("SALES", NavIcon.Slip);
                case "Cashier": return ("SALES", NavIcon.Cashier);
                case "Dispense": return ("SALES", NavIcon.Dispense);
                case "Returns": return ("SALES", NavIcon.Returns);
                case "Bills": return ("SALES", NavIcon.Bills);
                case "Items": return ("STOCK", NavIcon.Items);
                case "Goods received": return ("STOCK", NavIcon.Goods);
                case "Expiring": return ("STOCK", NavIcon.Expiring);
                case "Prescriptions": return ("RECORDS", NavIcon.Prescriptions);
                case "Reports": return ("ADMIN", NavIcon.Reports);
                case "Users": return ("ADMIN", NavIcon.Users);
                default: return ("ADMIN", NavIcon.Settings);
            }
        }

        public MainForm(Api api)
        {
            _api = api;
            Text = $"Madara POS - {api.DisplayName} ({api.Role}) - {api.Station}";
            Font = Theme.Body;
            BackColor = Theme.Page;
            ClientSize = new Size(1180, 660);
            MinimumSize = new Size(1000, 640);
            StartPosition = FormStartPosition.CenterScreen;

            var menu = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoScroll = true, Padding = new Padding(10, 0, 0, 0) };
            string group = null;
            foreach (var view in ViewsFor(api))
            {
                var place = Place(view);
                if (place.Group != group)
                    menu.Controls.Add(new Label { Text = group = place.Group, Width = 180, Height = 19, Font = new Font("Segoe UI", 7.5f, FontStyle.Bold), ForeColor = Color.FromArgb(122, 154, 158), TextAlign = ContentAlignment.BottomLeft, Margin = new Padding(0), Padding = new Padding(8, 0, 0, 1) });
                var button = new FlatButton { Text = view.MenuText, Icon = place.Icon, Kind = ButtonKind.Navigation, Width = 180, MinimumSize = new Size(0, 30), Height = 30, Margin = new Padding(0, 1, 0, 1) };
                button.Click += (s, e) => Open(view);
                menu.Controls.Add(button);
                _pages.Add((view, button));
                view.Visible = false;
                _content.Controls.Add(view);
                view.Status += m => _status.Text = m;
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
            var side = new Panel { Dock = DockStyle.Left, Width = 200, BackColor = Theme.Side };
            var brand = new Label { Text = "Madara\nPharmacy", Dock = DockStyle.Top, Height = 62, ForeColor = Color.White, Font = Theme.Heading, TextAlign = ContentAlignment.MiddleLeft, Padding = new Padding(22, 0, 0, 0) };
            var who = new Label { Text = api.DisplayName + "\n" + api.Role + "  -  " + api.Station, Dock = DockStyle.Bottom, Height = 58, ForeColor = Theme.SideText, Font = Theme.Small, TextAlign = ContentAlignment.MiddleLeft, Padding = new Padding(22, 0, 0, 0) };
            side.Controls.Add(menu);
            side.Controls.Add(brand);
            side.Controls.Add(who);

            var strip = new StatusStrip { BackColor = Theme.Card, SizingGrip = false };
            strip.Items.Add(_status);
            strip.Items.Add(_online);
            var logout = new ToolStripStatusLabel("Log out") { IsLink = true };
            logout.Click += async (s, e) => { await _api.Logout(); LogOut(); };
            strip.Items.Add(logout);

            Controls.Add(_content);
            Controls.Add(_heading);
            Controls.Add(side);
            Controls.Add(strip);

            _health.Tick += async (s, e) =>
            {
                bool ok = await _api.Ping();
                _online.Text = ok ? "Online" : "SERVICE OFFLINE";
                _online.ForeColor = ok ? Theme.Good : Color.Red;
                _health.Interval = ok ? 10000 : 5000;      // reconnect within 5 s (US-13)
                if (ok && ++_ticks % 30 == 0) CheckBackup();
            };
            Shown += (s, e) => { _health.Start(); if (_pages.Count > 0) Open(_pages[0].View); CheckBackup(); };
            FormClosed += (s, e) => { _health.Dispose(); _tray?.Dispose(); };
        }

        private void Open(View view)
        {
            _current = view;
            foreach (var page in _pages) { page.Button.Current = page.View == view; page.View.Visible = page.View == view; }
            _heading.Text = view.MenuText;
            view.Activated();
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
