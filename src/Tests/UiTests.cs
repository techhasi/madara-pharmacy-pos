using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Madara.Client;
using Madara.Client.Views;
using Madara.Shared;
using Xunit;

namespace Madara.Tests
{
    /// <summary>
    /// The real screens against a real service. Pop-ups are answered by the test and printouts captured.
    /// Set MADARA_SHOTS to a folder to get a PNG of each screen.
    /// </summary>
    // Every test class that opens screens shares the static Ui.Ask hook, so they run one at a time.
    [Collection(UiTests.Screens)]
    public sealed partial class UiTests : IDisposable
    {
        public const string Screens = "WinForms screens";
        private readonly TestService _t = new TestService();
        private readonly List<string> _errors = new List<string>(), _infos = new List<string>();
        private readonly List<(string Title, List<PrintLine> Doc)> _printed = new List<(string, List<PrintLine>)>();
        private readonly Queue<Dictionary<string, string>> _answers = new Queue<Dictionary<string, string>>();
        private static readonly string Shots = Environment.GetEnvironmentVariable("MADARA_SHOTS");

        public UiTests()
        {
            Ui.Error = _errors.Add;
            Ui.Info = _infos.Add;
            // record pop-ups are read as their copied text, and kept to check their cells
            Ui.Details = sheet => { _sheet = sheet; _infos.Add(sheet.ToText()); return false; };
            GrnLineForm.Open = FillLine;
            GrnSavedForm.Open = form => { _infos.Add(form.Heading.Text + "\n" + form.Details.Text); _grnSaved?.Invoke(form); };
            Ui.Confirm = _ => true;
            Ui.Ask = (title, fields) =>
            {
                Assert.True(_answers.Count > 0, "unexpected pop-up: " + title);
                var given = _answers.Dequeue();
                return fields.ToDictionary(f => f.Name, f => given.TryGetValue(f.Name, out var v) ? v : f.Value);
            };
            Printing.Print = (title, doc) => { _printed.Add((title, doc)); return true; };
        }

        public void Dispose() => _t.Dispose();

        private DetailSheet _sheet;
        private readonly Queue<(string, string)[]> _lines = new Queue<(string, string)[]>();
        private Action<GrnLineForm> _onLine;
        private Action<GrnSavedForm> _grnSaved;

        /// <summary>Answers the next goods received line form.</summary>
        private void Line(params (string, string)[] values) => _lines.Enqueue(values);

        private void FillLine(GrnLineForm form)
        {
            Assert.True(_lines.Count > 0, "unexpected line form: " + form.Text);
            form.StartPosition = FormStartPosition.Manual;
            form.Location = new Point(-4000, -4000);
            form.Show();
            foreach (var (name, value) in _lines.Dequeue())
                if (name == "+") form.AddBatch();
                else form.Box(name).Text = value;
            _onLine?.Invoke(form);
            form.Accept();
        }

        private void Answer(params (string, string)[] values) => _answers.Enqueue(values.ToDictionary(v => v.Item1, v => v.Item2));

        /// <summary>Runs on an STA thread with a message loop, as the screens do in the shop.</summary>
        private static void Sta(Func<Task> body, int seconds = 60)
        {
            Exception failure = null;
            var thread = new Thread(() =>
            {
                try
                {
                    // a fault on a screen fails the test; it must not leave a message box open on the desktop
                    Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
                    Application.ThreadException += (s, e) => failure = e.Exception;
                    SynchronizationContext.SetSynchronizationContext(new WindowsFormsSynchronizationContext());
                    var task = body();
                    while (!task.IsCompleted) { Application.DoEvents(); Thread.Sleep(2); }
                    task.GetAwaiter().GetResult();
                }
                catch (Exception ex) { failure = ex; }
            });
            thread.SetApartmentState(ApartmentState.STA);
            thread.IsBackground = true;
            thread.Start();
            Assert.True(thread.Join(TimeSpan.FromSeconds(seconds)), "screen test hung");
            if (failure != null) throw new Xunit.Sdk.XunitException(failure.ToString());
        }

        private async Task<Api> SignIn(string user, string station = "T1")
        {
            var api = new Api(_t.Url, station);
            await api.Login(user, TestService.Pins[user]);
            return api;
        }

        private static Task OpenShift(Api api)
            => api.Post<Newtonsoft.Json.Linq.JObject>("shifts/open", new OpenShiftRequest { OpeningCashCents = 0 });

        private static Form Host(Control view)
        {
            var form = new Form { ClientSize = new Size(1000, 590), StartPosition = FormStartPosition.Manual, Location = new Point(-4000, -4000), ShowInTaskbar = false };
            form.Controls.Add(view);
            form.Show();
            Application.DoEvents();
            return form;
        }

        private static void Shot(Form form, string name)
        {
            if (string.IsNullOrEmpty(Shots)) return;
            Application.DoEvents();
            using (var bmp = new Bitmap(form.Width, form.Height))
            {
                form.DrawToBitmap(bmp, new Rectangle(0, 0, form.Width, form.Height));
                bmp.Save(Path.Combine(Shots, name + ".png"), ImageFormat.Png);
            }
        }

        private static void Shot(List<PrintLine> doc, string name)
        {
            using (var bmp = new Bitmap(Printing.Width, 600))
            {
                bmp.SetResolution(100, 100);
                using (var g = Graphics.FromImage(bmp))
                {
                    g.PageUnit = GraphicsUnit.Pixel;
                    g.Clear(Color.White);
                    Assert.InRange(Printing.Draw(g, doc), 100, 600);
                }
                if (!string.IsNullOrEmpty(Shots)) bmp.Save(Path.Combine(Shots, name + ".png"), ImageFormat.Png);
            }
        }

        // ── layout defects found by QA on 2026-12-30 ───

