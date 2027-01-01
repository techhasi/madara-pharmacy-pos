using System.Linq;
using Madara.Client.Views;
using Madara.Service.Messaging;
using Xunit;

namespace Madara.Tests
{
    public sealed partial class UiTests
    {
        [Fact]
        public void Sms_settings_save_without_showing_the_token_and_test_the_connection() => Sta(async () =>
        {
            using (var api = new FakeBloomwire())
            try
            {
                var settings = new SettingsView(await SignIn("owner", "O1"));
                var form = Host(settings);
                _t.Login("owner", "S9").Ok("messages", new { channel = "sms", phone = "0771234567", body = "Old", kind = "message" });
                await settings.LoadData();
                settings.Sections.Single(b => b.Text == "SMS (Bloomwire)").PerformClick();
                Assert.Equal("API token: not set", settings.SmsTokenState.Text);
                settings.SmsEnabled.Checked = true;
                settings.SmsSender.Text = "Madara";
                settings.SmsToken.Text = "tok-ui-1";
                await settings.Save();
                Assert.Equal("API token: saved", settings.SmsTokenState.Text);
                Assert.Equal("", settings.SmsToken.Text);
                Assert.IsType<BloomwireSms>(Outbox.Provider);
                Assert.Equal("1 older message waiting", settings.SmsHeld.Text);
                Shot(form, "18-settings-sms-held");
                await settings.Held("discard");
                Assert.Equal("0 older messages waiting", settings.SmsHeld.Text);

                api.Reply = "{\"balance\":\"250.00\"}";
                await settings.TestSms();
                Assert.Equal("Connected. Balance: 250.00", settings.SmsResult.Text);
                settings.SmsTestPhone.Text = "0771234567";
                await settings.SendTestSms();
                Assert.StartsWith("Bloomwire accepted", settings.SmsResult.Text);
                Shot(form, "18-settings-sms");
                Assert.Empty(_errors);
            }
            finally { Outbox.Provider = null; }
        });
    }
}
