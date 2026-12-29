using System;
using System.Drawing;
using System.Windows.Forms;

namespace Madara.Client
{
    public class LoginForm : Form
    {
        private readonly ClientConfig _config;
        private readonly TextBox _url, _station, _user, _pin;
        private readonly Button _ok;
        private readonly Label _status;

        public LoginForm(ClientConfig config)
        {
            _config = config;
            Text = "Madara POS - Log in";
            Font = new Font("Segoe UI", 10);
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            ClientSize = new Size(380, 280);

            var table = new TableLayoutPanel { ColumnCount = 2, Dock = DockStyle.Fill, Padding = new Padding(16) };
            TextBox Add(string label, string value)
            {
                var box = new TextBox { Width = 230, Text = value };
                table.Controls.Add(new Label { Text = label, AutoSize = true, Anchor = AnchorStyles.Left });
                table.Controls.Add(box);
                return box;
            }
            _url = Add("Service URL", config.ServerUrl);
            _station = Add("Station", config.Station);
            _user = Add("Username", "");
            _pin = Add("PIN", "");
            _pin.UseSystemPasswordChar = true;
            _pin.MaxLength = 6;

            _ok = new Button { Text = "Log in", Width = 230, Height = 34 };
            _ok.Click += async (s, e) => await Login();
            table.Controls.Add(new Label());
            table.Controls.Add(_ok);
            _status = new Label { AutoSize = true, ForeColor = Color.Firebrick, MaximumSize = new Size(340, 0) };
            table.Controls.Add(_status);
            table.SetColumnSpan(_status, 2);
            Controls.Add(table);
            AcceptButton = _ok;
            Shown += (s, e) => _user.Focus();
        }

        private async System.Threading.Tasks.Task Login()
        {
            if (!Uri.TryCreate(_url.Text.Trim(), UriKind.Absolute, out var url) || (url.Scheme != "http" && url.Scheme != "https"))
            {
                _status.Text = "The service URL must look like http://main-pc:5100";
                return;
            }
            if (_station.Text.Trim().Length == 0 || _user.Text.Trim().Length == 0 || _pin.Text.Length == 0)
            {
                _status.Text = "Enter station, username and PIN.";
                return;
            }

            _ok.Enabled = false;
            _status.Text = "Connecting...";
            var api = new Api(_url.Text.Trim(), _station.Text.Trim());
            try
            {
                await api.Login(_user.Text.Trim(), _pin.Text);
                _config.ServerUrl = _url.Text.Trim();
                _config.Station = _station.Text.Trim();
                _config.Save();

                _status.Text = "";
                var main = new MainForm(api);
                main.FormClosed += (s, e) =>
                {
                    api.Dispose();
                    if (main.LoggedOut) { _user.Clear(); Show(); _user.Focus(); }
                    else Close();
                };
                main.Show();
                Hide();
            }
            catch (ApiException ex)
            {
                api.Dispose();
                _status.Text = ex.Code == "locked" ? "Too many wrong PINs. The account is locked for 15 minutes."
                             : ex.Status == 401 ? "Wrong username or PIN."
                             : ex.Message;
            }
            finally
            {
                _ok.Enabled = true;
                _pin.Clear();
            }
        }
    }
}