        private async Task SellLarge()
        {
            var assistant = await SignIn("assistant", "A1");
            var cashier = await SignIn("cashier", "C1");
            await OpenShift(cashier);
            for (int i = 0; i < 10; i++)
            {
                var s = _t.Stock(qty: 5, price: 100000000);
                var slip = await assistant.Post<SlipResponse>("slips", new CreateSlipRequest
                { Lines = { new SlipLineRequest { ItemId = s.Item, BatchId = s.Batch, Qty = 3, UnitPriceCents = 100000000 } } });
                await cashier.Post<BillResponse>("bills", new CreateBillRequest
                { SlipId = slip.Id, Type = "retail", Payments = { new PaymentRequest { Method = "cash", AmountCents = 300000000 } } });
            }
        }

        private static void WholeFigures(ListView list, string column)
        {
            var header = list.Columns.Cast<ColumnHeader>().Single(c => c.Text == column);
            foreach (ListViewItem row in list.Items)
            {
                string text = row.SubItems[header.Index].Text;
                // Theme draws cell text 8 px in from each side and cuts it with "..."
                Assert.True(TextRenderer.MeasureText(text, Theme.Body).Width <= header.Width - 16, column + " cuts off " + text);
            }
        }

        [Fact]
        public void Staff_table_shows_whole_figures_at_the_smallest_window() => Sta(async () =>
        {
            await SellLarge();
            var reports = new ReportView(await SignIn("owner", "O1"));
            var f = Host(reports);
            f.ClientSize = new Size(784, 525);
            await reports.LoadData();
            reports.Tabs.Current = "staff";
            await reports.ShowTab();
            Application.DoEvents();
            WholeFigures(reports.Table, "Gross, Rs");
            WholeFigures(reports.Table, "Net, Rs");
            Shot(f, "30-reports-small-staff-large");
        });

        [Fact]
        public void Top_items_chart_has_room_for_every_name_at_the_smallest_window() => Sta(async () =>
        {
            await SellLarge();
            var reports = new ReportView(await SignIn("owner", "O1"));
            var f = Host(reports);
            f.ClientSize = new Size(784, 525);
            await reports.LoadData();
            reports.Tabs.Current = "items";
            await reports.ShowTab();
            Application.DoEvents();
            Assert.Equal(10, reports.Chart.PointCount);
            // about 40 px of the chart go to the value axis and its title
            Assert.True(reports.Chart.Height - 40 >= 10 * Theme.Small.Height, "chart is " + reports.Chart.Height + " px high");
            Shot(f, "31-reports-small-items");
        });

        [Fact]
        public void Dashboard_latest_bills_show_whole_amounts() => Sta(async () =>
        {
            await SellLarge();
            var dash = new DashboardView(await SignIn("owner", "O1"));
            var f = Host(dash);
            f.ClientSize = new Size(784, 525);
            await dash.LoadData();
            Application.DoEvents();
            WholeFigures(dash.Latest, "Rs");
            Shot(f, "32-dashboard-small");
            f.ClientSize = new Size(784, 900);
            Shot(f, "33-dashboard-small-tall");
        });

        [Fact]
        public void Dashboard_payment_bars_have_room_for_all_eight_methods() => Sta(async () =>
        {
            var dash = new DashboardView(await SignIn("owner", "O1"));
            var f = Host(dash);
            await dash.LoadData();
            Application.DoEvents();
            // a row is an 18 px name and figure, then a bar of at least 4 px
            Assert.True(dash.Methods.Height / 8 >= 23, "chart is " + dash.Methods.Height + " px high");
            Shot(f, "34-dashboard-methods");
        });

        [Fact]
        public void Counter_to_dispense_through_the_screens() => Sta(async () =>
        {
            var x = _t.Stock(qty: 10, price: 2550, barcode: "4790001");

            var slips = new SlipView(await SignIn("assistant", "S1"));
            var f1 = Host(slips);
            slips.Search.Text = "4790001";
            await slips.ScanOrPick();                       // a scan adds one
            await slips.DoSearch("Medicine");
            slips.Items.Items[0].Selected = true;
            slips.Qty.Text = "2";
            await slips.AddSelected();
            Assert.Equal(3, slips.Lines.Sum(l => l.Qty));
            Assert.Equal("Total Rs 76.50", slips.Total.Text);
            Shot(f1, "1-slip");
            await slips.Confirm();
            string slipNo = _printed.Single().Doc.Single(l => l.Barcode != null).Barcode;
            Assert.Empty(slips.Lines);
            Shot(_printed[0].Doc, "2-slip-ticket");

            var cashier = new CashierView(await SignIn("cashier", "C1"));
            var f2 = Host(cashier);
            Answer(("float", "1000"));
            await cashier.OpenShift();
            Assert.NotNull(cashier.ShiftId);
            await cashier.RefreshWaiting();
            Assert.Equal(slipNo, Assert.Single(cashier.Waiting.Items.Cast<ListViewItem>()).Text);
            cashier.SlipNo.Text = slipNo;
            await cashier.LoadSlip();
            Assert.Equal(1, cashier.Lines.Items.Count);
            cashier.Cash.Text = "100";
            Assert.Equal("Change Rs 23.50", cashier.Change.Text);
            Shot(f2, "3-cashier");
            await cashier.Pay();
            var receipt = _printed.Last().Doc;
            Assert.Contains(receipt, l => l.Left == "Cashier: cashier");
            Assert.Contains(receipt, l => l.Left == "Change" && l.Right == "23.50");
            string billNo = receipt.Single(l => l.Barcode != null).Barcode;
            Shot(receipt, "4-receipt");

            var dispense = new DispenseView(await SignIn("pharmacist", "P1"));
            var f3 = Host(dispense);
            dispense.BillNo.Text = billNo;
            await dispense.LoadBill();
            Assert.Equal(1, dispense.Lines.Items.Count);
            Assert.True(dispense.DispenseButton.Enabled);
            Shot(f3, "5-dispense");
            await dispense.Dispense();
            Assert.Equal(1, _t.Count("SELECT COUNT(*) FROM bills WHERE status='dispensed'"));
            Assert.Equal(7, _t.Remaining(x));

            Answer(("counted", "1076.50"));
            await cashier.CloseShift();
            Assert.Contains("Variance: Rs 0.00", _infos.Last());
            Assert.Empty(_errors);
        });

