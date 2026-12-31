using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using Madara.Client;
using Madara.Client.Payments;
using Madara.Client.Views;
using Madara.Shared;
using Xunit;

namespace Madara.Tests
{
    public sealed partial class UiTests
    {
        private static void Press(Madara.Client.View view, Keys key) => Assert.True(view.HandleKey(key), key + " does nothing on " + view.Title);

        [Fact]
        public void Customers_screen_records_consent_sets_pay_later_shows_history_and_removes() => Sta(async () =>
        {
            var x = _t.Stock(qty: 20);
            var owner = await SignIn("owner", "O1");
            var view = new CustomersView(owner);
            var f = Host(view);
            await view.LoadData();
            Assert.Equal("No customers yet. Press F2 to add one.", view.Count.Text);
            Shot(f, "c01-customers-empty");

            Answer(("name", "Kamal Perera"), ("phone", "0771234567"));
            await view.New();
            Assert.Equal("Ask the customer and tick what they agree to.", _errors.Single());
            _errors.Clear();
            Answer(("name", "Kamal Perera"), ("phone", "0771234567"), ("history", "1"), ("promo", "1"));
            Press(view, Keys.F2);
            await view.Pending;
            var row = view.Customers.Items[0];
            Assert.Equal(("Kamal Perera", "history, offers", "0.00"), (row.Text, row.SubItems[2].Text, row.SubItems[5].Text));

            Answer(("credit", "1"), ("limit", "500"), ("tier", "preferred"));
            await view.OwnerSettings();
            Assert.Equal("500.00", view.Customers.Items[0].SubItems[4].Text);
            Assert.Equal(1, _t.Count("SELECT COUNT(*) FROM customers WHERE credit_allowed=1 AND credit_limit_cents=50000 AND tier='preferred'"));

            var cashier = await SignIn("cashier", "C1");
            await OpenShift(cashier);
            int id = (int)_t.Count("SELECT id FROM customers");
            var slip = await cashier.Post<SlipResponse>("slips", new CreateSlipRequest
            { CustomerId = id, Lines = { new SlipLineRequest { ItemId = x.Item, BatchId = x.Batch, Qty = 2, UnitPriceCents = 2500 } } });
            await cashier.Post<BillResponse>("bills", new CreateBillRequest { SlipId = slip.Id, Payments = { new PaymentRequest { Method = "cash", AmountCents = 5000 } } });

            view.Pick(id);
            Press(view, Keys.F5);
            await view.Pending;
            Assert.Equal("Kamal Perera: 1 of 1 bill(s)", view.Bought.Text);
            Assert.Equal("50.00", view.History.Items[0].SubItems[4].Text);
            Shot(f, "c02-customers-history");
            f.ClientSize = new Size(784, 525);
            Shot(f, "c02b-customers-small");
            Assert.Empty(_errors);
        });

        [Fact]
        public void Customers_screen_edits_and_removes_personal_data() => Sta(async () =>
        {
            int id = CustomerTests.Customer(_t, "Old Name", "0701111111");
            var view = new CustomersView(await SignIn("owner", "O1"));
            var f = Host(view);
            await view.LoadData();
            view.Pick(id);
            Answer(("name", "New Name"));
            await view.Edit();
            Assert.Equal("New Name", view.Customers.Items[0].Text);
            view.Pick(id);
            await view.Anonymise();
            Assert.Equal("Removed customer", view.Customers.Items[0].Text);
            Assert.Equal("removed", view.Customers.Items[0].SubItems[2].Text);
            Assert.Empty(_errors);

            var assistant = new CustomersView(await SignIn("assistant", "A1"));
            var f2 = Host(assistant);
            await assistant.LoadData();
            Assert.False(assistant.HandleKey(Keys.F5));
            Assert.False(assistant.HandleKey(Keys.F6));
        });

