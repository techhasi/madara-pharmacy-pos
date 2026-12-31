using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;
using Madara.Client;
using Madara.Client.Views;
using Madara.Shared;
using Xunit;

namespace Madara.Tests
{
    public sealed partial class UiTests
    {
        private async Task<string> MoneySlip((int Item, int Batch) x, int qty)
        {
            var assistant = await SignIn("assistant", "A1");
            var slip = await assistant.Post<SlipResponse>("slips", new CreateSlipRequest
            { Lines = { new SlipLineRequest { ItemId = x.Item, BatchId = x.Batch, Qty = qty, UnitPriceCents = 2500 } } });
            return slip.SlipNo;
        }

        [Fact]
        public void Card_company_is_picked_printed_and_totalled_at_close() => Sta(async () =>
        {
            var x = _t.Stock(qty: 20);
            var cashier = new CashierView(await SignIn("cashier", "C1"));
            var form = Host(cashier);
            Answer(("float", "1000"));
            await cashier.OpenShift();

            cashier.SlipNo.Text = await MoneySlip(x, 2);
            await cashier.LoadSlip();
            Assert.Equal(new[] { "Visa", "Mastercard", "Amex", "Other" }, cashier.CardCompany.Items.Cast<string>());
            Find<FlatButton>(cashier).Single(b => b.Text == "Card").PerformClick();
            cashier.Other.Text = "50";
            await cashier.Pay();
            Assert.Equal("Choose the card company.", _errors.Single());
            Assert.Equal(0, _t.Count("SELECT COUNT(*) FROM bills"));
            _errors.Clear();

            cashier.CardCompany.SelectedItem = "Amex";
            Shot(form, "m1-cashier-card-company");
            await cashier.Pay();
            var receipt = _printed.Last().Doc;
            Assert.Contains(receipt, l => l.Left == "Paid card (Amex)" && l.Right == "50.00");
            Shot(receipt, "m2-receipt-card-company");
            Assert.Equal(-1, cashier.CardCompany.SelectedIndex);       // the next customer's is picked afresh

            await cashier.Summary();
            Assert.Contains("Amex: Rs 50.00", _infos.Last());
            Answer(("counted", "1000"));
            await cashier.CloseShift();
            var close = _printed.Last();
            Assert.Equal("Shift close", close.Title);
            Assert.Contains(close.Doc, l => l.Left == "CARD Rs" && l.Right == "50.00");
            Assert.Contains(close.Doc, l => l.Left == "  Amex (1)" && l.Right == "50.00");
            Assert.Contains("Amex: Rs 50.00", _infos.Last());
            Shot(close.Doc, "m3-shift-close");
            Assert.Empty(_errors);
        });

        [Fact]
        public void Payment_report_breaks_card_down_by_company_and_exports_it() => Sta(async () =>
        {
            var x = _t.Stock(qty: 20);
            var cashier = await SignIn("cashier", "C1");
            await OpenShift(cashier);
            foreach (var (method, company) in new[] { ("card", "Visa"), ("card", "Mastercard"), ("cash", null) })
                await cashier.Post<BillResponse>("bills", new CreateBillRequest
                {
                    SlipId = (await cashier.Get<Newtonsoft.Json.Linq.JObject>("slips?slip_no=" + await MoneySlip(x, 1)))["slips"][0].Value<int>("id"),
                    Type = "retail", Payments = { new PaymentRequest { Method = method, AmountCents = 2500, CardCompany = company } }
                });

            var reports = new ReportView(await SignIn("owner", "O1"));
            var form = Host(reports);
            await reports.LoadData();
            reports.Tabs.Current = "method";
            await reports.ShowTab();
            Application.DoEvents();
            var names = reports.Table.Items.Cast<ListViewItem>().Select(i => i.Text).ToList();
            Assert.Contains("Card - Visa (part of Card)", names);
            Assert.Contains("Card - Mastercard (part of Card)", names);
            Shot(form, "m4-report-card-companies");

            var folder = Path.Combine(_t.DataDir, "export");
            Directory.CreateDirectory(folder);
            var pick = ReportView.PickFile;
            ReportView.PickFile = name => Path.Combine(folder, name);
            try
            {
                reports.Export("xlsx");
                reports.Export("pdf");
                reports.Export("csv");
            }
            finally { ReportView.PickFile = pick; }
            var csv = File.ReadAllText(Directory.GetFiles(folder, "*.csv").Single());
            Assert.Contains("Card - Visa (part of Card)", csv);
            using (var book = new ClosedXML.Excel.XLWorkbook(Directory.GetFiles(folder, "*.xlsx").Single()))
            {
                var sheet = book.Worksheets.First();
                Assert.Contains(sheet.CellsUsed(), c => c.GetString() == "Card - Visa (part of Card)");
                // the company rows are not added to the total a second time
                var total = sheet.CellsUsed().Last(c => c.GetString() == "Total").WorksheetRow();
                Assert.Equal(75m, total.Cell(3).GetValue<decimal>());
            }
            Assert.True(new FileInfo(Directory.GetFiles(folder, "*.pdf").Single()).Length > 500);
            Assert.Empty(_errors);
        });