        [Fact]
        public void Counting_notes_fills_the_closing_figure() => Sta(async () =>
        {
            var cashier = new CashierView(await SignIn("cashier", "C1"));
            Answer(("float", "1000"));
            await cashier.OpenShift();
            // one of every note and coin, so a line left out of the total would show
            var notes = new long[] { 500000, 200000, 100000, 50000, 10000, 5000, 2000, 1000, 500, 200, 100 };
            Answer(notes.Select(n => (n.ToString(), "1")).ToArray());
            Answer(("counted", "8688"), ("notes", ""));
            string filled = null;
            string[] lines = null;
            var ask = Ui.Ask;
            Ui.Ask = (title, fields) =>
            {
                if (lines == null) lines = fields.Select(f => f.Label).ToArray();
                filled = fields.FirstOrDefault(f => f.Name == "counted")?.Value ?? filled;
                return ask(title, fields);
            };
            try { await cashier.CountCash(); }
            finally { Ui.Ask = ask; }
            Assert.Equal(new[] { "Rs 5,000.00", "Rs 2,000.00", "Rs 1,000.00", "Rs 500.00", "Rs 100.00", "Rs 50.00",
                                 "Rs 20.00", "Rs 10.00", "Rs 5.00", "Rs 2.00", "Rs 1.00" }, lines);
            Assert.DoesNotContain("Rs 0.50", lines);
            Assert.DoesNotContain("Rs 0.25", lines);
            Assert.Equal("8688.00", filled);
            Assert.Null(cashier.ShiftId);
        });

        [Fact]
        public void Large_discount_asks_for_the_owner() => Sta(async () =>
        {
            var x = _t.Stock();
            var seller = await SignIn("assistant", "S1");
            var slip = await seller.Post<SlipResponse>("slips", new CreateSlipRequest
            { Lines = { new SlipLineRequest { ItemId = x.Item, BatchId = x.Batch, Qty = 4, UnitPriceCents = 2500 } } });

            var cashier = new CashierView(await SignIn("cashier", "C1"));
            var form = Host(cashier);
            await cashier.RefreshShift();
            Answer(("float", "0"));
            await cashier.OpenShift();
            cashier.SlipNo.Text = slip.SlipNo.ToLowerInvariant();
            await cashier.LoadSlip();
            cashier.DiscountType.SelectedItem = "percent";
            cashier.DiscountValue.Text = "20";
            cashier.DiscountReason.Text = "regular";
            cashier.Cash.Text = "80";

            Answer(("user", "owner"), ("pin", "0000"));
            await cashier.Pay();
            Assert.Contains("wrong", _errors.Single());
            Assert.NotNull(cashier.Slip);                   // nothing was lost, try again

            Answer(("user", "owner"), ("pin", TestService.Pins["owner"]));
            await cashier.Pay();
            Assert.Equal(8000, _t.Count("SELECT net_cents FROM bills"));
        });

        [Fact]
        public void Each_role_starts_on_its_own_screen() => Sta(async () =>
        {
            // owner, 2027-01-01: owner the dashboard, cashier the cashier menu, preparer goods received, assistant the sale
            async Task<Type> Start(string user)
            {
                var api = await SignIn(user);
                return MainForm.StartPage(api, MainForm.ViewsFor(api).ToList()).GetType();
            }
            Assert.Equal(typeof(DashboardView), await Start("owner"));
            Assert.Equal(typeof(CashierView), await Start("cashier"));
            Assert.Equal(typeof(SlipView), await Start("assistant"));
            Assert.Equal(typeof(DispenseView), await Start("pharmacist"));        // unchanged: the first screen of the menu

            // a preparer without stock rights has no goods received screen and gets the first screen of the menu
            Assert.Equal(typeof(SlipView), await Start("preparer"));
            _t.Sql("UPDATE users SET can_manage_stock=1 WHERE username='preparer'");
            Assert.Equal(typeof(GrnView), await Start("preparer"));
        });

        [Fact]
        public void Schedule_III_slip_asks_for_no_prescription() => Sta(async () =>
        {
            _t.Stock(schedule3: true, barcode: "555");
            Ui.Confirm = question => throw new Xunit.Sdk.XunitException("unexpected question: " + question);
            var slips = new SlipView(await SignIn("assistant", "S1"));
            var form = Host(slips);
            slips.Search.Text = "555";
            await slips.ScanOrPick();
            Assert.DoesNotContain(Find<Button>(slips), b => b.Text.Contains("prescription"));
            Assert.False(slips.HandleKey(Keys.F1));
            int infos = _infos.Count;
            await slips.Confirm();                      // an unexpected pop-up fails the test
            Assert.Equal(1, _t.Count("SELECT COUNT(*) FROM slips"));
            // the printed slip goes to the cashier with the customer: saving it shows no message to click away (owner, 2027-01-01)
            Assert.Equal(infos, _infos.Count);

            // the register stays as an optional record for the pharmacist and owner
            var register = new PrescriptionView(await SignIn("pharmacist", "P1"));
            var f2 = Host(register);
            Answer(("patient", "Test Patient"), ("age", "40"), ("doctor", "Dr A"), ("slmc", "123"));
            await register.New();
            register.Entries.Items[0].Selected = true;
            await register.Open();
            Assert.Contains("Test Patient", _infos.Last());
            Shot(f2, "6-prescriptions");
            Assert.Empty(_errors);
        });

