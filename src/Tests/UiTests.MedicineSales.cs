using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Windows.Forms;
using Madara.Client;
using Madara.Client.Views;
using Madara.Service;
using Xunit;

namespace Madara.Tests
{
    public sealed partial class UiTests
    {
        /// <summary>
        /// Owner's report: opening Medicine sales stopped the program. With a full shop of medicines the column
        /// fit and the scrollbars set each other off for ever. A hang fails here as "screen test hung".
        /// </summary>
        [Fact]
        public void Medicine_sales_opens_on_a_stocked_shop_in_every_grouping_and_order() => Sta(async () =>
        {
            string dir = Path.Combine(_t.DataDir, "demo");
            _t.Stop();                              // the service keeps one database at a time
            DemoData.Seed(dir, 10);
            var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            string url = $"http://localhost:{((IPEndPoint)listener.LocalEndpoint).Port}";
            listener.Stop();
            using (var host = new ServiceHost())
            {
                host.Start(dir, url + "/", workers: false);
                var api = new Api(url, "T1");
                await api.Login("owner", "1111");
                var view = new MedicineSalesView(api);
                using (var f = Host(view))
                {
                    // the room the page gets in the maximised window where it hung, then the usual and smallest windows
                    f.ClientSize = new Size(1336, 670);
                    view.Activated();
                    await view.Pending;
                    Settle(view.Table);
                    Assert.True(view.Table.Items.Count > 200);

                    foreach (var combo in new[] { view.GroupBy, view.Sort })
                        for (int i = combo.Items.Count - 1; i >= 0; i--)
                        {
                            combo.SelectedIndex = i;
                            await view.Pending;
                            Settle(view.Table);
                            Assert.True(view.Table.Items.Count > 200, combo.SelectedItem.ToString());
                        }
                    foreach (var size in new[] { new Size(980, 500), new Size(800, 480), new Size(1336, 670) })
                    {
                        f.ClientSize = size;
                        Settle(view.Table);
                        Shot(f, "58-medicine-stocked-" + size.Width);
                    }
                }
            }
            Assert.Empty(_errors);
        });

        /// <summary>Lets the screen run until the columns have stopped moving.</summary>
        private static void Settle(ListView list)
        {
            int changes = 0;
            void Count(object s, ColumnWidthChangedEventArgs e) => changes++;
            list.ColumnWidthChanged += Count;
            void Pump(int ms)
            {
                var watch = Stopwatch.StartNew();
                while (watch.ElapsedMilliseconds < ms) { Application.DoEvents(); Thread.Sleep(5); }
            }
            Pump(300);
            int before = changes;
            Pump(300);
            list.ColumnWidthChanged -= Count;
            Assert.Equal(before, changes);
        }

        [Fact]
        public void An_unexpected_error_is_logged_and_shown_and_the_program_stays_open() => Sta(async () =>
        {
            string was = Madara.Client.Program.LogFile;
            Madara.Client.Program.LogFile = Path.Combine(_t.DataDir, "logs", "client.log");
            try
            {
                Madara.Client.Program.Report(new InvalidOperationException("drawer on fire"));
                Assert.Contains("drawer on fire", Assert.Single(_errors));
                Assert.Contains("InvalidOperationException: drawer on fire", File.ReadAllText(Madara.Client.Program.LogFile));
                await System.Threading.Tasks.Task.CompletedTask;
            }
            finally { Madara.Client.Program.LogFile = was; }
        });
    }
}