        [Fact]
        public void Cash_refund_on_the_returns_screen_shows_refunded_and_balance() => Sta(async () =>
        {
            var x = _t.Stock(qty: 20);
            var cashier = await SignIn("cashier", "C1");
            await OpenShift(cashier);
            var returns = new CreditNoteView(cashier);
            var form = Host(returns);
            // cash goes back only against a bill (OQ-242)
            var slip = (await cashier.Get<Newtonsoft.Json.Linq.JObject>("slips?slip_no=" + await MoneySlip(x, 2)))["slips"][0].Value<int>("id");
            var sold = await cashier.Post<BillResponse>("bills", new CreateBillRequest
            { SlipId = slip, Type = "retail", Payments = { new PaymentRequest { Method = "cash", AmountCents = 5000 } } });
            returns.BillNo.Text = sold.BillNo;
            await returns.LoadBill();
            returns.BillLines.Items[0].Selected = true;
            Answer(("qty", "2"));
            await returns.AddFromBill();
            returns.Reason.Text = "unopened";
            await returns.Issue();
            Assert.Contains("Amount Rs 50.00", returns.Balance.Text);
            Assert.Contains("Balance Rs 50.00", returns.Balance.Text);

            Answer(("amount", "20"));
            await returns.Refund();
            Assert.Contains("Already refunded Rs 20.00", returns.Balance.Text);
            Assert.Contains("Balance Rs 30.00", returns.Balance.Text);
            Assert.Contains("Balance left", _infos.Last());
            Shot(form, "m5-returns-refund");
            Small(form);
            Shot(form, "m5b-returns-refund-small");

            Answer(("amount", "30.01"));
            returns.Push("Refund cash");
            await returns.Pending;
            Assert.Contains("only Rs 30.00 is left", _errors.Single());
            Assert.Equal(2000, _t.Count("SELECT SUM(amount_cents) FROM cash_movements"));

            // typing another number drops the figures of the last one
            returns.CnNo.Text = "CN9";
            Assert.Equal("", returns.Balance.Text);
        });

        [Fact]
        public void Returns_screen_says_why_a_cash_refund_is_capped() => Sta(async () =>
        {
            var x = _t.Stock(qty: 5);
            var cashier = await SignIn("cashier", "C1");
            await OpenShift(cashier);
            string no = await MoneySlip(x, 1);
            var id = (await cashier.Get<Newtonsoft.Json.Linq.JObject>("slips?slip_no=" + no))["slips"][0].Value<int>("id");
            // pay later needs a customer account since release 2 (US-24)
            var bill = await cashier.Post<BillResponse>("bills", new CreateBillRequest
            { SlipId = id, CustomerId = CustomerTests.Customer(_t, limit: 100000), Type = "retail", Payments = { new PaymentRequest { Method = "credit", AmountCents = 2500 } } });
            var note = await cashier.Post<CreditNoteResponse>("credit-notes", new CreditNoteRequest
            {
                OriginalBillId = bill.Id, Reason = "back",
                Lines = { new CreditLineRequest { ItemId = x.Item, BatchId = x.Batch, Qty = 1, UnitPriceCents = 2500, ReturnStock = true } }
            });

            var returns = new CreditNoteView(cashier);
            var form = Host(returns);
            returns.CnNo.Text = note.CnNo;
            await returns.LoadNote();
            Assert.Contains("Balance Rs 25.00", returns.Balance.Text);
            Assert.Contains("Cash refund limited to Rs 0.00", returns.Balance.Text);
            Shot(form, "m9-returns-capped");
            await returns.Refund();                     // no amount is asked for
            Assert.Contains("received Rs 0.00 in payments", _errors.Single());
            Assert.Equal(0, _t.Count("SELECT COUNT(*) FROM cash_movements"));
        });