        [Fact]
        public void Saving_without_a_shift_offers_to_start_one() => Sta(async () =>
        {
            var x = _t.Stock();
            var seller = await SignIn("assistant", "S1");
            var slip = await seller.Post<SlipResponse>("slips", new CreateSlipRequest
            { Lines = { new SlipLineRequest { ItemId = x.Item, BatchId = x.Batch, Qty = 1, UnitPriceCents = 2500 } } });
            var cashier = new CashierView(await SignIn("cashier", "C1"));
            var form = Host(cashier);
            cashier.SlipNo.Text = slip.SlipNo;
            await cashier.LoadSlip();
            cashier.Cash.Text = "25";

            var offered = new List<string>();
            Ui.Warn = (message, action) => { offered.Add(action); return false; };
            await cashier.Pay();                        // Cancel: nothing saved, the slip stays loaded
            Assert.Equal(0, _t.Count("SELECT COUNT(*) FROM bills"));
            Assert.NotNull(cashier.Slip);

            Ui.Warn = (message, action) => { offered.Add(action); return true; };
            Answer(("float", "1000"));
            await cashier.Pay();                        // Start shift: opens it, then saves
            Assert.Equal(new[] { "Start shift", "Start shift" }, offered);
            Assert.Equal(1, _t.Count("SELECT order_no FROM bills"));
            Assert.Equal(100000, _t.Count("SELECT opening_cash_cents FROM shifts"));
            Assert.Empty(_errors);
        });

        [Fact]
        public void Receipt_shows_logo_order_number_saving_and_barcode() => Sta(async () =>
        {
            var x = _t.Stock(qty: 20, price: 2037, discountBps: 2000);
            var owner = await SignIn("owner", "O1");
            foreach (var (key, value) in new[] { ("shop_address", "NO. 19, HETTIPOLA ROAD, KULIYAPITIYA."), ("shop_phone", "0372281340") })
                await owner.Put<Newtonsoft.Json.Linq.JObject>("settings/" + key, new UpdateSettingRequest { Value = value });
            var seller = await SignIn("assistant", "S1");
            var slip = await seller.Post<SlipResponse>("slips", new CreateSlipRequest
            { Lines = { new SlipLineRequest { ItemId = x.Item, BatchId = x.Batch, Qty = 10, UnitPriceCents = 2037 } } });
            Shot(Printing.Slip(slip), "2b-slip-ticket-logo");

            var cashier = new CashierView(await SignIn("cashier", "C1"));
            var form = Host(cashier);
            Answer(("float", "1000"));
            await cashier.OpenShift();
            cashier.SlipNo.Text = slip.SlipNo;
            await cashier.LoadSlip();
            cashier.DiscountType.SelectedItem = "percent";
            cashier.DiscountValue.Text = "20";
            cashier.DiscountReason.Text = "regular";
            cashier.Cash.Text = "200";
            await cashier.Pay();

            var receipt = _printed.Single().Doc;
            Assert.NotNull(receipt[0].Image);
            Assert.Contains(receipt, l => l.Left == "Order no 1" && l.Big);
            Assert.Contains(receipt, l => l.Left == "Tel: 0372281340");
            Assert.Contains(receipt, l => l.Left == "10 pieces");
            Assert.Contains(receipt, l => l.Left == "You saved Rs 40.74");
            var barcode = receipt.Single(l => l.Barcode != null).Barcode;
            Assert.Contains(receipt, l => l.Left == "Invoice no " + barcode);
            Assert.Contains("Order no 1", _infos.Last());
            Shot(receipt, "4b-receipt-saving");
            Shot(form, "3c-cashier-saved");
            Shot(Printing.CreditVoucher(new CreditNoteResponse { CnNo = "CN000001", TotalCents = 2037 }, "Returned", "owner"), "9b-credit-voucher");
            Assert.Empty(_errors);
        });

        [Fact]
        public void Goods_received_returns_and_cancel() => Sta(async () =>
        {
            var owner = await SignIn("owner", "O1");

            var grn = new GrnView(owner);
            var f1 = Host(grn);
            Answer(("name", "Lanka Distributors"));
            await grn.NewSupplier();
            Answer(("code", "PCM500"), ("name", "Paracetamol 500mg"), ("barcode", "4791111"), ("pack", "10"));
            await grn.NewItem();
            grn.InvoiceNo.Text = "INV-9";
            grn.Gross.Text = grn.InvoiceValue.Text = "210";
            Line(("batch", "A1"), ("expiry", TestService.Date(20)), ("received", "100"), ("cost", "2.10"), ("sell", "3.25"));
            await grn.AddLine();
            Shot(f1, "7-goods-received");
            await grn.Save();
            Assert.Equal(100, _t.Count("SELECT remaining_qty FROM batches"));

            var expiry = new ExpiryView(owner);
            var f2 = Host(expiry);
            await expiry.LoadData();
            Assert.Equal(1, expiry.Batches.Items.Count);
            Shot(f2, "8-expiring");

            var returns = new CreditNoteView(owner);
            var f3 = Host(returns);
            returns.Item.Text = "PCM500";
            Answer(("qty", "2"));
            await returns.AddWithoutBill();
            returns.Reason.Text = "unopened";
            Shot(f3, "9-returns");
            await returns.Issue();
            Assert.Equal(650, _t.Count("SELECT total_cents FROM credit_notes"));

            var counter = await SignIn("cashier", "C1");
            var item = (int)_t.Count("SELECT id FROM items");
            await OpenShift(counter);
            var batch = (int)_t.Count("SELECT id FROM batches");
            var slip = await counter.Post<SlipResponse>("slips", new CreateSlipRequest
            { Lines = { new SlipLineRequest { ItemId = item, BatchId = batch, Qty = 5, UnitPriceCents = 325 } } });
            var bill = await counter.Post<BillResponse>("bills", new CreateBillRequest
            { SlipId = slip.Id, Type = "retail", Payments = { new PaymentRequest { Method = "cash", AmountCents = 1625 } } });

            var reports = new ReportView(owner);
            var f4 = Host(reports);
            await reports.LoadData();
            Assert.Contains("Net       Rs 16.25", reports.Summary.Text);
            reports.BillNo.Text = bill.BillNo;
            Answer(("reason", "wrong item"), ("stock", "1"));
            await reports.CancelBill();
            Assert.Equal(1, _t.Count("SELECT COUNT(*) FROM bills WHERE status='cancelled'"));
            await reports.BackUp();
            Shot(f4, "10-reports");
            Assert.Empty(_errors);
        });