        [Fact]
        public void Sale_and_cashier_carry_the_customer_and_pay_later_respects_the_limit() => Sta(async () =>
        {
            var x = _t.Stock(qty: 20, barcode: "4790001");
            int id = CustomerTests.Customer(_t, "Family Member", "0771234567", limit: 4000);
            _t.Sql("UPDATE customers SET tier='preferred'");

            var sale = new SlipView(await SignIn("assistant", "A1"));
            var f = Host(sale);
            sale.Search.Text = "4790001";
            await sale.ScanOrPick();
            sale.Customer.Box.Text = "077 123 4567";
            await sale.Confirm();
            Assert.Contains("Press Enter in the customer box", _errors.Single());
            _errors.Clear();
            Press(sale, Keys.Control | Keys.U);
            await sale.Customer.Find();
            Assert.Equal("Family Member", sale.Customer.Box.Text);
            Assert.Contains(sale.Customer.Panel.Controls.OfType<Label>(), l => l.Text == "Preferred - usual discount 5%");
            Shot(f, "c10-sale-customer");
            f.ClientSize = new Size(800, 580);
            Shot(f, "c10b-sale-customer-small");
            await sale.Confirm();
            Assert.Null(sale.Customer.Chosen);
            Assert.Equal(id, _t.Count("SELECT customer_id FROM slips"));

            var cashier = new CashierView(await SignIn("cashier", "C1"));
            var f1 = Host(cashier);
            await OpenShift(await SignIn("cashier", "C1"));
            await cashier.RefreshShift();
            cashier.SlipNo.Text = _t.Sql(c => Madara.Service.Db.Text(c, "SELECT slip_no FROM slips"));
            await cashier.LoadSlip();
            Assert.Equal("Family Member", cashier.Customer.Box.Text);
            Assert.Contains("Owes Rs 0.00 of 40.00", cashier.Customer.Info.Text);
            Press(cashier, Keys.F7);
            Assert.Equal("credit", cashier.Method.SelectedItem);
            Assert.Equal("25.00", cashier.Other.Text);
            Shot(f1, "c11-cashier-pay-later");
            f1.ClientSize = new Size(800, 580);
            Shot(f1, "c11b-cashier-pay-later-small");
            await cashier.Pay();
            Assert.Empty(_errors);
            Assert.Equal(2500, _t.Count("SELECT SUM(amount_cents) FROM customer_ledger"));

            // 25.00 more would pass the limit of 40.00; with no customer it cannot be pay later at all
            var second = await (await SignIn("assistant", "A1")).Post<SlipResponse>("slips", new CreateSlipRequest
            { Lines = { new SlipLineRequest { ItemId = x.Item, BatchId = x.Batch, Qty = 1, UnitPriceCents = 2500 } } });
            cashier.SlipNo.Text = second.SlipNo;
            await cashier.LoadSlip();
            Press(cashier, Keys.F7);
            await cashier.Pay();
            Assert.Contains("Choose the customer", _errors.Single());
            _errors.Clear();
            cashier.Customer.Box.Text = "family";
            await cashier.Customer.Find();
            Press(cashier, Keys.F5);
            await cashier.Pending;
            Assert.Contains("over the pay later limit", _errors.Single());
            Assert.Equal(1, _t.Count("SELECT COUNT(*) FROM bills"));
        });

