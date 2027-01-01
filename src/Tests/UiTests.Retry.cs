using System;
using System.Collections.Generic;
using System.Windows.Forms;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Threading.Tasks;
using Madara.Client;
using Madara.Client.Views;
using Xunit;

namespace Madara.Tests
{
    public sealed partial class UiTests
    {
        /// <summary>Stands between a screen and the service, and can lose one answer after the service has done the work.</summary>
        private sealed class LossyLine : IDisposable
        {
            private readonly HttpListener _listener = new HttpListener();
            private readonly HttpClient _service = new HttpClient();
            public readonly string Url;
            public string Lose;
            public (int Status, string Code)? Instead;      // what the lost answer is replaced with; null = no answer at all

            public LossyLine(string service)
            {
                var probe = new TcpListener(IPAddress.Loopback, 0);
                probe.Start();
                Url = "http://localhost:" + ((IPEndPoint)probe.LocalEndpoint).Port;
                probe.Stop();
                _listener.Prefixes.Add(Url + "/");
                _listener.Start();
                Task.Run(async () =>
                {
                    while (_listener.IsListening)
                    {
                        var ctx = await _listener.GetContextAsync();
                        var request = new HttpRequestMessage(new HttpMethod(ctx.Request.HttpMethod), service + ctx.Request.RawUrl);
                        foreach (var name in new[] { "Authorization", "X-Station" })
                            if (ctx.Request.Headers[name] != null) request.Headers.TryAddWithoutValidation(name, ctx.Request.Headers[name]);
                        if (ctx.Request.HasEntityBody)
                        {
                            var body = new MemoryStream();
                            await ctx.Request.InputStream.CopyToAsync(body);
                            request.Content = new ByteArrayContent(body.ToArray());
                        }
                        var reply = await _service.SendAsync(request);
                        var bytes = await reply.Content.ReadAsByteArrayAsync();
                        if (Lose != null && ctx.Request.HttpMethod == "POST" && ctx.Request.RawUrl.Contains(Lose))
                        {
                            Lose = null;
                            if (Instead == null) { ctx.Response.Abort(); continue; }
                            bytes = System.Text.Encoding.UTF8.GetBytes($"{{\"error\":\"x\",\"code\":\"{Instead.Value.Code}\"}}");
                            reply.StatusCode = (HttpStatusCode)Instead.Value.Status;
                        }
                        ctx.Response.StatusCode = (int)reply.StatusCode;
                        ctx.Response.ContentLength64 = bytes.Length;
                        ctx.Response.OutputStream.Write(bytes, 0, bytes.Length);
                        ctx.Response.Close();
                    }
                });
            }

            public void Dispose() => _listener.Close();
        }

        /// <summary>The two money screens behind a line that can lose an answer, and a record of the questions asked.</summary>
        private sealed class Desk
        {
            public LossyLine Line;
            public SuppliersView Suppliers;
            public CashierView Cashier;
            public readonly List<string> Titles = new List<string>();
        }

        private async Task<Desk> OpenDesk(LossyLine line)
        {
            var api = new Api(line.Url, "O1");
            await api.Login("owner", TestService.Pins["owner"]);
            var desk = new Desk { Line = line, Suppliers = new SuppliersView(api), Cashier = new CashierView(api) };
            Host(desk.Suppliers);
            await desk.Suppliers.LoadData();
            desk.Suppliers.Accounts.Items[0].Selected = true;
            Host(desk.Cashier);
            await desk.Cashier.RefreshShift();
            if (desk.Cashier.ShiftId == null) { await OpenShift(api); await desk.Cashier.RefreshShift(); }
            // an answer of ("cancel", ...) presses Cancel
            var ask = Ui.Ask;
            Ui.Ask = (title, fields) =>
            {
                desk.Titles.Add(title);
                if (_answers.Count > 0 && _answers.Peek().ContainsKey("cancel")) { _answers.Dequeue(); return null; }
                return ask(title, fields);
            };
            return desk;
        }

        private long Payments => _t.Count("SELECT COUNT(*) FROM supplier_payments");
        private long Movements => _t.Count("SELECT COUNT(*) FROM cash_movements");
        private static readonly (string, string)[] Pay40 = { ("amount", "40"), ("method", "cash") };
        private static readonly (string, string)[] Tea = { ("type", "petty"), ("amount", "5"), ("reason", "tea") };
        private static readonly (string, string)[] AsTyped = new (string, string)[0];
        private static readonly (string, string)[] Cancel = { ("cancel", "") };