        [Fact]
        public void Report_charts_filters_and_export() => Sta(async () =>
        {
            var owner = await SignIn("owner", "O1");
            var reports = new ReportView(owner);
            var f = Host(reports);
            await reports.LoadData();
            Assert.Equal("No sales in this period", reports.Chart.Message);
            Shot(f, "18-reports-empty");

            // a fortnight of takings, large enough to test the tiles for width
            var names = new[] { "Paracetamol 500mg tablets", "Amoxicillin 250mg capsules", "Cetirizine 10mg", "Omeprazole 20mg", "Metformin 500mg", "Salbutamol inhaler" };
            var stock = names.Select((name, i) =>
            {
                var s = _t.Stock(qty: 500, price: 1000000 * (i + 1), expiryDays: 20 + i * 45);
                _t.Sql($"UPDATE items SET name='{name}' WHERE id={s.Item}");
                return s;
            }).ToArray();
            var cashier = await SignIn("cashier", "C1");
            var assistant = await SignIn("assistant", "A1");
            await OpenShift(cashier);
            await OpenShift(owner);
            var methods = new[] { "cash", "card", "lankaQR", "cash", "transfer", "cash", "cheque" };
            for (int i = 0; i < 14; i++)
            {
                var s = stock[i % stock.Length];
                long price = 1000000 * (i % stock.Length + 1);
                int qty = 1 + i % 4;
                var slip = await assistant.Post<SlipResponse>("slips", new CreateSlipRequest
                { Lines = { new SlipLineRequest { ItemId = s.Item, BatchId = s.Batch, Qty = qty, UnitPriceCents = price } } });
                var bill = await (i % 3 == 0 ? owner : cashier).Post<BillResponse>("bills", new CreateBillRequest
                { SlipId = slip.Id, Type = "retail", Payments = { new PaymentRequest { Method = methods[i % methods.Length], AmountCents = price * qty, CardCompany = "Visa" } } });
                _t.Sql($"UPDATE bills SET paid_at=datetime('now','-{13 - i} days') WHERE id={bill.Id}");
            }

            reports.Period.SelectedIndex = 3;       // this month
            await reports.Pending;
            reports.Period.SelectedIndex = 5;       // custom
            await reports.Pending;
            reports.From.Value = DateTime.Today.AddDays(-13);
            await reports.Pending;
            reports.To.Value = DateTime.Today;
            await reports.LoadData();
            Assert.Equal("14", reports.BillCount.Text);
            Assert.Equal(14, reports.Chart.PointCount);
            Assert.Equal(14, reports.Table.Items.Count);
            Shot(f, "19-reports-column");
            reports.ChartType.SelectedItem = ReportChartKind.Line;
            Assert.Equal(ReportChartKind.Line, reports.Chart.Kind);
            Shot(f, "20-reports-line");
            reports.ChartType.SelectedItem = ReportChartKind.Area;
            Shot(f, "21-reports-area");

            async Task Open(string tab, string shot)
            {
                reports.Tabs.Current = tab;
                await reports.ShowTab();
                Application.DoEvents();
                Shot(f, shot);
            }
            await Open("method", "22-reports-method-bar");
            reports.ChartType.SelectedItem = ReportChartKind.Doughnut;
            Assert.Equal(ReportChartKind.Doughnut, reports.Chart.Kind);
            Assert.Equal(5, reports.Chart.PointCount);          // cheque is folded into "Other"
            Shot(f, "23-reports-method-doughnut");
            await Open("staff", "24-reports-staff");
            Assert.Equal(2, reports.Table.Items.Count);
            await Open("items", "25-reports-items");
            Assert.Equal(6, reports.Chart.PointCount);
            await Open("stock", "26-reports-stock");
            Assert.Equal(13, reports.Table.Items.Count);

            var file = Path.Combine(_t.DataDir, "export.csv");
            ReportView.PickFile = _ => file;
            await Open("items", "25-reports-items");
            reports.Export();
            var csv = File.ReadAllLines(file);
            Assert.Equal(7, csv.Length);
            Assert.Equal("Item,Quantity,\"Net, Rs\",\"Cost, Rs\",\"Profit, Rs\",Margin %", csv[0]);

            // the smallest window: every headline figure still fits its own tile
            f.ClientSize = new Size(784, 525);
            await Open("", "27-reports-small");
            await Open("staff", "28-reports-small-staff");
            await Open("day", "29-reports-small-day");
            await Open("", "27-reports-small");
            foreach (var figure in new[] { reports.NetSales, reports.BillCount, reports.AverageBill, reports.Discounts, reports.Returns })
                Assert.True(TextRenderer.MeasureText(figure.Text, figure.Font).Width <= figure.Width, figure.Text + " does not fit");
            Assert.Empty(_errors);
        });

