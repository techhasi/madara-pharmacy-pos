using System.Threading.Tasks;
using System.Windows.Forms;
using Madara.Shared;

namespace Madara.Client.Views
{
    /// <summary>The "SMS (Bloomwire)" part of Settings (OQ-120). The saved API token is never shown.</summary>
    public partial class SettingsView
    {
        private const string SmsSection = "SMS (Bloomwire)";

        internal CheckBox SmsEnabled;
        internal TextBox SmsSender, SmsPromoSender, SmsToken, SmsTestPhone;
        internal Label SmsTokenState, SmsResult;
        internal Label SmsProblem, SmsHeld;
        private Control _smsHeldRow;
        private FlowLayoutPanel _smsPanel;
        private SmsSettingsDto _sms;

        private Panel SmsPanel()
        {
            SmsEnabled = new CheckBox { Text = "Send messages by SMS", AutoSize = true, Margin = new Padding(4) };
            SmsSender = Make.Box(200);
            SmsPromoSender = Make.Box(200);
            SmsSender.MaxLength = SmsPromoSender.MaxLength = 11;
            SmsToken = Make.Box(320);
            SmsToken.UseSystemPasswordChar = true;
            SmsTestPhone = Make.Box(160, () => Run(SendTestSms));
            SmsTokenState = new Label { AutoSize = true, Margin = new Padding(4, 0, 4, 8) };
            SmsResult = new Label { AutoSize = true, MaximumSize = new System.Drawing.Size(620, 0), Font = Theme.Strong, Margin = new Padding(4, 8, 4, 4) };

            _smsPanel = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoScroll = true, FlowDirection = FlowDirection.TopDown, WrapContents = false, Visible = false };
            SmsProblem = new Label { AutoSize = true, MaximumSize = new System.Drawing.Size(620, 0), ForeColor = Theme.Danger, Font = Theme.Strong, Margin = new Padding(4) };
            SmsHeld = new Label { AutoSize = true, Font = Theme.Strong, Margin = new Padding(4, 12, 8, 4) };
            _smsHeldRow = Make.Row(DockStyle.None, SmsHeld, Make.Button("Send them", () => Run(() => Held("send"))),
                Make.Button("Don't send", () => Run(() => Held("discard"))));
            _smsPanel.Controls.Add(SmsProblem);
            _smsPanel.Controls.Add(_smsHeldRow);
            _smsPanel.Controls.Add(SmsEnabled);
            _smsPanel.Controls.Add(Make.Row(DockStyle.None, Make.Field("Sender ID (letters and numbers)", SmsSender, 220),
                Make.Field("Sender ID for offers (blank = no offers)", SmsPromoSender, 240)));
            _smsPanel.Controls.Add(Make.Field("API token (blank keeps the saved one)", SmsToken, 320));
            _smsPanel.Controls.Add(SmsTokenState);
            _smsPanel.Controls.Add(Make.Button("Test connection", () => Run(TestSms)));
            _smsPanel.Controls.Add(Make.Row(DockStyle.None, Make.Field("Mobile for a test SMS", SmsTestPhone, 180),
                Make.Button("Send test SMS", () => Run(SendTestSms))));
            _smsPanel.Controls.Add(SmsResult);
            return _smsPanel;
        }

        private bool SmsChanged => _sms != null && (SmsEnabled.Checked != _sms.Enabled || SmsSender.Text.Trim() != _sms.SenderId
            || SmsPromoSender.Text.Trim() != _sms.PromoSenderId || SmsToken.Text.Trim() != "");

        private async Task LoadSms() => ShowSms(await Api.Get<SmsSettingsDto>("sms"));

        private void ShowSms(SmsSettingsDto sms)
        {
            _sms = sms;
            SmsEnabled.Checked = sms.Enabled;
            SmsSender.Text = sms.SenderId;
            SmsPromoSender.Text = sms.PromoSenderId;
            SmsToken.Text = "";
            SmsTokenState.Text = sms.TokenSet ? "API token: saved" : "API token: not set";
            ShowSmsState(sms);
        }

        private void ShowSmsState(SmsSettingsDto sms)
        {
            SmsProblem.Text = sms.Problem == null ? "" : "Sending is stopped: " + sms.Problem + ". Use Test connection, or Save, to try again.";
            SmsProblem.Visible = sms.Problem != null;
            SmsHeld.Text = sms.HeldCount == 1 ? "1 older message waiting" : sms.HeldCount + " older messages waiting";
            _smsHeldRow.Visible = sms.HeldCount > 0;
        }

        internal async Task Held(string what)
        {
            // charged, or cannot be undone: the careful question, where a stray or scanned Enter does not say Yes
            if (!Ui.ConfirmDestructive(what == "send" ? SmsHeld.Text + ". Send them now? Each is charged."
                                           : SmsHeld.Text + ". Cancel them without sending?")) return;
            var sms = await Api.Post<SmsSettingsDto>("sms/held/" + what, new { });
            _sms = sms;
            ShowSmsState(sms);
        }

        private async Task SaveSms()
            => ShowSms(await Api.Put<SmsSettingsDto>("sms", new SmsSettingsRequest
            {
                Enabled = SmsEnabled.Checked, SenderId = SmsSender.Text.Trim(),
                PromoSenderId = SmsPromoSender.Text.Trim(), Token = SmsToken.Text.Trim()
            }));

        /// <summary>The tests use what is saved, so typing not yet saved is saved first.</summary>
        internal async Task TestSms()
        {
            SmsResult.Text = "";
            if (SmsChanged) await SaveSms();
            SmsResult.Text = (await Api.Post<SmsTestResult>("sms/test", new { })).Message;
            _sms = await Api.Get<SmsSettingsDto>("sms");
            ShowSmsState(_sms);
        }

        internal async Task SendTestSms()
        {
            SmsResult.Text = "";
            if (SmsChanged) await SaveSms();
            SmsResult.Text = (await Api.Post<SmsTestResult>("sms/test-send", new SmsTestSendRequest { Phone = SmsTestPhone.Text.Trim() })).Message;
        }
    }
}
