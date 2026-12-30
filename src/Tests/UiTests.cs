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
    public sealed class UiTests : IDisposable
    {
        private readonly TestService _t = new TestService();
        private readonly List<string> _errors = new List<string>(), _infos = new List<string>();
        private readonly List<(string Title, List<PrintLine> Doc)> _printed = new List<(string, List<PrintLine>)>();
        private readonly Queue<Dictionary<string, string>> _answers = new Queue<Dictionary<string, string>>();
        private static readonly string Shots = Environment.GetEnvironmentVariable("MADARA_SHOTS");

        public UiTests()
        {
            Ui.Error = _errors.Add;
            Ui.Info = _infos.Add;
            Ui.Confirm = _ => true;
            Ui.Ask = (title, fields) =>
            {
                Assert.True(_answers.Count > 0, "unexpected pop-up: " + title);
                var given = _answers.Dequeue();
                return fields.ToDictionary(f => f.Name, f => given.TryGetValue(f.Name, out var v) ? v : f.Value);
            };
            Printing.Print = (title, doc) => _printed.Add((title, doc));
        }

        public void Dispose() => _t.Dispose();

        private void Answer(params (string, string)[] values) => _answers.Enqueue(values.ToDictionary(v => v.Item1, v => v.Item2));

        /// <summary>Runs on an STA thread with a message loop, as the screens do in the shop.</summary>
        private static void Sta(Func<Task> body)
        {
            Exception failure = null;
            var thread = new Thread(() =>
            {
                try
                {
                    SynchronizationContext.SetSynchronizationContext(new WindowsFormsSynchronizationContext());
                    var task = body();
                    while (!task.IsCompleted) { Application.DoEvents(); Thread.Sleep(2); }
                    task.GetAwaiter().GetResult();
                }
                catch (Exception ex) { failure = ex; }
            });
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            Assert.True(thread.Join(TimeSpan.FromSeconds(60)), "screen test hung");
            if (failure != null) throw new Xunit.Sdk.XunitException(failure.ToString());
        }

        private async Task<Api> SignIn(string user, string station = "T1")
        {
            var api = new Api(_t.Url, station);
            await api.Login(user, TestService.Pins[user]);
            return api;
        }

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
            var counts = new long[] { 500000, 200000, 100000, 50000, 10000, 5000, 2000, 1000, 500, 200, 100, 50, 25 }
                .Select(n => (n.ToString(), "")).ToArray();
            counts[2] = ("100000", "1");            // one Rs 1,000 note
            counts[12] = ("25", "4");               // four 25 cent coins
            Answer(counts);
            Answer(("counted", "1001"), ("notes", ""));
            string filled = null;
            var ask = Ui.Ask;
            Ui.Ask = (title, fields) => { filled = fields.FirstOrDefault(f => f.Name == "counted")?.Value ?? filled; return ask(title, fields); };
            try { await cashier.CountCash(); }
            finally { Ui.Ask = ask; }
            Assert.Equal("1001.00", filled);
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
        public void Schedule_III_slip_records_the_prescription() => Sta(async () =>
        {
            _t.Stock(schedule3: true, barcode: "555");
            var slips = new SlipView(await SignIn("assistant", "S1"));
            var form = Host(slips);
            slips.Search.Text = "555";
            await slips.ScanOrPick();
            Answer(("patient", "Test Patient"), ("age", "40"), ("doctor", "Dr A"), ("slmc", "123"), ("dose0", "1 bd"), ("days0", "5"));
            await slips.Confirm();
            Assert.Equal(1, _t.Count("SELECT COUNT(*) FROM slips WHERE prescription_id IS NOT NULL"));

            var register = new PrescriptionView(await SignIn("pharmacist", "P1"));
            var f2 = Host(register);
            await register.Search();
            register.Entries.Items[0].Selected = true;
            await register.Open();
            Assert.Contains("Test Patient", _infos.Last());
            Shot(f2, "6-prescriptions");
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
            Answer(("batch", "A1"), ("expiry", TestService.Date(20)), ("received", "100"), ("cost", "2.10"), ("sell", "3.25"));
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
        public void Owner_manages_users_and_settings() => Sta(async () =>
        {
            var owner = await SignIn("owner", "O1");
            var users = new UserView(owner);
            var f1 = Host(users);
            Answer(("username", "nimal"), ("name", "Nimal"), ("role", "cashier"), ("pin", "4321"));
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
            Assert.Contains("Net Rs 76.50", _infos.Last());
            Shot(f3, "16-bills");

            var settings = new SettingsView(owner);
            var f4 = Host(settings);
            await settings.LoadData();
            Shot(f4, "17-settings");
            settings.Sections.Single(b => b.Text == "Receipt").PerformClick();
            Assert.Equal(2, settings.Settings.Items.Count);
            Assert.Empty(_errors);
        });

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
        [InlineData("assistant", "Slip,Returns,Prescriptions")]
        [InlineData("preparer", "Slip,Items,Goods received,Expiring,Prescriptions")]
        [InlineData("cashier", "Slip,Cashier,Returns,Bills")]
        [InlineData("pharmacist", "Dispense,Bills,Items,Expiring,Prescriptions")]
        [InlineData("owner", "Dashboard,Cashier,Dispense,Returns,Bills,Items,Goods received,Expiring,Prescriptions,Reports,Users,Settings")]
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