        [Fact]
        public void Medicine_sales_screen_filters_charts_and_exports() => Sta(async () =>
        {
            var names = new[] { "Paracetamol 500mg tablets", "Amoxicillin 250mg capsules", "Cetirizine 10mg", "Omeprazole 20mg", "Metformin 500mg", "Salbutamol inhaler" };
            var stock = names.Select((name, i) =>
            {
                var s = _t.Stock(qty: 500, price: 10000000 * (i + 1));
                _t.Sql($"UPDATE items SET name='{name}', generic_name='Generic of {name}', manufacturer='State Pharmaceuticals Manufacturing Corporation', rack_location='A{i % 2 + 1}' WHERE id={s.Item}");
                return s;
            }).ToArray();
            var cashier = await SignIn("cashier", "C1");
            await OpenShift(cashier);
            var assistant = await SignIn("assistant", "A1");
            for (int i = 0; i < 14; i++)
            {
                var s = stock[i % 5];                   // the sixth is never sold
                long price = 10000000 * (i % 5 + 1);
                int qty = 1 + i % 4;
                var slip = await assistant.Post<SlipResponse>("slips", new CreateSlipRequest
                { Lines = { new SlipLineRequest { ItemId = s.Item, BatchId = s.Batch, Qty = qty, UnitPriceCents = price } } });
                var bill = await cashier.Post<BillResponse>("bills", new CreateBillRequest
                { SlipId = slip.Id, Type = "retail", Payments = { new PaymentRequest { Method = "cash", AmountCents = price * qty } } });
                _t.Sql($"UPDATE bills SET paid_at=datetime('now','-{13 - i} days') WHERE id={bill.Id}");
            }

            // marked after the sales, which would otherwise need a prescription
            _t.Sql($"UPDATE items SET is_schedule3=1 WHERE id={stock[1].Item}");

            var view = new MedicineSalesView(await SignIn("owner", "O1"));
            var f = Host(view);
            view.Period.SelectedIndex = 5;          // custom
            await view.Pending;
            view.From.Value = DateTime.Today.AddDays(-13);
            await view.Pending;
            await view.LoadData();
            Application.DoEvents();
            Assert.Equal("5", view.MedicinesSold.Text);
            Assert.Equal("33", view.UnitsSold.Text);
            Assert.Equal(6, view.Table.Items.Count);
            Assert.Equal(14, view.Chart.PointCount);
            Assert.Equal(2, view.Supplier.Items.Count);
            Shot(f, "40-medicine-sales");

            void Fits()
            {
                Application.DoEvents();
                foreach (var figure in new[] { view.MedicinesSold, view.UnitsSold, view.NetSales })
                    Assert.True(TextRenderer.MeasureText(figure.Text, figure.Font).Width <= figure.Width, figure.Text + " does not fit");
                foreach (var column in new[] { "Units", "Returned", "Net, Rs", "Profit, Rs", "Cost, Rs", "Bills", "Avg/day", "In stock", "Last sold" })
                    WholeFigures(view.Table, column);
                // the name and the figures up to Last sold need no sideways scrolling
                Assert.True(view.Table.Columns.Cast<ColumnHeader>().Take(7).Sum(c => c.Width) <= view.Table.ClientSize.Width, "Last sold is out of view");
                var head = view.AllMedicines.Parent.Controls.Cast<Control>().Where(c => c.Visible).ToList();
                foreach (var a in head)
                {
                    Assert.True(a.Right <= a.Parent.Width, a.Text + " is cut off");
                    Assert.DoesNotContain(head, b => b != a && a.Bounds.IntersectsWith(b.Bounds));
                }
            }
            Fits();

            // clicking a medicine shows its own chart; "All medicines" goes back
            var chosen = view.Table.Items.Cast<ListViewItem>().Single(r => r.Text == names[0]);
            chosen.Selected = true;
            await view.Pending;
            Assert.True(view.AllMedicines.Visible);
            Assert.Contains(names[0], view.Note.Text);
            Assert.Equal(6, view.Table.Items.Count);
            Shot(f, "41-medicine-sales-one");
            view.Measure.SelectedIndex = 1;
            view.GroupBy.SelectedIndex = 2;         // month: the chosen medicine stays chosen
            await view.Pending;
            Assert.Contains(names[0], view.Note.Text);
            Assert.Equal("Export by month", view.ExportByPeriod.Text);
            Shot(f, "42-medicine-sales-one-month");

            f.ClientSize = new Size(784, 525);
            Fits();
            Assert.True(view.Chart.Height >= 100, "chart is " + view.Chart.Height + " px high");
            Assert.True(view.Table.Height >= 80, "table is " + view.Table.Height + " px high");
            Shot(f, "43-medicine-sales-small-one");
            view.AllMedicines.PerformClick();
            Assert.False(view.AllMedicines.Visible);
            Assert.Empty(view.Table.SelectedItems);
            view.Measure.SelectedIndex = 0;
            view.GroupBy.SelectedIndex = 0;
            await view.Pending;
            Fits();
            Shot(f, "44-medicine-sales-small");

            var file = Path.Combine(_t.DataDir, "medicines.csv");
            ReportView.PickFile = _ => file;
            await view.ExportTable();
            var csv = File.ReadAllLines(file);
            Assert.Equal(7, csv.Length);
            Assert.Equal("Code,Medicine,Generic name,Manufacturer,Units,Returned,\"Net, Rs\",\"Cost, Rs\",\"Profit, Rs\",Margin %,Bills,Avg/day,In stock,Last sold", csv[0]);
            await view.ExportPivot();
            var pivot = File.ReadAllLines(file);
            Assert.Equal(7, pivot.Length);
            Assert.Equal(2 + 14 + 1, pivot[0].Split(',').Length);
            Assert.EndsWith(DateTime.Today.ToString("yyyy-MM-dd") + ",Total", pivot[0]);

            view.Show.SelectedIndex = 2;            // not selling
            await view.Pending;
            Assert.Equal(names[5], Assert.Single(view.Table.Items.Cast<ListViewItem>()).Text);
            Assert.Equal("No sales in this period", view.Chart.Message);
            Shot(f, "45-medicine-sales-small-not-selling");
            view.Show.SelectedIndex = 0;
            await view.Pending;
            view.Schedule3.Checked = true;
            await view.Pending;
            Assert.Equal(names[1], Assert.Single(view.Table.Items.Cast<ListViewItem>()).Text);
            view.Schedule3.Checked = false;
            await view.Pending;
            view.Search.Text = "metfor";
            await view.LoadData();
            Assert.Equal(names[4], Assert.Single(view.Table.Items.Cast<ListViewItem>()).Text);
            Assert.Empty(_errors);
        });