        [Fact]
        public void Cashier_uses_points_and_adds_a_new_customer_at_the_counter() => Sta(async () =>
        {
            var x = _t.Stock(qty: 40, barcode: "4790001");
            _t.Sql("UPDATE settings SET value='100' WHERE key IN ('loyalty_cents_per_point','loyalty_point_value_cents')");
            var assistant = await SignIn("assistant", "A1");
            var cashier = new CashierView(await SignIn("cashier", "C1"));
            var f = Host(cashier);
            await OpenShift(await SignIn("cashier", "C1"));
            async System.Threading.Tasks.Task Load()
            {
                var slip = await assistant.Post<SlipResponse>("slips", new CreateSlipRequest
                { Lines = { new SlipLineRequest { ItemId = x.Item, BatchId = x.Batch, Qty = 2, UnitPriceCents = 2500 } } });
                cashier.SlipNo.Text = slip.SlipNo;
                await cashier.LoadSlip();
            }
            await Load();
            cashier.Customer.Box.Text = "0712345678";
            Answer(("name", "Walk In"), ("history", "1"));
            await cashier.Customer.Find();
            Assert.Equal("Walk In", cashier.Customer.Box.Text);
            cashier.Cash.Text = "50";
            await cashier.Pay();
            Assert.Equal(50, _t.Count("SELECT SUM(points) FROM loyalty_ledger"));

            await Load();
            cashier.Customer.Box.Text = "Walk";
            await cashier.Customer.Find();
            cashier.DiscountType.SelectedItem = "points";
            cashier.DiscountValue.Text = "2";          // Rs 2.00 off 50.00, inside the 5% limit
            Assert.Contains("48.00", cashier.Totals.Text);
            Shot(f, "c12-cashier-points");
            cashier.Cash.Text = "48";
            await cashier.Pay();
            Assert.Empty(_errors);
            Assert.Equal(1, _t.Count("SELECT COUNT(*) FROM bills WHERE discount_type='loyalty' AND net_cents=4800"));
        });

        [Fact]
        public void Accounts_screen_takes_a_payment_prints_and_exports_the_statement() => Sta(async () =>
        {
            var x = _t.Stock(qty: 20);
            var cashier = await SignIn("cashier", "C1");
            var view = new CustomerAccountsView(cashier);
            var f = Host(view);
            await view.LoadData();
            Assert.StartsWith("No pay later accounts.", view.Summary.Text);
            Shot(f, "c20-accounts-empty");

            await OpenShift(cashier);
            int id = CustomerTests.Customer(_t, "Family Member", "0771234567", limit: 100000);
            var slip = await cashier.Post<SlipResponse>("slips", new CreateSlipRequest
            { CustomerId = id, Lines = { new SlipLineRequest { ItemId = x.Item, BatchId = x.Batch, Qty = 4, UnitPriceCents = 2500 } } });
            await cashier.Post<BillResponse>("bills", new CreateBillRequest { SlipId = slip.Id, Payments = { new PaymentRequest { Method = "credit", AmountCents = 10000 } } });

            await view.LoadData();
            view.Pick(id);
            Answer(("amount", "30"));
            Press(view, Keys.F5);
            await view.Pending;
            Assert.Contains("Still owed: Rs 70.00", _infos.Last());
            Assert.Equal("70.00", view.Accounts.Items[0].SubItems[2].Text);
            Assert.Equal(new[] { "0.00", "100.00", "70.00" }, view.Entries.Items.Cast<ListViewItem>().Select(r => r.SubItems[5].Text));
            Shot(f, "c21-accounts-statement");

            await view.Print();
            var printed = _printed.Last();
            Assert.Contains(printed.Doc, l => l.Left == "BALANCE Rs" && l.Right == "70.00");
            Shot(printed.Doc, "c22-statement-print");

            string folder = Path.Combine(_t.DataDir, "exports");
            Directory.CreateDirectory(folder);
            var pick = ReportView.PickFile;
            try
            {
                ReportView.PickFile = name => Path.Combine(folder, name);
                await view.Export("xlsx");
                await view.Export("pdf");
            }
            finally { ReportView.PickFile = pick; }
            using (var book = new ClosedXML.Excel.XLWorkbook(Directory.GetFiles(folder, "*.xlsx").Single()))
                Assert.Contains(book.Worksheets.First().CellsUsed(), c => c.GetString() == "Closing balance");
            Assert.True(new FileInfo(Directory.GetFiles(folder, "*.pdf").Single()).Length > 500);
            f.ClientSize = new Size(784, 525);
            Shot(f, "c21b-accounts-small");
            Assert.Empty(_errors);
        });

