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
            Font = Theme.Body;
            BackColor = Theme.Card;
            ForeColor = Theme.Ink;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            ClientSize = new Size(700, 480);

            var brand = new Panel { Dock = DockStyle.Left, Width = 290, BackColor = Theme.Side };
            brand.Controls.Add(new Label { Text = "Madara\nPharmacy", Location = new Point(34, 140), AutoSize = true, ForeColor = Color.White, Font = Theme.Figure });
            brand.Controls.Add(new Label { Text = "Point of sale", Location = new Point(38, 250), AutoSize = true, ForeColor = Theme.SideText, Font = Theme.Body });

            var form = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, Padding = new Padding(52, 26, 0, 0) };
            form.Controls.Add(new Label { Text = "Sign in", AutoSize = true, Font = Theme.Heading, Margin = new Padding(0, 0, 0, 8) });
            TextBox Add(string label, string value)
            {
                var box = new TextBox { Width = 300, Text = value, Font = new Font("Segoe UI", 11.5f), BorderStyle = BorderStyle.FixedSingle, Margin = new Padding(0, 2, 0, 8) };
                form.Controls.Add(new Label { Text = label, AutoSize = true, ForeColor = Theme.Muted, Font = Theme.Small, Margin = new Padding(0) });
                form.Controls.Add(box);
                return box;
            }
            _user = Add("Username", "");
            _pin = Add("PIN", "");
            _pin.UseSystemPasswordChar = true;
            _pin.MaxLength = 6;

            _ok = new FlatButton { Text = "Log in", Width = 300, Height = 44, Kind = ButtonKind.Primary, Margin = new Padding(0, 6, 0, 6) };
            _ok.Click += async (s, e) => await Login();
            form.Controls.Add(_ok);
            _status = new Label { AutoSize = true, ForeColor = Theme.Danger, MaximumSize = new Size(300, 0), MinimumSize = new Size(300, 22), Margin = new Padding(0) };
            form.Controls.Add(_status);
            // set once per PC, so they sit below the everyday fields
            _url = Add("Service URL", config.ServerUrl);
            _station = Add("Station", config.Station);
            Controls.Add(form);
            Controls.Add(brand);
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
