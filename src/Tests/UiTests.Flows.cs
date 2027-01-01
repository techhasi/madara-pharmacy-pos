using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Threading.Tasks;
using System.Windows.Forms;
using Madara.Client;
using Madara.Client.Views;
using Madara.Service;
using Xunit;

namespace Madara.Tests
{
    /// <summary>
    /// Every screen of every role, on the sample data: each button and function key is pressed, once with every pop-up
    /// cancelled and once with every pop-up accepted as it opens. Nothing may crash, hang or report a server fault.
    /// </summary>
    public sealed partial class UiTests
    {
        [Theory]
        [InlineData("owner", 700)]
        [InlineData("assistant", 100)]
        [InlineData("preparer", 250)]
        [InlineData("cashier", 280)]
        [InlineData("pharmacist", 170)]
        [InlineData("chosen", 230)]
        [InlineData("everything", 400)]
        public void Every_button_on_every_screen_of_the_role_can_be_pressed(string who, int atLeast)
        {
            string dir = Path.Combine(Path.GetTempPath(), "madara-tests", Guid.NewGuid().ToString("N"));
            DemoData.Seed(dir, 10);
            var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            int port = ((IPEndPoint)listener.LocalEndpoint).Port;
            listener.Stop();
            var log = new List<string>();
            var oldLog = Madara.Client.Program.LogFile;
            var ask = Ui.Ask;
            var warn = Ui.Warn;
            var pick = ReportView.PickFile;
            var label = Labels.Print;
            var claim = ClaimPrint.Print;
            var product = ProductForm.Open;
            var order = PurchaseOrderForm.Open;
            var orderPrint = PurchaseOrderPrint.Print;
            var idle = NonMovingForm.Open;
            var labelDialog = LabelDialog.Present;
            var line = GrnLineForm.Open;
            var saved = GrnSavedForm.Open;
            bool accept = false;
            int presses = 0;
            using (var host = new ServiceHost())
            {
                try
                {
                    Madara.Client.Program.LogFile = Path.Combine(dir, "client.log");
                    host.Start(dir, $"http://localhost:{port}/", workers: false);
                    string user = who == "chosen" || who == "everything" ? "assistant" : who;
                    using (var conn = Db.Open())
                    {
                        if (who == "chosen") conn.Exec("UPDATE users SET can_manage_stock=1 WHERE username='assistant'");
                        if (who == "everything")
                            foreach (var role in new[] { "preparer", "cashier", "pharmacist" })
                                conn.Exec("INSERT OR IGNORE INTO user_roles(user_id,role) SELECT id,@r FROM users WHERE username='assistant'", ("@r", role));
                    }

                    Ui.Ask = (title, fields) => accept ? fields.ToDictionary(f => f.Name, f => f.Value ?? "") : null;
                    Ui.Warn = (m, a) => false;
                    Ui.Confirm = m => accept;
                    Ui.Details = sheet => accept;
                    ReportView.PickFile = name => accept ? Path.Combine(dir, name) : null;
                    Labels.Print = (data, size, copies) => true;
                    ClaimPrint.Print = (title, dto) => true;
                    PurchaseOrderPrint.Print = (title, document) => true;
                    ProductForm.Open = async (ProductForm form) => { Show(form); await form.Save(); form.Close(); };
                    PurchaseOrderForm.Open = form => { Show(form); form.Close(); return Task.CompletedTask; };
                    NonMovingForm.Open = form => Show(form);
                    LabelDialog.Present = form => Show(form);
                    GrnLineForm.Open = form => { Show(form); if (accept) form.Accept(); form.Close(); };
                    GrnSavedForm.Open = form => Show(form);

                    string at = "";
                    foreach (bool pass in new[] { false, true })
                    {
                        accept = pass;
                        var titles = new List<string>();
                        var api = new Api($"http://localhost:{port}", "C1");
                        Sta(async () => { await api.Login(user, "1111".Replace('1', PinDigit(user))); titles = MainForm.ViewsFor(api).Select(v => v.Title).ToList(); });
                        foreach (var title in titles)
                        {
                            Sta(async () =>
                            {
                                // PerformClick outside Application.Run would otherwise drop the context and resume off the screen thread
                                WindowsFormsSynchronizationContext.AutoInstall = false;
                                var view = MainForm.ViewsFor(api).Single(v => v.Title == title);
                                var form = Host(view);
                                view.SessionExpired += () => _errors.Add("session expired (401)");
                                view.Activated();
                                await Quiet(view);
                                // a second round with the first row of every list chosen
                                foreach (bool chosen in new[] { false, true })
                                {
                                    foreach (var button in Under<Button>(view).ToList())
                                    {
                                        if (button.IsDisposed || !button.CanSelect) continue;
                                        if (chosen) foreach (var list in Under<ListView>(view)) if (list.Items.Count > 0) list.Items[0].Selected = true;
                                        at = $"{who}/{title}/{button.Text}/{(pass ? "accept" : "cancel")}{(chosen ? "/row" : "")}";
                                        int before = _errors.Count;
                                        button.PerformClick();
                                        presses++;
                                        await Quiet(view);
                                        for (int i = before; i < _errors.Count; i++) log.Add(at + ": " + _errors[i]);
                                    }
                                    for (var key = Keys.F1; key <= Keys.F12; key++)
                                    {
                                        at = $"{who}/{title}/{key}/{(pass ? "accept" : "cancel")}";
                                        int before = _errors.Count;
                                        view.HandleKey(key);
                                        await Quiet(view);
                                        for (int i = before; i < _errors.Count; i++) log.Add(at + ": " + _errors[i]);
                                    }
                                }
                                Shot(form, $"flow-{who}-{title.Replace(' ', '-')}");
                                form.Close();
                            });
                        }
                    }
                    if (!string.IsNullOrEmpty(Shots)) File.WriteAllLines(Path.Combine(Shots, $"flow-{who}.txt"), log);
                    var faults = log.Where(m => m.Contains("Something went wrong") || m.Contains("internal") || m.Contains("forbidden")
                                             || m.Contains("session expired") || m.Contains(StockAccess.PurchasingRefused)).ToList();
                    Assert.True(faults.Count == 0, string.Join("\n", faults));
                    // a screen that failed to load, or lost its buttons, would otherwise pass by pressing nothing
                    Assert.True(presses >= atLeast, $"only {presses} buttons were pressed, expected at least {atLeast}");
                    if (!string.IsNullOrEmpty(Shots)) File.WriteAllText(Path.Combine(Shots, $"presses-{who}.txt"), presses.ToString());
                }
                finally
                {
                    Madara.Client.Program.LogFile = oldLog;
                    Ui.Ask = ask; Ui.Warn = warn; ReportView.PickFile = pick; Labels.Print = label; ClaimPrint.Print = claim;
                    ProductForm.Open = product; PurchaseOrderForm.Open = order; PurchaseOrderPrint.Print = orderPrint;
                    NonMovingForm.Open = idle; LabelDialog.Present = labelDialog; GrnLineForm.Open = line; GrnSavedForm.Open = saved;
                }
            }
            System.Data.SQLite.SQLiteConnection.ClearAllPools();
            try { Directory.Delete(dir, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }

        private static char PinDigit(string user)
            => user == "owner" ? '1' : user == "assistant" ? '2' : user == "cashier" ? '3' : user == "pharmacist" ? '4' : '5';


        private static void Show(Form form)
        {
            form.StartPosition = FormStartPosition.Manual;
            form.Location = new Point(-4000, -4000);
            form.Show();
            Application.DoEvents();
        }

        private static async Task Quiet(Madara.Client.View view)
        {
            var all = Settle(view);
            if (await Task.WhenAny(all, Task.Delay(8000)) != all) Assert.Fail("stuck after an action on " + view.Title);
            await all;
        }

        private static async Task Settle(Madara.Client.View view)
        {
            var task = view.Pending;
            await task;
            await Task.Delay(15);
            await view.Pending;
        }

        private static IEnumerable<T> Under<T>(Control root) where T : Control
        {
            foreach (Control c in root.Controls)
            {
                if (c is T found) yield return found;
                foreach (var inner in Under<T>(c)) yield return inner;
            }
        }
    }
}