        [Fact]
        public void Owner_manages_users_and_settings() => Sta(async () =>
        {
            var owner = await SignIn("owner", "O1");
            var users = new UserView(owner);
            var f1 = Host(users);
            Answer(("username", "nimal"), ("name", "Nimal"), ("role_cashier", "1"), ("pin", "4321"));
            await users.New();
            Assert.Equal(6, users.Users.Items.Count);
            users.Users.Items[5].Selected = true;
            Answer(("active", ""));
            await users.Edit();
            Assert.Equal(0, _t.Count("SELECT active FROM users WHERE username='nimal'"));
            Shot(f1, "11-users");

            var settings = new SettingsView(owner);
            var f2 = Host(settings);
            await settings.LoadData();
            settings.Settings.Items.Cast<ListViewItem>().Single(i => (string)((Newtonsoft.Json.Linq.JToken)i.Tag)["key"] == "slip_expiry_minutes").Selected = true;
            Answer(("value", "45"));
            await settings.Change();
            Assert.Equal(1, _t.Count("SELECT COUNT(*) FROM settings WHERE key='slip_expiry_minutes' AND value='45'"));
            Shot(f2, "12-settings");
            Assert.Empty(_errors);
        });

        [Fact]
        public void Dashboard_items_bills_and_cart_buttons() => Sta(async () =>
        {
            var x = _t.Stock(qty: 10, price: 2550, barcode: "4790001");
            var low = _t.Stock(qty: 2);
            _t.Sql($"UPDATE items SET min_stock=5 WHERE id={low.Item}");
            _t.Stock(qty: 4, expiryDays: -3);
            _t.Stock(qty: 8, expiryDays: 12);

            var slips = new SlipView(await SignIn("cashier", "S1"));
            var f0 = Host(slips);
            slips.Search.Text = "4790001";
            await slips.ScanOrPick();
            await slips.Change(slips.Lines.Single(), 1);
            await slips.Change(slips.Lines.Single(), 1);
            await slips.Change(slips.Lines.Single(), -1);
            Assert.Equal(2, slips.Lines.Single().Qty);
            Assert.Equal("Total Rs 51.00", slips.Total.Text);
            Shot(f0, "13-cart-buttons");
            // a real click on the "+" and then the "-" drawn in the quantity cell
            var cell = slips.Cart.Items[0].SubItems[4].Bounds;
            slips.CartClicked(new Point(cell.Left + cell.Width / 2 + 18, cell.Top + cell.Height / 2));
            await slips.Pending;
            Assert.Equal(3, slips.Lines.Single().Qty);
            cell = slips.Cart.Items[0].SubItems[4].Bounds;
            slips.CartClicked(new Point(cell.Left + cell.Width / 2 - 18, cell.Top + cell.Height / 2));
            await slips.Pending;
            Assert.Equal(2, slips.Lines.Single().Qty);
            await slips.Change(slips.Lines.Single(), -1);
            await slips.Change(slips.Lines.Single(), -1);
            Assert.Empty(slips.Lines);

            var counter = await SignIn("cashier", "C1");
            var slip = await counter.Post<SlipResponse>("slips", new CreateSlipRequest
            { Lines = { new SlipLineRequest { ItemId = x.Item, BatchId = x.Batch, Qty = 3, UnitPriceCents = 2550 } } });
            await OpenShift(counter);
            await counter.Post<BillResponse>("bills", new CreateBillRequest
            { SlipId = slip.Id, Type = "retail", Payments = { new PaymentRequest { Method = "cash", AmountCents = 7650 } } });

            var owner = await SignIn("owner", "O1");
            var dash = new DashboardView(owner);
            var f1 = Host(dash);
            var went = "";
            dash.Navigate += (title, filter) => went = title + ":" + filter;
            await dash.LoadData();
            Assert.Equal("76.50", dash.Sales.Text);
            Assert.Equal("1", dash.Stock.Text);
            Assert.Equal("1", dash.Expiry.Text);
            Assert.Equal(1, dash.Low.Items.Count);
            Assert.Equal(2, dash.Expiring.Items.Count);
            Assert.Equal(1, dash.Latest.Items.Count);
            Shot(f1, "14-dashboard");

            var items = new ItemsView(owner);
            var f2 = Host(items);
            await items.LoadData();
            Assert.Equal(4, items.List.Items.Count);
            Assert.Equal("1-4 of 4", items.Range.Text);
            Shot(f2, "15-items");
            items.Choose("low");
            await items.LoadData();
            Assert.Equal(1, items.List.Items.Count);

            var bills = new BillsView(owner);
            var f3 = Host(bills);
            await bills.LoadData();
            bills.List.Items[0].Selected = true;
            await bills.Reprint();
            Assert.Contains(_printed.Last().Doc, l => l.Left == "*** COPY ***");
            await bills.Details();
            Assert.Contains("Net Rs: 76.50", _infos.Last());
            Shot(f3, "16-bills");

            var settings = new SettingsView(owner);
            var f4 = Host(settings);
            await settings.LoadData();
            Shot(f4, "17-settings");
            settings.Sections.Single(b => b.Text == "Receipt").PerformClick();
            Assert.Equal(6, settings.Settings.Items.Count);      // shop details, heading, footer
            Assert.Empty(_errors);
        });

