using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;
using Madara.Client;
using Madara.Client.Views;
using Xunit;
using View = Madara.Client.View;

namespace Madara.Tests
{
    public sealed partial class UiAuditTests
    {
        /// <summary>
        /// The service stops while staff are signed in: every screen of every role is opened and every button and tab on it
        /// is pressed. Nothing may crash, and whatever is said is said in words staff can act on.
        /// </summary>
        [Fact]
        public void With_the_service_down_every_button_of_every_screen_fails_with_a_plain_message() => OnScreenFor(600, async () =>
        {
            var said = new List<string>();
            var crashes = new List<string>();
            var hung = new List<string>();
            string where = "";
            Ui.Error = m => said.Add(where + ": " + m);
            Ui.Info = m => { };
            Ui.Details = sheet => false;
            Ui.Confirm = _ => true;
            Ui.Warn = (m, a) => true;
            Ui.Ask = (title, fields) => fields.ToDictionary(f => f.Name, f => f.Value == "" && !f.Check ? "1" : f.Value);
            Printing.Print = (title, doc) => true;
            var log = Program.LogFile;
            var openProduct = ProductForm.Open;
            var openOrder = PurchaseOrderForm.Open;
            var openLabel = LabelDialog.Present;
            var openLine = GrnLineForm.Open;
            var openIdle = NonMovingForm.Open;
            var save = ReportView.PickFile;
            ProductForm.Open = _ => Task.CompletedTask;
            PurchaseOrderForm.Open = _ => Task.CompletedTask;
            LabelDialog.Present = _ => { };
            GrnLineForm.Open = _ => { };
            NonMovingForm.Open = _ => { };
            ReportView.PickFile = name => null;
            Program.LogFile = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "madara-tests", Guid.NewGuid().ToString("N") + ".log");
            ThreadExceptionHandlerFor(e => crashes.Add(where + ": " + e.Message), out var handler);
            Application.ThreadException += handler;
            try
            {
                using (var t = new TestService())
                {
                    var views = new List<(string Role, Api Api)>();
                    foreach (var role in TestService.Pins.Keys)
                    {
                        var api = new Api(t.Url, "T1");
                        await api.Login(role, TestService.Pins[role]);
                        views.Add((role, api));
                    }
                    t.Stop();
                    // something else takes the port and hangs up at once: the same failure as a stopped service, without Windows trying for seconds
                    var dead = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, new Uri(t.Url).Port);
                    dead.Start();
                    try
                    {
                    _ = Task.Run(async () => { try { while (true) (await dead.AcceptTcpClientAsync()).Close(); } catch (Exception) { } });
                    foreach (var (role, api) in views)
                        foreach (var view in MainForm.ViewsFor(api))
                            using (var host = new Form { StartPosition = FormStartPosition.Manual, Location = new Point(-4000, -4000), ClientSize = new Size(1100, 650), ShowInTaskbar = false })
                            {
                                host.Controls.Add(view);
                                view.Visible = true;
                                host.Show();
                                where = $"{role} / {view.MenuText}";
                                view.Activated();
                                if (!await Done(view)) hung.Add(where);
                                foreach (var button in All(view).OfType<Button>().Where(b => !(b is PictureTile)).ToList())
                                {
                                    if (button.IsDisposed || !button.Visible || !button.Enabled) continue;
                                    // these open a Windows file or folder window, which needs a person
                                    if (button.Text.Contains("Export") || button.Text.Contains("PDF") || button.Text.Contains("Excel") || button.Text.Contains("file")
                                        || button.Text.Contains("folder") || button.Text.Contains("Browse") || button.Text.Contains("Choose") || button.Text == "Log out") continue;
                                    where = $"{role} / {view.MenuText} / {button.Text}";
                                    button.PerformClick();
                                    if (!await Done(view)) hung.Add(where);
                                }
                            }
                    }
                    finally { dead.Stop(); }     // the port is free again for the tests after this one
                }
            }
            finally
            {
                Application.ThreadException -= handler;
                Program.LogFile = log;
                ProductForm.Open = openProduct;
                PurchaseOrderForm.Open = openOrder;
                LabelDialog.Present = openLabel;
                GrnLineForm.Open = openLine;
                NonMovingForm.Open = openIdle;
                ReportView.PickFile = save;
            }
            Assert.True(crashes.Count == 0, string.Join("\n", crashes.Distinct().Take(30)));
            Assert.True(hung.Count == 0, "still waiting after 15 s:\n" + string.Join("\n", hung.Take(30)));
            var odd = said.Where(m => m.Contains("Something went wrong") || m.Contains("System.")).Distinct().ToList();
            Assert.True(odd.Count == 0, odd.Count + " message(s):\n" + string.Join("\n", odd.Take(30)));
            Assert.Contains(said, m => m.Contains("service"));
        });

        private static void ThreadExceptionHandlerFor(Action<Exception> note, out System.Threading.ThreadExceptionEventHandler handler)
            => handler = (s, e) => note(e.Exception);

        /// <summary>False if the screen was still busy after 15 s: with the service down that is a hang, not a pass.</summary>
        private static async Task<bool> Done(View view)
        {
            var until = DateTime.UtcNow.AddSeconds(15);
            do await Task.Delay(20);
            while (!view.Pending.IsCompleted && DateTime.UtcNow < until);
            return view.Pending.IsCompleted;
        }
    }
}