        [Fact]
        public void A_pay_later_return_is_applied_to_the_account_from_the_returns_screen() => Sta(async () =>
        {
            var x = _t.Stock(qty: 20);
            int id = CustomerTests.Customer(_t, limit: 100000);
            var cashier = await SignIn("cashier", "C1");
            await OpenShift(cashier);
            var slip = await cashier.Post<SlipResponse>("slips", new CreateSlipRequest
            { CustomerId = id, Lines = { new SlipLineRequest { ItemId = x.Item, BatchId = x.Batch, Qty = 2, UnitPriceCents = 2500 } } });
            var bill = await cashier.Post<BillResponse>("bills", new CreateBillRequest { SlipId = slip.Id, Payments = { new PaymentRequest { Method = "credit", AmountCents = 5000 } } });
            var note = await cashier.Post<CreditNoteResponse>("credit-notes", new CreditNoteRequest
            { OriginalBillId = bill.Id, Reason = "back", Lines = { new CreditLineRequest { ItemId = x.Item, BatchId = x.Batch, Qty = 1, UnitPriceCents = 2500, ReturnStock = true } } });

            var returns = new CreditNoteView(cashier);
            var f = Host(returns);
            Assert.False(returns.HandleKey(Keys.F8));
            returns.CnNo.Text = note.CnNo;
            await returns.LoadNote();
            Shot(f, "c30-return-apply");
            Press(returns, Keys.F8);
            await returns.Pending;
            Assert.Contains("Taken off account Rs 25.00", returns.Balance.Text);
            Assert.False(returns.HandleKey(Keys.F8));
            Assert.Equal(2500, _t.Count("SELECT SUM(amount_cents) FROM customer_ledger"));
            Assert.Empty(_errors);
        });