        [Fact]
        public void Returns_screen_refuses_cash_without_the_bill() => Sta(async () =>
        {
            var x = _t.Stock(qty: 5);
            var owner = await SignIn("owner", "O1");
            await OpenShift(owner);
            var returns = new CreditNoteView(owner);
            var form = Host(returns);
            returns.Item.Text = "IT1";
            Answer(("qty", "1"));
            await returns.AddWithoutBill();
            returns.Reason.Text = "no receipt";
            await returns.Issue();
            Assert.Equal(1, _t.Count("SELECT COUNT(*) FROM credit_notes"));
            Assert.Contains("No cash refund without the bill. The credit note can be used later.", returns.Balance.Text);
            Shot(form, "m14-returns-no-bill");
            await returns.Refund();                     // no amount is asked for
            Assert.Equal("No cash refund without the bill. The credit note can be used later.", _errors.Single());
            Assert.Equal(0, _t.Count("SELECT COUNT(*) FROM cash_movements"));
        });

        private static void Small(Form form)
        {
            form.ClientSize = new System.Drawing.Size(784, 525);
            Application.DoEvents();
        }

        [Fact]
        public void Only_the_owner_sees_cancel_bill_and_anyone_at_the_till_can_look_a_bill_up() => Sta(async () =>
        {
            var x = _t.Stock(qty: 20);
            var counter = await SignIn("cashier", "C1");
            await OpenShift(counter);
            var bills = new List<BillResponse>();
            for (int i = 0; i < 2; i++)
            {
                string no = await MoneySlip(x, 1);
                var id = (await counter.Get<Newtonsoft.Json.Linq.JObject>("slips?slip_no=" + no))["slips"][0].Value<int>("id");
                bills.Add(await counter.Post<BillResponse>("bills", new CreateBillRequest
                { SlipId = id, Type = "retail", Payments = { new PaymentRequest { Method = "cash", AmountCents = 2500 } } }));
            }

            var till = new CashierView(counter);
            var f1 = Host(till);
            Assert.DoesNotContain(Find<Button>(till), b => b.Text == "Cancel bill");
            Answer(("no", "2"));
            till.Push("Bill inquiry");
            await till.Pending;
            Assert.Contains("Invoice no " + bills[1].BillNo, _infos.Last());
            Answer(("no", bills[0].BillNo.ToLowerInvariant()));
            till.Push("Bill inquiry");
            await till.Pending;
            Assert.Contains("Order no: 1", _infos.Last());
            Assert.Contains("Paid cash: 25.00", _infos.Last());
            Shot(f1, "m6-cashier-menu-cashier");
            var seen = new BillsView(counter);
            Host(seen);
            Assert.DoesNotContain(Find<Button>(seen), b => b.Text == "Cancel bill");

            var owner = await SignIn("owner", "O1");
            var mine = new CashierView(owner);
            var f2 = Host(mine);
            Shot(f2, "m7-cashier-menu-owner");
            Answer(("no", bills[0].BillNo));
            Answer(("reason", "wrong item"), ("stock", "1"));
            mine.Push("Cancel bill");
            await mine.Pending;
            Assert.Contains("Credit note CN000001", _infos.Last());
            Assert.Contains("back in stock", _infos.Last());

            var list = new BillsView(owner);
            var f3 = Host(list);
            await list.LoadData();
            list.List.Items.Cast<ListViewItem>().Single(i => i.Text == bills[1].BillNo).Selected = true;
            Shot(f3, "m8-bills-cancel");
            Answer(("reason", "wrong price"), ("stock", ""));
            await list.CancelBill();
            Assert.Contains("not put back into stock", _infos.Last());
            Assert.Equal(2, _t.Count("SELECT COUNT(*) FROM bills WHERE status='cancelled'"));
            Assert.Equal(19, _t.Remaining(x));
            Assert.Empty(_errors);
        });
    }

    internal static class ViewClicks
    {
        /// <summary>Presses the button with this caption.</summary>
        public static void Push(this Control view, string caption) => Buttons(view).Single(b => b.Text == caption).PerformClick();

        private static IEnumerable<Button> Buttons(Control parent)
            => parent.Controls.OfType<Button>().Concat(parent.Controls.Cast<Control>().SelectMany(Buttons));
    }
}
