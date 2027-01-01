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
            BackColor = Theme.Page;
            ForeColor = Theme.Ink;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            AutoScaleMode = AutoScaleMode.None;       // laid out in pixels, with pixel fonts (Theme.Px)
            ClientSize = new Size(460, 536);          // fits 1366x768 even where Windows scales it by 125%
            Icon = Brand.AppIcon;

            var logo = new PictureBox { Location = new Point(190, 8), Size = new Size(80, 80), Image = Brand.Rounded(80), AccessibleName = "Madara Pharmacy logo" };
            var card = new CardPanel { Location = new Point(40, 96), Size = new Size(380, 432) };
            var form = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, Padding = new Padding(20, 10, 0, 0) };

            form.Controls.Add(new Label { Text = "Madara Pharmacy", AutoSize = true, Font = Theme.PageTitle, Margin = new Padding(0) });
            form.Controls.Add(new Label { Text = "Sign in to the point of sale", AutoSize = true, ForeColor = Theme.Muted, Margin = new Padding(4, 0, 0, 10) });

            TextBox Add(string label, string value)
            {
                var box = new TextBox { Text = value, Font = Theme.Input };
                form.Controls.Add(Make.Field(label, box, 320));
                return box;
            }
            _user = Add("Username", "");
            _pin = Add("PIN", "");
            _pin.UseSystemPasswordChar = true;
            _pin.MaxLength = 6;

            _ok = new FlatButton { Text = "Log in", Width = 320, Height = 44, Kind = ButtonKind.Primary, Margin = new Padding(4, 6, 0, 2) };
            _ok.Click += async (s, e) => await Login();
            form.Controls.Add(_ok);
            _status = new Label { AutoSize = true, ForeColor = Theme.Danger, MaximumSize = new Size(320, 0), MinimumSize = new Size(320, 22), Margin = new Padding(4, 0, 0, 0) };
            form.Controls.Add(_status);
            // set once per PC, so they sit below the everyday fields
            _url = Add("Service URL", config.ServerUrl);
            _station = Add("Station", config.Station);
            card.Controls.Add(form);
            Controls.Add(card);
            Controls.Add(logo);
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
                // "bad credentials" is the plain refusal; anything else the service says warns of the lock
                _status.Text = ex.Status == 401 && ex.Message == "bad credentials" ? "Wrong username or PIN."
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
