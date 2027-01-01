using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows.Forms;
using Madara.Client;
using Madara.Client.Views;
using Madara.Service;
using Xunit;
using View = Madara.Client.View;

namespace Madara.Tests
{
    /// <summary>
    /// The same layout rules over what a screen shows only after a click: every tab and settings section, a stock count
    /// being counted and reviewed (where the Remove figure button appears), and every role on a 1920x1080 screen.
    /// </summary>
    public sealed partial class UiAuditTests
    {
        [Fact]
        public void Tabs_sections_and_an_open_stock_count_are_laid_out_whole_on_three_screens() => OnScreenFor(600, async () =>
        {
            var found = new List<Finding>();
            var answers = new Queue<Dictionary<string, string>>();
            Ui.Error = m => found.Add(new Finding { Check = "error", Screen = _where, What = m });
            Ui.Info = m => { };
            Ui.Details = sheet => false;
            Ui.Confirm = _ => false;
            Ui.Warn = (m, a) => false;
            Ui.Ask = (title, fields) => answers.Count == 0 ? null
                : fields.ToDictionary(f => f.Name, f => answers.Peek().TryGetValue(f.Name, out var v) ? v : f.Value);
            Printing.Print = (title, doc) => true;

            string dir = Path.Combine(Path.GetTempPath(), "madara-tests", Guid.NewGuid().ToString("N"));
            SeedShop(dir);
            var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            string url = $"http://localhost:{((IPEndPoint)listener.LocalEndpoint).Port}";
            listener.Stop();
            using (var host = new ServiceHost())
            {
                host.Start(dir, url + "/", workers: false);
                foreach (var (role, pin) in Roles)
                {
                    var api = new Api(url, "T1");
                    await api.Login(role, pin);
                    // the sweep already opens every page of the other roles at 1024 to 1366
                    var sizes = role == "owner" ? new[] { new Size(1024, 697), new Size(1366, 697), new Size(1920, 1009) } : new[] { new Size(1920, 1009) };
                    foreach (var size in sizes) await States(api, role, size, answers, found);
                }
            }
            System.Data.SQLite.SQLiteConnection.ClearAllPools();
            try { Directory.Delete(dir, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }

            var money = new Regex(@"cuts '(-?[\d,]+\.\d\d|\d{4}-\d\d-\d\d|-?\d+)'");
            var bad = found.Where(f => f.Check == "error" || f.Check == "setup" || f.Check == "overlap" || f.Check == "outside" || f.Check == "squeezed"
                    || f.Check == "header" || (f.Check == "clipped" && !f.What.StartsWith("Label 'Wickramasinghe")) || (f.Check == "cell" && money.IsMatch(f.What)))
                .Select(f => f.ToString()).Distinct().ToList();
            Assert.True(bad.Count == 0, bad.Count + " finding(s):\n" + string.Join("\n", bad.Take(80)));
        });

        private static async Task States(Api api, string role, Size size, Queue<Dictionary<string, string>> answers, List<Finding> found)
        {
            var frame = new Form { FormBorderStyle = FormBorderStyle.None, StartPosition = FormStartPosition.Manual, Location = new Point(-8000, -8000), ShowInTaskbar = false, Size = new Size(200, 200) };
            var main = new MainForm(api) { TopLevel = false, FormBorderStyle = FormBorderStyle.None, StartPosition = FormStartPosition.Manual, Location = Point.Empty };
            main.MaximumSize = new Size(4000, 3000);
            frame.Controls.Add(main);
            frame.Show();
            main.Size = size;
            main.Show();
            SetWindowPos(main.Handle, IntPtr.Zero, 0, 0, size.Width, size.Height, 0x0400 | 0x0004 | 0x0010);
            await Settle(null);

            foreach (var menu in MainForm.ViewsFor(api).Select(v => v.MenuText).ToList())
            {
                _where = $"{role} / {menu} @{size.Width}";
                var button = All(main).OfType<FlatButton>().Single(b => b.Kind == ButtonKind.Navigation && b.Text == menu);
                ((ScrollableControl)button.Parent).ScrollControlIntoView(button);
                button.PerformClick();
                var view = All(main).OfType<View>().Single(v => v.Visible);
                await Settle(view);
                void Look(string state)
                {
                    _where = $"{role} / {menu} / {state} @{size.Width}";
                    Picture(main, $"state-{size.Width}-{role}-{Slug(menu)}-{Slug(state)}");
                    Check(main, found);
                }
                try
                {
                    if (role != "owner") Look("open");
                    if (view is StockCountView count)
                    {
                        if (count.Batches.Items.Count == 0)
                        {
                            answers.Enqueue(new Dictionary<string, string> { { "name", "Shelf" }, { "scope", "Everything" } });
                            await count.NewCount();
                            answers.Clear();
                        }
                        if (count.Batches.Items.Count > 0)
                        {
                            count.Batches.Items[0].Selected = true;
                            count.Counted.Text = "9";
                            await count.Save();
                        }
                        await Settle(view);
                        Look("counting");
                        await count.ToggleReview();
                        await Settle(view);
                        Look("review");
                        await count.ToggleReview();
                        continue;
                    }
                    var tabs = All(view).OfType<FlatButton>().Where(b => b.Visible && b.Parent is FilterBar).Select(b => b.Text).ToList();
                    if (view is SettingsView settings) tabs = settings.Sections.Select(b => b.Text).ToList();
                    foreach (var tab in tabs)
                    {
                        var chip = All(view).OfType<Button>().FirstOrDefault(b => b.Visible && b.Text == tab);
                        if (chip == null) continue;
                        chip.PerformClick();
                        await Settle(view);
                        Look(tab);
                    }
                }
                catch (Exception ex) { found.Add(new Finding { Check = "setup", Screen = _where, What = ex.Message }); }
            }
            main.Close();
            frame.Close();
            frame.Dispose();
        }
    }
}
