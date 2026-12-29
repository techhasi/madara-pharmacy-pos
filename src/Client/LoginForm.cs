using System;
using System.Drawing;
using System.Windows.Forms;

namespace Madara.Client
{
    public class LoginForm : Form
    {
        private TextBox    _txtUser, _txtPin, _txtStation, _txtHost;
        private Button     _btnLogin;
        private Label      _lblStatus;

        public LoginForm()
        {
            Text            = "Madara POS — Login";
            ClientSize      = new Size(360, 300);
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox     = false;
            StartPosition   = FormStartPosition.CenterScreen;

            var title = new Label { Text = "Madara Pharmacy POS", Font = new Font("Segoe UI", 14, FontStyle.Bold),
                Location = new Point(20, 20), AutoSize = true };

            int y = 70;
            _txtHost    = AddField("Service URL:", "http://127.0.0.1:5100", ref y);
            _txtStation = AddField("Station:",     Environment.MachineName,  ref y);
            _txtUser    = AddField("Username:",    "",                        ref y);
            _txtPin     = AddField("PIN:",         "",                        ref y);
            _txtPin.UseSystemPasswordChar = true;
            _txtPin.MaxLength = 6;

            _btnLogin = new Button { Text = "Log In [Enter]", Location = new Point(20, y), Size = new Size(320, 36),
                Font = new Font("Segoe UI", 10), BackColor = Color.SteelBlue, ForeColor = Color.White };
            _btnLogin.Click += BtnLogin_Click;
            y += 44;

            _lblStatus = new Label { Location = new Point(20, y), Size = new Size(320, 40),
                ForeColor = Color.Red, Font = new Font("Segoe UI", 9) };

            Controls.AddRange(new Control[] { title, _btnLogin, _lblStatus });
            AcceptButton = _btnLogin;

            ApiClient.Init(_txtHost.Text.Trim());
        }

        private TextBox AddField(string label, string value, ref int y)
        {
            var lbl = new Label { Text = label, Location = new Point(20, y), AutoSize = true };
            var txt = new TextBox { Location = new Point(130, y - 2), Size = new Size(210, 22), Text = value };
            Controls.AddRange(new Control[] { lbl, txt });
            y += 28;
            return txt;
        }

        private async void BtnLogin_Click(object sender, EventArgs e)
        {
            _btnLogin.Enabled = false;
            _lblStatus.Text   = "Connecting…";

            ApiClient.Init(_txtHost.Text.Trim());

            try
            {
                var result = await ApiClient.PostAsync("auth/login", new {
                    username = _txtUser.Text.Trim(),
                    pin      = _txtPin.Text,
                    station  = _txtStation.Text.Trim()
                });

                string token       = result["token"]?.ToString();
                var    user        = result["user"];
                string role        = user?["role"]?.ToString();
                string displayName = user?["display_name"]?.ToString();
                int    userId      = user?["id"]?.ToObject<int>() ?? 0;

                ApiClient.SetToken(token, role, displayName, userId);

                Form next;
                switch (role)
                {
                    case "cashier":    next = new CashierForm();    break;
                    case "pharmacist": next = new PharmacistForm(); break;
                    default:           next = new WorkerForm();     break;   // assistant, preparer, owner
                }
                next.Show();
                Hide();
                next.FormClosed += (s, ev) => { Close(); };
            }
            catch (ApiException ax)
            {
                _lblStatus.Text = ax.StatusCode == 401 ? "Wrong username or PIN."
                                : ax.StatusCode == 403 ? "Account locked or inactive."
                                : $"Error {ax.StatusCode}";
            }
            catch (Exception ex)
            {
                _lblStatus.Text = "Cannot reach service: " + ex.Message;
            }
            finally
            {
                _btnLogin.Enabled = true;
                _txtPin.Clear();
            }
        }
    }
}