        [Fact]
        public void Keypad_types_into_the_chosen_payment_box() => Sta(async () =>
        {
            var cashier = new CashierView(await SignIn("cashier", "C1"));
            var form = Host(cashier);
            foreach (var key in new[] { "1", "2", "00", ".", "5", "0", "7" }) cashier.Press(key);
            Assert.Equal("1200.50", cashier.Cash.Text);             // no third decimal
            cashier.Press("back");
            Assert.Equal("1200.5", cashier.Cash.Text);
            cashier.Press("clear");
            Assert.Equal("", cashier.Cash.Text);

            Find<FlatButton>(cashier).Single(b => b.Text == "Card").PerformClick();
            cashier.Press("9");
            Assert.Equal("9", cashier.Other.Text);
            Assert.Equal("", cashier.Cash.Text);
            Assert.Equal("card", cashier.Method.SelectedItem);
            Shot(form, "3b-cashier-card");

            // the keypad follows the box last clicked into
            cashier.CardLast4.Focus();
            foreach (var key in new[] { "0", "0", "4", ".", "2", "7" }) cashier.Press(key);
            Assert.Equal("0042", cashier.CardLast4.Text);
            cashier.Reference.Focus();
            cashier.Press("8");
            Assert.Equal("8", cashier.Reference.Text);
            cashier.DiscountValue.Focus();
            cashier.Press("5");
            Assert.Equal("5", cashier.DiscountValue.Text);
            Assert.Equal("9", cashier.Other.Text);
            cashier.Cash.Focus();
            cashier.Press("1");
            Assert.Equal("1", cashier.Cash.Text);
        });

        [Fact]
        public void Settings_form_saves_changes_and_the_counter_printer() => Sta(async () =>
        {
            var was = PrinterChoice.FilePath;
            PrinterChoice.FilePath = Path.Combine(Path.GetTempPath(), "madara-printer-" + Guid.NewGuid().ToString("N"), "printer.txt");
            try
            {
                var settings = new SettingsView(await SignIn("owner", "O1"));
                var form = Host(settings);
                await settings.LoadData();
                settings.Inputs["slip_expiry_minutes"].Text = "30";
                settings.Sections.Single(b => b.Text == "Printer").PerformClick();
                Assert.Equal("", settings.Printers.First().Tag);     // the Windows default is always offered
                settings.Printers.First().Checked = true;
                Shot(form, "18-settings-printer");
                await settings.Save();
                Assert.Equal(1, _t.Count("SELECT COUNT(*) FROM settings WHERE key='slip_expiry_minutes' AND value='30'"));
                Assert.Equal("", PrinterChoice.Load());
                Assert.True(File.Exists(PrinterChoice.FilePath));
                Assert.Empty(_errors);
            }
            finally
            {
                var folder = Path.GetDirectoryName(PrinterChoice.FilePath);
                if (Directory.Exists(folder)) Directory.Delete(folder, true);
                PrinterChoice.FilePath = was;
            }
        });

        private static IEnumerable<T> Find<T>(Control root) where T : Control
            => root.Controls.Cast<Control>().SelectMany(c => (c is T match ? new[] { match } : new T[0]).Concat(Find<T>(c)));

        [Fact]
        public void Login_screen_draws() => Sta(async () =>
        {
            var login = new LoginForm(new ClientConfig()) { StartPosition = FormStartPosition.Manual, Location = new Point(-4000, -4000), ShowInTaskbar = false };
            login.Show();
            Shot(login, "0-login");
            login.Close();
            await Task.CompletedTask;
        });

        [Theory]
        [InlineData("assistant", "Slip,Returns,Labels,Customers,Attendance")]
        // owner's rule: only the owner and chosen staff add products and receive goods
        [InlineData("preparer", "Slip,Labels,Items,Stock count,Reorder,Suppliers,Expiring,Cheques and banking,Attendance")]
        [InlineData("cashier", "Slip,Cashier,Returns,Bills,Claim bills,Customers,Accounts,Attendance")]
        [InlineData("pharmacist", "Dispense,Bills,Claim bills,Labels,Customers,Accounts,Items,Stock count,Expiring,Prescriptions,Attendance")]
        [InlineData("owner", "Dashboard,Slip,Cashier,Dispense,Returns,Bills,Claim bills,Labels,Customers,Accounts,Items,Stock adjustment,Stock count,Goods received,Purchase orders,Reorder,Price update,Suppliers,Expiring,Prescriptions,Cheques and banking,Attendance,Targets,Reports,Medicine sales,Users,Settings,Messages")]
        public void Each_role_gets_its_own_tabs(string role, string tabs) => Sta(async () =>
        {
            var api = await SignIn(role);
            Assert.Equal(tabs, string.Join(",", MainForm.ViewsFor(api).Select(v => v.Title)));
            var main = new MainForm(api) { StartPosition = FormStartPosition.Manual, Location = new Point(-4000, -4000), ShowInTaskbar = false };
            main.Show();
            for (int i = 0; i < 100; i++) { await Task.Delay(5); }      // let the first tab load
            Shot(main, "main-" + role);
            main.Close();
            Assert.Empty(_errors);
        });
    }

    public class MoneyAndBarcodeTests
    {
        [Theory]
        [InlineData("1250", 125000)] [InlineData("1,250.50", 125050)] [InlineData("0.01", 1)] [InlineData(" .5 ", 50)] [InlineData("19.99", 1999)]
        public void Money_parses_exactly(string text, long cents)
        {
            Assert.True(Money.TryParse(text, out long got));
            Assert.Equal(cents, got);
        }

        [Theory]
        [InlineData("")] [InlineData("-1")] [InlineData("1.005")] [InlineData("1e3")] [InlineData("abc")] [InlineData("99999999999999999999")]
        public void Money_rejects_bad_text(string text) => Assert.False(Money.TryParse(text, out _));

        [Fact]
        public void Code39_matches_published_patterns()
        {
            string Show(char c) => new string(Code39.Pattern(c).Select(w => w ? 'w' : 'n').ToArray());
            Assert.Equal("nwnnwnwnn", Show('*'));
            Assert.Equal("wnnwnnnnw", Show('1'));
            Assert.Equal("nnnwwnwnn", Show('0'));
            Assert.Equal("wnnnnwnnw", Show('A'));
            Assert.Equal("nnwnnnwwn", Show('S'));
            Assert.Equal("nnwnnnnww", Show('L'));
            var all = "ABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789-. *".Select(Show).ToList();
            Assert.Equal(all.Count, all.Distinct().Count());
            Assert.All(all, p => Assert.Equal(3, p.Count(ch => ch == 'w')));
            Assert.Throws<ArgumentException>(() => Code39.Pattern('#'));
        }
    }
}
