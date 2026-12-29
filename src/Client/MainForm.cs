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
        private readonly TabControl _tabs = new TabControl { Dock = DockStyle.Fill };
        private readonly ToolStripStatusLabel _status = new ToolStripStatusLabel("Ready") { Spring = true, TextAlign = ContentAlignment.MiddleLeft };
        private readonly ToolStripStatusLabel _online = new ToolStripStatusLabel("Online") { ForeColor = Color.DarkGreen };
        private readonly Timer _health = new Timer { Interval = 10000 };
        private NotifyIcon _tray;
        private bool _backupAlerted;
        private int _ticks;

        public bool LoggedOut { get; private set; }

        internal static IEnumerable<View> ViewsFor(Api api)
        {
            string role = api.Role;
            bool Is(params string[] roles) => roles.Contains(role);
            if (Is("assistant", "preparer", "cashier")) yield return new SlipView(api);
            if (Is("cashier", "owner")) yield return new CashierView(api);
            if (Is("pharmacist", "owner")) yield return new DispenseView(api);
            if (Is("assistant", "cashier", "owner")) yield return new CreditNoteView(api);
            if (Is("assistant", "preparer", "pharmacist", "owner")) yield return new PrescriptionView(api);
            if (Is("preparer", "pharmacist", "owner")) yield return new ExpiryView(api);
            if (Is("preparer", "owner")) yield return new GrnView(api);
            if (Is("owner"))
            {
                yield return new ReportView(api);
                yield return new UserView(api);
                yield return new SettingsView(api);
            }
        }

        public MainForm(Api api)
        {
            _api = api;
            Text = $"Madara POS - {api.DisplayName} ({api.Role}) - {api.Station}";
            Font = new Font("Segoe UI", 9.5f);
            ClientSize = new Size(1000, 620);
            MinimumSize = new Size(820, 520);
            StartPosition = FormStartPosition.CenterScreen;

            foreach (var view in ViewsFor(api))
            {
                var page = new TabPage(view.Title) { UseVisualStyleBackColor = true };
                page.Controls.Add(view);
                _tabs.TabPages.Add(page);
                view.Status += m => _status.Text = m;
                view.SessionExpired += () =>
                {
                    Ui.Error("Your session has ended. Please log in again.");
                    LogOut();
                };
            }
            _tabs.SelectedIndexChanged += (s, e) => Current?.Activated();

            var strip = new StatusStrip();
            strip.Items.Add(_status);
            strip.Items.Add(_online);
            var logout = new ToolStripStatusLabel("Log out") { IsLink = true };
            logout.Click += async (s, e) => { await _api.Logout(); LogOut(); };
            strip.Items.Add(logout);

            Controls.Add(_tabs);
            Controls.Add(strip);

            _health.Tick += async (s, e) =>
            {
                bool ok = await _api.Ping();
                _online.Text = ok ? "Online" : "SERVICE OFFLINE";
                _online.ForeColor = ok ? Color.DarkGreen : Color.Red;
                _health.Interval = ok ? 10000 : 5000;      // reconnect within 5 s (US-13)
                if (ok && ++_ticks % 30 == 0) CheckBackup();
            };
            Shown += (s, e) => { _health.Start(); Current?.Activated(); CheckBackup(); };
            FormClosed += (s, e) => { _health.Dispose(); _tray?.Dispose(); };
        }

        private View Current => _tabs.SelectedTab?.Controls.OfType<View>().FirstOrDefault();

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
            if (Current != null && Current.HandleKey(keyData)) return true;
            return base.ProcessCmdKey(ref msg, keyData);
        }
    }
}
