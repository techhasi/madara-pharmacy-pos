using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows.Forms;
using Madara.Client;
using Madara.Client.Views;
using Newtonsoft.Json.Linq;
using Xunit;

namespace Madara.Tests
{
    /// <summary>UR-24: a stray Enter, or the one a barcode scanner sends, never confirms what cannot be undone.</summary>
    public sealed partial class UiAuditTests
    {
        [DllImport("user32.dll")]
        private static extern bool PostMessage(IntPtr window, uint message, IntPtr wParam, IntPtr lParam);

        private static void PressEnter(Control on) => PostMessage(on.Handle, 0x0100, (IntPtr)(int)Keys.Return, IntPtr.Zero);

        /// <summary>Runs <paramref name="onTick"/> on the pop-up that <paramref name="open"/> shows, until it closes.</summary>
        private static void OnPopUp(Action<Form, int> onTick, Action open)
        {
            int tick = 0;
            Exception failure = null;
            var timer = new System.Windows.Forms.Timer { Interval = 150 };
            timer.Tick += (s, e) =>
            {
                var form = Application.OpenForms.Cast<Form>().LastOrDefault(f => f.Modal);
                if (form == null) return;
                try { onTick(form, ++tick); if (tick > 20) throw new InvalidOperationException("the pop-up did not close"); }
                catch (Exception ex) { failure = ex; form.DialogResult = DialogResult.Abort; }
            };
            timer.Start();
            try { open(); }
            finally { timer.Stop(); timer.Dispose(); }
            Assert.Null(failure);
            Assert.True(tick > 0, "no pop-up was shown");
        }

        [Fact]
        public void Enter_on_a_destructive_question_chooses_No_and_nothing_is_done() => OnScreen(async () =>
        {
            Ui.Error = m => throw new InvalidOperationException(m);
            using (var t = new TestService())
            {
                var api = new Api(t.Url, "T1");
                await api.Login("owner", TestService.Pins["owner"]);
                await api.Post<JObject>("customers", new { name = "Nimal Perera", phone = "0771234567", consent_history = true });
                using (var host = new Form { StartPosition = FormStartPosition.Manual, Location = new Point(-4000, -4000), ClientSize = new Size(900, 600), ShowInTaskbar = false })
                using (var view = new CustomersView(api))
                {
                    view.Dock = DockStyle.Fill;
                    view.Visible = true;
                    host.Controls.Add(view);
                    host.Show();
                    await view.LoadData();
                    view.Customers.Items[0].Selected = true;

                    Ui.Confirm = Ui.ShowConfirm;        // the real question box
                    Task removing = null;
                    OnPopUp((box, tick) =>
                    {
                        if (tick != 1) return;
                        var focused = (Button)box.ActiveControl;
                        Assert.Equal("No", focused.Text);
                        Assert.Same(focused, box.AcceptButton);
                        Assert.Same(focused, box.CancelButton);
                        PressEnter(focused);
                    }, () => removing = view.Anonymise());
                    await removing;
                    Assert.Equal("Nimal Perera", (string)(await api.Get<JObject>("customers/search?all=true&q=0771234567"))["customers"][0]["name"]);

                    // a test's own answer still works, and is told what kind of question it is
                    var kinds = new List<bool>();
                    Ui.Confirm = m => { kinds.Add(Ui.Destructive); return true; };
                    Ui.Info = m => { };
                    Assert.True(Ui.Confirm("routine"));
                    await view.Anonymise();
                    Assert.Equal(new[] { false, true }, kinds);
                    Assert.False(Ui.Destructive);
                    var after = (JArray)(await api.Get<JObject>("customers/search?all=true&q="))["customers"];
                    Assert.DoesNotContain(after, c => (string)c["name"] == "Nimal Perera");
                }
            }
        });

        [Fact]
        public void Enter_does_nothing_in_a_pop_up_whose_OK_cannot_be_undone() => Sta(() =>
        {
            Ui.Ask = Ui.ShowForm;
            var answer = new Dictionary<string, string>();
            bool stayed = false;
            OnPopUp((form, tick) =>
            {
                if (tick == 1)
                {
                    Assert.Null(form.AcceptButton);
                    Assert.DoesNotContain(All(form).OfType<FlatButton>(), b => b.Key == "Enter");
                    var box = All(form).OfType<TextBox>().Single();
                    box.Text = "4790001";
                    PressEnter(box);                    // what a scanner sends after the code
                }
                else if (tick == 3) { stayed = form.Visible; ((Button)form.CancelButton).PerformClick(); }
            }, () => answer = Ui.AskDestructive("Close shift", Field.Text("counted", "Cash counted (Rs)")));
            Assert.True(stayed, "Enter closed the pop-up");
            Assert.Null(answer);

            // a routine pop-up still takes Enter
            OnPopUp((form, tick) => { if (tick == 1) PressEnter(All(form).OfType<TextBox>().Single()); },
                () => answer = Ui.Ask("Name", new[] { Field.Text("name", "Name") }));
            Assert.NotNull(answer);
        });
    }
}