        [Fact]
        public void Cashier_charges_the_terminal_and_a_declined_or_silent_one_saves_nothing() => Sta(async () =>
        {
            var x = _t.Stock(qty: 20);
            var fake = new FakeTerminal();
            var file = TerminalChoice.FilePath;
            var limit = PaymentDevices.Timeout;
            TerminalChoice.FilePath = Path.Combine(_t.DataDir, "devices.txt");
            PaymentDevices.CardDrivers["fake"] = () => fake;
            PaymentDevices.QrDrivers["fake"] = () => fake;
            PaymentDevices.Timeout = TimeSpan.FromMilliseconds(200);
            try
            {
                TerminalChoice.Save("fake", "fake");
                var assistant = await SignIn("assistant", "A1");
                var cashier = new CashierView(await SignIn("cashier", "C1"));
                var f = Host(cashier);
                await OpenShift(await SignIn("cashier", "C1"));
                await cashier.LoadCardCompanies();
                async System.Threading.Tasks.Task Load()
                {
                    var slip = await assistant.Post<SlipResponse>("slips", new CreateSlipRequest
                    { Lines = { new SlipLineRequest { ItemId = x.Item, BatchId = x.Batch, Qty = 1, UnitPriceCents = 2500 } } });
                    cashier.SlipNo.Text = slip.SlipNo;
                    await cashier.LoadSlip();
                    cashier.Method.SelectedItem = "card";
                    cashier.Other.Text = "25";
                    cashier.CardCompany.SelectedItem = "Mastercard";
                }

                await Load();
                fake.Answer = TerminalStatus.Declined;
                await cashier.Pay();
                Assert.Contains("declined", _errors.Single());
                Assert.Equal(0, _t.Count("SELECT COUNT(*) FROM bills"));
                _errors.Clear();

                fake.Answer = TerminalStatus.Approved;
                Assert.True(cashier.Terminal.Visible);
                Press(cashier, Keys.F8);
                await cashier.Pending;
                Assert.Equal(("AP1234", "4321", "Visa"), (cashier.Reference.Text, cashier.CardLast4.Text, (string)cashier.CardCompany.SelectedItem));
                Shot(f, "c40-cashier-terminal");
                int charged = fake.Charges;
                // the approved card money cannot be left off the bill
                cashier.Other.Text = "";
                cashier.Cash.Text = "25";
                await cashier.Pay();
                Assert.Contains("was approved on the terminal", _errors.Single());
                Assert.Equal(0, _t.Count("SELECT COUNT(*) FROM bills"));
                _errors.Clear();
                cashier.Cash.Text = "";
                cashier.Other.Text = "25";
                await cashier.Pay();
                Assert.Equal(charged, fake.Charges);          // approved once, never charged twice
                Assert.Equal(1, _t.Count("SELECT COUNT(*) FROM bill_payments WHERE method='card' AND reference='AP1234' AND card_last4='4321' AND card_company='Visa'"));

                await Load();
                fake.Hangs = true;
                await cashier.Pay();
                Assert.Contains("did not answer", _errors.Single());
                Assert.Equal(1, _t.Count("SELECT COUNT(*) FROM bills"));
                _errors.Clear();
                Assert.False(cashier.Terminal.Visible);       // by hand for this bill
                cashier.Reference.Text = "998877";
                await cashier.Pay();
                Assert.Equal(1, _t.Count("SELECT COUNT(*) FROM bill_payments WHERE reference='998877'"));

                fake.Hangs = false;
                await Load();
                // while the terminal is busy the slip cannot be cleared or replaced
                PaymentDevices.Timeout = TimeSpan.FromSeconds(30);
                fake.Gate = new System.Threading.Tasks.TaskCompletionSource<bool>();
                string held = cashier.SlipNo.Text;
                Press(cashier, Keys.F8);
                Press(cashier, Keys.Escape);
                await cashier.LoadSlip();
                fake.Gate.SetResult(true);
                await cashier.Pending;
                fake.Gate = null;
                Assert.Equal((held, "AP1234"), (cashier.SlipNo.Text, cashier.Reference.Text));
                Assert.Empty(_errors);

                // the save gets no clean answer but the bill is there: nobody is told to reverse the payment
                var other = await SignIn("cashier", "C1");
                async System.Threading.Tasks.Task<int> PaidElsewhere(string method)
                {
                    int slip = (int)_t.Count($"SELECT id FROM slips WHERE slip_no='{cashier.SlipNo.Text}'");
                    await other.Post<BillResponse>("bills", new CreateBillRequest
                    { SlipId = slip, Type = "retail", Payments = new List<PaymentRequest> { new PaymentRequest { Method = method, AmountCents = 2500, CardCompany = method == "card" ? "Visa" : null } } });
                    return slip;
                }
                int bills = (int)_t.Count("SELECT COUNT(*) FROM bills");
                await PaidElsewhere("card");
                await cashier.Pay();
                Assert.Empty(_errors);
                Assert.Contains("saved", _infos.Last());
                Assert.Equal(bills + 1, _t.Count("SELECT COUNT(*) FROM bills"));

                // paid another way elsewhere: this card money is on no bill, and they are told
                await Load();
                Press(cashier, Keys.F8);
                await cashier.Pending;
                await PaidElsewhere("cash");
                await Assert.ThrowsAsync<ApiException>(() => cashier.Pay());
                Assert.Contains("reverse the payment", _errors.Single());
                _errors.Clear();
                Press(cashier, Keys.Escape);
                _infos.Clear();

                await Load();
                cashier.Method.SelectedItem = "lankaQR";
                await cashier.Pay();
                Assert.Equal(1, _t.Count("SELECT COUNT(*) FROM bill_payments WHERE method='lankaQR' AND reference='AP1234'"));
                Assert.Equal(2500, fake.LastCents);
                Assert.Empty(_errors);
            }
            finally
            {
                TerminalChoice.FilePath = file;
                PaymentDevices.Timeout = limit;
                PaymentDevices.CardDrivers.Remove("fake");
                PaymentDevices.QrDrivers.Remove("fake");
            }
        });
    }
}
