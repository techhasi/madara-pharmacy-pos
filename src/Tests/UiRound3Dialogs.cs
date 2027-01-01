using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Threading.Tasks;
using System.Windows.Forms;
using Madara.Client;
using Madara.Client.Views;
using Madara.Service;
using Madara.Shared;
using Newtonsoft.Json.Linq;
using Xunit;
using View = Madara.Client.View;

namespace Madara.Tests
{
    /// <summary>
    /// QA round 3, the things a page does not show when it opens: the shift pop-ups, the record boxes, the payment
    /// tiles and card buttons, and the Expired filters, in a maximised window on 1024x768 and 1366x768.
    /// </summary>
    public sealed partial class UiAuditTests
    {
        [Fact]
        public void Pop_ups_record_boxes_tiles_and_expired_filters_are_laid_out_whole() => OnScreenFor(300, async () =>
        {
            var found = new List<Finding>();
            var said = new List<string>();
            var realAsk = (Func<string, Field[], Dictionary<string, string>>)Ui.ShowForm;
            Size size = Matrix[0];
            string Name_(string what) => $"d2-{size.Width}-{Slug(what)}";
            Ui.Error = m => said.Add(m);
            Ui.Info = m => said.Add(m);
            Ui.Confirm = _ => false;
            Ui.Warn = (m, a) => false;
            Printing.Print = (title, doc) => true;
            Ui.Ask = (title, fields) =>
            {
                Modal(() => realAsk(title, fields), Name_("ask-" + title), title, found);
                if (title == "Open shift") return new Dictionary<string, string> { { "float", "5000" } };
                return null;
            };
            Ui.Details = sheet =>
            {
                _where = $"details {sheet.Title} @{size.Width}";
                using (var box = new DetailsDialog(sheet) { StartPosition = FormStartPosition.Manual, Location = new Point(-4000, -4000) })
                {
                    box.Show();
                    Application.DoEvents();
                    Shot(box, Name_("details-" + sheet.Title));
                    Check(box, found);
                    if (box.Width > size.Width || box.Height > size.Height)
                        found.Add(new Finding { Check = "outside", Screen = _where, What = $"the box is {box.Width}x{box.Height}" });
                }
                return false;
            };

            string dir = Path.Combine(Path.GetTempPath(), "madara-tests", Guid.NewGuid().ToString("N"));
            SeedShop(dir);
            var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            string url = $"http://localhost:{((IPEndPoint)listener.LocalEndpoint).Port}";
            listener.Stop();
            using (var host = new ServiceHost())
            {
                host.Start(dir, url + "/", workers: false);
                var api = new Api(url, "T1");
                await api.Login("owner", "1111");
                foreach (var each in new[] { Matrix[0], Matrix[2] })
                {
                    size = each;
                    using (var main = new MainForm(api) { StartPosition = FormStartPosition.Manual, Location = new Point(-4000, -4000), ShowInTaskbar = false })
                    {
                        main.ClientSize = size;
                        main.Show();
                        await Settle(null);

                        async Task<T> Open<T>(string menu) where T : View
                        {
                            All(main).OfType<FlatButton>().Single(b => b.Kind == ButtonKind.Navigation && b.Text == menu).PerformClick();
                            var view = All(main).OfType<T>().Single();
                            await Settle(view);
                            _where = $"{menu} @{size.Width}";
                            return view;
                        }
                        void Look(string what)
                        {
                            _where = $"{what} @{size.Width}";
                            Picture(main, Name_(what));
                            Check(main, found);
                        }

                        var cashier = await Open<CashierView>("Cashier menu");
                        await Work(cashier);
                        await Settle(cashier);
                        if (cashier.ShiftId == null) await cashier.OpenShift();
                        await cashier.CashMovement();
                        await cashier.CountCash();
                        await cashier.CloseShift();
                        await cashier.Summary();
                        foreach (var method in new[] { "Cash", "Card", "Pay later", "Cheque", "LankaQR", "Transfer", "Wallet", "Voucher" })
                        {
                            All(cashier).OfType<Button>().Single(b => b.Visible && b.Text == method && b.GetType().Name == "MethodTile").PerformClick();
                            await Settle(cashier);
                            Look("tile " + method);
                        }

                        var bills = await Open<BillsView>("Bills / reprint");
                        bills.List.Items[0].Selected = true;
                        await bills.Details();

                        var records = await Open<PrescriptionView>("Prescriptions");
                        records.Entries.Items[0].Selected = true;
                        await records.Open();

                        var items = await Open<ItemsView>("Products");
                        items.List.Items[0].Selected = true;
                        await items.Batches();
                        items.Choose("expired");
                        All(items).OfType<FlatButton>().Single(b => b.Text.StartsWith("Expired")).PerformClick();
                        await Settle(items);
                        Assert.NotEmpty(items.List.Items);
                        Look("products expired");

                        var expiry = await Open<ExpiryView>("Expiry notices");
                        All(expiry).OfType<FlatButton>().Single(b => b.Text.StartsWith("Expired")).PerformClick();
                        await Settle(expiry);
                        Assert.NotEmpty(expiry.Batches.Items);
                        Look("expiry expired");
                        main.Close();
                    }
                }
            }
            System.Data.SQLite.SQLiteConnection.ClearAllPools();
            try { Directory.Delete(dir, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }

            if (!string.IsNullOrEmpty(Shots))
                File.WriteAllLines(Path.Combine(Shots, "round3-dialogs.txt"), found.Select(f => f.ToString()).Concat(said.Select(s => "said | " + s.Replace("\n", " / "))).Distinct());
            var bad = found.Where(f => new[] { "outside", "clipped", "overlap", "squeezed", "header", "error" }.Contains(f.Check)).Select(f => f.ToString()).Distinct().ToList();
            Assert.True(bad.Count == 0, bad.Count + " finding(s):\n" + string.Join("\n", bad));
        });

        [Fact]
        public void The_cash_in_out_pop_up_names_its_kinds_in_words() => OnScreen(async () =>
        {
            Field kinds = null;
            var said = new List<string>();
            Ui.Error = said.Add;
            using (var t = new TestService())
            {
                var api = new Api(t.Url, "T1");
                await api.Login("cashier", TestService.Pins["cashier"]);
                await api.Post<JObject>("shifts/open", new OpenShiftRequest { OpeningCashCents = 0 });
                using (var view = new CashierView(api))
                {
                    await view.RefreshShift();
                    Ui.Ask = (title, fields) =>
                    {
                        kinds = fields[0];
                        return new Dictionary<string, string> { { "type", "Paid out" }, { "amount", "25" }, { "reason", "test" } };
                    };
                    string status = null;
                    view.Status += m => status = m;
                    await view.CashMovement();
                    Assert.Equal(new[] { "Paid in", "Paid out", "Petty cash", "Expense" }, kinds.Options);
                    Assert.Equal("Recorded Paid out Rs 25.00", status);
                    Assert.Empty(said);
                    Assert.Equal(1, t.Count("SELECT COUNT(*) FROM cash_movements WHERE type='paid_out' AND amount_cents=2500"));
                }
            }
        });

        [Fact]
        public void Edit_item_can_correct_a_wrong_Schedule_III_flag_and_it_is_audited() => OnScreen(async () =>
        {
            Ui.Error = m => throw new InvalidOperationException(m);
            using (var t = new TestService())
            {
                var owner = new Api(t.Url, "T1");
                await owner.Login("owner", TestService.Pins["owner"]);
                int item = t.Stock().Item;
                using (var conn = Db.Open()) conn.Exec("UPDATE items SET is_schedule3=1 WHERE id=@i", ("@i", item));

                // a client that does not send the field leaves it as it is
                await owner.Put<ItemDetailDto>($"items/{item}", new UpdateItemRequest { RackLocation = "B2" });
                Assert.Equal(1, t.Count($"SELECT is_schedule3 FROM items WHERE id={item}"));

                // the same people who may tick it when adding an item
                var assistant = new Api(t.Url, "T1");
                await assistant.Login("assistant", TestService.Pins["assistant"]);
                var refused = await Assert.ThrowsAsync<ApiException>(() => assistant.Put<ItemDetailDto>($"items/{item}", new UpdateItemRequest { IsSchedule3 = false }));
                Assert.Equal(403, refused.Status);

                using (var form = new ProductForm(owner, await owner.Get<ItemDetailDto>($"items/{item}/details")) { StartPosition = FormStartPosition.Manual, Location = new Point(-4000, -4000) })
                {
                    form.Show();
                    Application.DoEvents();
                    Assert.True(form.Schedule3.Visible && form.Schedule3.Checked, "the box shows what is recorded");
                    Assert.True(form.Active.Visible);
                    form.Schedule3.Checked = false;
                    await form.Save();
                    Assert.True(form.Saved);
                }
                Assert.Equal(0, t.Count($"SELECT is_schedule3 FROM items WHERE id={item}"));
                Assert.Equal(1, t.Count($"SELECT COUNT(*) FROM audit_log WHERE action='item_update' AND entity_id={item} " +
                                        "AND old_json LIKE '%\"is_schedule3\":true%' AND new_json LIKE '%\"is_schedule3\":false%'"));
            }
        });

        private static void OnScreenFor(int seconds, Func<Task> body)
        {
            Exception failure = null;
            var thread = new System.Threading.Thread(() =>
            {
                try
                {
                    Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
                    Application.ThreadException += (s, e) => failure = e.Exception;
                    System.Threading.SynchronizationContext.SetSynchronizationContext(new WindowsFormsSynchronizationContext());
                    var task = body();
                    while (!task.IsCompleted) { Application.DoEvents(); System.Threading.Thread.Sleep(2); }
                    task.GetAwaiter().GetResult();
                }
                catch (Exception ex) { failure = ex; }
            });
            thread.SetApartmentState(System.Threading.ApartmentState.STA);
            thread.Start();
            Assert.True(thread.Join(TimeSpan.FromSeconds(seconds)), "screen test hung at " + _where);
            if (failure != null) throw new Xunit.Sdk.XunitException(failure.ToString());
        }
    }
}