        [Fact]
        public void QD2_after_a_lost_answer_OK_on_the_same_entry_records_once_and_says_so() => Sta(async () =>
        {
            _t.Stock(qty: 10, cost: 1000);
            using var line = new LossyLine(_t.Url);
            var desk = await OpenDesk(line);
            foreach (var (path, submit, typed, what) in new (string, Func<Task>, (string, string)[], string)[]
            {
                ("supplier-payments", () => desk.Suppliers.RecordPayment(), Pay40, "payment"),
                ("cash-movements", () => desk.Cashier.CashMovement(), Tea, "cash movement")
            })
            {
                _infos.Clear();
                desk.Titles.Clear();
                line.Lose = path;
                Answer(typed);
                Answer(AsTyped);            // the question comes back filled in
                await submit();
                Assert.Contains("not confirmed", desk.Titles.Last());
                Assert.Contains($"This {what} was already saved at ", Assert.Single(_infos));
            }
            Assert.Equal((1L, 1L), (Payments, Movements));
        });

        [Fact]
        public void QD2_a_second_identical_entry_after_a_lost_answer_is_recorded() => Sta(async () =>
        {
            _t.Stock(qty: 10, cost: 1000);
            using var line = new LossyLine(_t.Url);
            var desk = await OpenDesk(line);
            foreach (var (path, submit, typed) in new (string, Func<Task>, (string, string)[])[]
            {
                ("supplier-payments", () => desk.Suppliers.RecordPayment(), Pay40),
                ("cash-movements", () => desk.Cashier.CashMovement(), Tea)
            })
            {
                line.Lose = path;
                Answer(typed);
                Answer(Cancel);             // they look, see it saved and close the question
                await submit();
                _infos.Clear();
                desk.Titles.Clear();
                Answer(typed);              // later, the very same figures
                await submit();
                Assert.DoesNotContain("not confirmed", Assert.Single(desk.Titles));
                Assert.Empty(_infos);
            }
            Assert.Equal((2L, 2L), (Payments, Movements));
        });

        [Fact]
        public void QD2_busy_and_server_errors_keep_the_id_and_a_changed_field_does_not() => Sta(async () =>
        {
            _t.Stock(qty: 10, cost: 1000);
            using var line = new LossyLine(_t.Url);
            var desk = await OpenDesk(line);
            foreach (var reply in new[] { (409, "busy"), (408, ""), (503, "") })
            {
                long before = Movements;
                line.Instead = reply;
                line.Lose = "cash-movements";
                Answer(Tea);
                Answer(AsTyped);
                await desk.Cashier.CashMovement();
                Assert.Equal(before + 1, Movements);
            }
            line.Instead = null;
            line.Lose = "cash-movements";
            long had = Movements;
            Answer(Tea);
            Answer(("reason", "milk"));     // not the same entry any more
            await desk.Cashier.CashMovement();
            Assert.Equal(had + 2, Movements);
        });

        [Fact]
        public void QD2_the_id_survives_a_new_sign_in_after_the_service_restarts() => Sta(async () =>
        {
            _t.Stock(qty: 10, cost: 1000);
            using var line = new LossyLine(_t.Url);
            var desk = await OpenDesk(line);
            desk.Suppliers.Tabs.Current = "invoices";
            await desk.Suppliers.ShowTab();
            desk.Suppliers.Invoices.Items[0].Selected = true;
            line.Instead = (401, "");
            line.Lose = "supplier-payments";
            Answer(Pay40);
            Assert.Equal(401, (await Assert.ThrowsAsync<ApiException>(() => desk.Suppliers.RecordPayment())).Status);

            var after = await OpenDesk(line);       // signed in again: new screens, nothing selected
            _infos.Clear();
            Answer(AsTyped);
            await after.Suppliers.RecordPayment();
            Assert.Contains("already saved", Assert.Single(_infos));
            Assert.Equal(1, Payments);
        });

        [Fact]
        public void QD2_a_refusal_drops_the_entry_and_a_changed_invoice_selection_makes_a_new_one() => Sta(async () =>
        {
            _t.Stock(qty: 10, cost: 1000);
            _t.Stock(qty: 10, cost: 1000);          // a second invoice, maybe of another supplier
            using var line = new LossyLine(_t.Url);
            var desk = await OpenDesk(line);
            line.Instead = (422, "over_allocation");
            line.Lose = "supplier-payments";
            Answer(Pay40);
            await Assert.ThrowsAsync<ApiException>(() => desk.Suppliers.RecordPayment());
            desk.Titles.Clear();
            Answer(Cancel);
            await desk.Suppliers.RecordPayment();
            Assert.DoesNotContain("not confirmed", Assert.Single(desk.Titles));

            line.Instead = (401, "");
            line.Lose = "supplier-payments";
            Answer(Pay40);                          // sent with no invoice chosen
            await Assert.ThrowsAsync<ApiException>(() => desk.Suppliers.RecordPayment());
            long had = Payments;
            desk.Suppliers.Tabs.Current = "invoices";
            await desk.Suppliers.ShowTab();
            desk.Suppliers.Invoices.Items[0].Selected = true;
            Answer(AsTyped);                        // now set against an invoice: another entry
            await desk.Suppliers.RecordPayment();
            Assert.Equal(had + 1, Payments);
        });
    }
}
