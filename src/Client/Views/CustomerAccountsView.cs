using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;
using Madara.Shared;

namespace Madara.Client.Views
{
    /// <summary>Pay later accounts: what is owed, money taken against it, and statements (US-24).</summary>
    public class CustomerAccountsView : View
    {
        public override string Title => "Accounts";
        public override string MenuText => "Pay later accounts";

        internal readonly ListView Accounts, Entries;
        internal readonly DateTimePicker From, To;
        internal readonly Label Summary, NoAccount;
        internal CustomerStatementDto Statement;
        /// <summary>The last payment sent and not yet answered; sending it again repeats it under the same id.</summary>
        private (string What, string Id) _attempt;      // a payment sent and not yet answered

        public CustomerAccountsView(Api api) : base(api)
        {
            Accounts = Make.Grid("Name:220", "Phone:120", "Owes:100:r", "Limit:100:r");
            Entries = Make.Grid("Date:110", "Number:90", "Details:200", "Bought:90:r", "Paid:90:r", "Balance:100:r");
            DateTimePicker Day(DateTime value) => new DateTimePicker { Format = DateTimePickerFormat.Custom, CustomFormat = "yyyy-MM-dd", Width = 120, Value = value, Font = Theme.Input };
            From = Day(new DateTime(DateTime.Today.Year, DateTime.Today.Month, 1));
            To = Day(DateTime.Today);
            Summary = Make.Label("Select an account.");
            NoAccount = Make.Label("");

            var split = new SplitContainer { Dock = DockStyle.Fill, Orientation = Orientation.Horizontal, SplitterWidth = 10 };
            split.Panel1.Controls.Add(Make.Fill(Accounts));
            split.Panel2.Controls.Add(Make.Fill(Entries));
            var export = ReportExport.Button("Export", type => Run(() => Export(type)), null);
            _export = (Button)export;
            var bar = Make.Row(DockStyle.Top, Make.Field("From", From), Make.Field("To", To),
                Theme.KeyHint(Make.Button("Show", () => Run(ShowStatement)), "Enter"),
                Theme.KeyHint(Make.Button("Print", () => Run(Print)), "F6"),
                Theme.KeyHint(export, "F7"));
            if (api.Is("cashier", "owner")) bar.Controls.Add(Theme.KeyHint(Make.Button("Take payment", () => Run(TakePayment), Color.DarkGreen), "F5"));
            if (api.Is("owner")) bar.Controls.Add(Theme.KeyHint(Make.Button("Reverse payment", () => Run(ReversePayment), Color.Firebrick), "F8"));

            Controls.Add(split);
            Controls.Add(bar);
            Controls.Add(Make.Row(DockStyle.Bottom, Summary, NoAccount));
            Accounts.SelectedIndexChanged += (s, e) =>
            {
                if (!Theme.Sorting(Accounts) && !_loading && Accounts.Selected<CustomerDto>() != null) Run(ShowStatement);
            };
        }

        private readonly Button _export;
        private bool _loading;

        public override void Activated() => Run(LoadData);

        public override bool HandleKey(Keys key)
        {
            if (key == Keys.Enter) Run(ShowStatement);
            else if (key == Keys.F5 && Api.Is("cashier", "owner")) Run(TakePayment);
            else if (key == Keys.F6) Run(Print);
            else if (key == Keys.F8 && Api.Is("owner")) Run(ReversePayment);
            else if (key == Keys.F7) _export.PerformClick();
            else return false;
            return true;
        }

        internal async Task LoadData()
        {
            var found = await Api.Get<CustomerListResponse>("customers/search?accounts=true&limit=500");
            var selected = Accounts.Selected<CustomerDto>()?.Id;
            _loading = true;
            Accounts.Items.Clear();
            foreach (var c in found.Customers)
            {
                var row = Accounts.Add(c, c.Name, c.Phone, Money.Format(c.BalanceCents), c.CreditAllowed ? Money.Format(c.CreditLimitCents) : "stopped");
                if (c.BalanceCents > c.CreditLimitCents) row.ForeColor = Theme.Danger;
                if (c.Id == selected) row.Selected = true;
            }
            Theme.ApplySort(Accounts);
            _loading = false;
            Entries.Items.Clear();
            Statement = null;
            Summary.Text = found.Customers.Count == 0 ? "No pay later accounts. The owner allows pay later under Customers."
                : $"Owed by all accounts: Rs {Money.Format(found.Customers.Sum(c => c.BalanceCents))}. Select an account.";
            NoAccount.Text = found.NoAccountBills == 0 ? ""
                : $"Pay later (no account): Rs {Money.Format(found.NoAccountCents)} in {found.NoAccountBills} bill(s)";
            if (Accounts.Selected<CustomerDto>() != null) await ShowStatement();
        }

        internal void Pick(int id)
        {
            _loading = true;
            foreach (ListViewItem row in Accounts.Items) row.Selected = ((CustomerDto)row.Tag).Id == id;
            _loading = false;
        }

        private CustomerDto Selected()
        {
            var c = Accounts.Selected<CustomerDto>();
            if (c == null) Ui.Error("Select an account in the list first.");
            return c;
        }

        private static string Iso(DateTime day) => day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

        internal async Task ShowStatement()
        {
            var c = Selected();
            if (c == null) return;
            var s = await Api.Get<CustomerStatementDto>($"customers/{c.Id}/statement?from={Iso(From.Value)}&to={Iso(To.Value)}");
            Statement = s;
            Entries.Items.Clear();
            Entries.Add(null, s.From, "", "Opening balance", "", "", Money.Format(s.OpeningCents));
            foreach (var e in s.Entries)
                Entries.Add(e, e.Date, e.Number, e.Details, e.ChargeCents == 0 ? "" : Money.Format(e.ChargeCents),
                    e.PaidCents == 0 ? "" : Money.Format(e.PaidCents), Money.Format(e.BalanceCents));
            Summary.Text = $"{s.Customer.Name}: owes Rs {Money.Format(s.Customer.BalanceCents)}" +
                           (s.Customer.CreditAllowed ? $" of a limit of Rs {Money.Format(s.Customer.CreditLimitCents)}" : " (pay later stopped)") +
                           $". Closing on {s.To}: Rs {Money.Format(s.ClosingCents)}";
        }

        internal async Task TakePayment()
        {
            var c = Selected();
            if (c == null) return;
            c = await Api.Get<CustomerDto>("customers/" + c.Id);
            if (c.BalanceCents <= 0) { Ui.Info($"{c.Name} owes nothing."); return; }
            var companies = (await Api.Get<CardCompanyList>("card-companies")).Companies;
            var v = Ui.AskDestructive($"Payment from {c.Name} - owes Rs {Money.Format(c.BalanceCents)}", new[]
            {
                Field.Text("amount", "Amount (Rs)", Money.Format(c.BalanceCents).Replace(",", "")),
                Field.Choice("method", "Paid by", new[] { "cash", "card", "cheque", "transfer" }),
                Field.Text("cheque_no", "Cheque no (cheque only)"), Field.Text("cheque_date", "Cheque date (cheque only)"), Field.Text("bank", "Bank (cheque only)"),
                Field.Choice("company", "Card company (card only)", new[] { "" }.Concat(companies).ToArray()),
                Field.Text("reference", "Reference / approval code")
            });
            if (v == null) return;
            if (!Money.TryParse(v["amount"], out long cents) || cents <= 0) { Ui.Error("Enter an amount above zero."); return; }
            string method = v["method"];
            // the same id only while nothing has changed and the service has not answered
            string what = string.Join("|", c.Id, cents, method, v["cheque_no"], v["cheque_date"], v["bank"], v["company"], v["reference"]);
            if (_attempt.What != what) _attempt = (what, Guid.NewGuid().ToString());
            CustomerPaymentResponse paid;
            try
            {
                paid = await Api.Post<CustomerPaymentResponse>($"customers/{c.Id}/payments", new CustomerPaymentRequest
                {
                    AmountCents = cents, Method = method, RequestId = _attempt.Id, ChequeNo = v["cheque_no"], ChequeDate = v["cheque_date"],
                    Bank = v["bank"], CardCompany = v["company"], Reference = v["reference"]
                });
            }
            catch (ApiException ex) when (ex.Status != 0)
            {
                _attempt = default;
                throw;
            }
            _attempt = default;
            await LoadData();
            Pick(c.Id);
            if (Accounts.Selected<CustomerDto>() != null) await ShowStatement();
            Ui.Info($"Payment {paid.Number}: Rs {Money.Format(paid.AmountCents)} by {method}.\nStill owed: Rs {Money.Format(paid.BalanceCents)}");
        }

        internal async Task ReversePayment()
        {
            var entry = Entries.Selected<AccountEntry>();
            if (entry == null || entry.Type != "payment") { Ui.Error("Choose a payment in the statement first."); return; }
            var account = Accounts.Selected<CustomerDto>();
            if (!await OwnerRemove.Ask(Api, $"Reverse payment {entry.Number}",
                                       "The customer owes the money again. Cash taken in a shift still open leaves its drawer figure.",
                                       $"customer-payments/{entry.Id}/reverse")) return;
            await LoadData();
            if (account != null) Pick(account.Id);
            if (Accounts.Selected<CustomerDto>() != null) await ShowStatement();
            Say($"Payment {entry.Number} reversed.");
        }

        /// <summary>The statement on the receipt roll.</summary>
        internal async Task Print()
        {
            if (Selected() == null) return;
            await ShowStatement();          // the figures as they are now
            var s = Statement;
            var shop = await Api.Get<ShopDto>("shop");
            var doc = new List<PrintLine> { Printing.LogoLine() };
            doc.AddRange(Printing.ShopLines(shop));
            doc.Add(new PrintLine("ACCOUNT STATEMENT", bold: true, center: true));
            doc.Add(new PrintLine(s.Customer.Name, center: true));
            doc.Add(new PrintLine(s.From + " to " + s.To, center: true));
            doc.Add(new PrintLine { Rule = true });
            doc.Add(new PrintLine("Opening balance", Money.Format(s.OpeningCents)));
            foreach (var e in s.Entries)
            {
                doc.Add(new PrintLine($"{e.Date} {e.Number}"));
                doc.Add(new PrintLine("  " + e.Details, Money.Format(e.ChargeCents - e.PaidCents)));
            }
            doc.Add(new PrintLine { Rule = true });
            doc.Add(new PrintLine("BALANCE Rs", Money.Format(s.ClosingCents), bold: true));
            Printing.Print("Statement " + s.Customer.Name, doc);
        }

        internal async Task Export(string type)
        {
            if (Selected() == null) return;
            await ShowStatement();
            var s = Statement;
            var shop = await Api.Get<ShopDto>("shop");
            string path = ReportView.PickFile($"customer-statement-{s.Customer.Id}-{s.To}.{type}");
            if (path == null) return;
            var doc = new ReportDocument
            {
                Title = "Customer statement", Sheet = "Statement", Period = ReportExport.Dates(s.From, s.To),
                Filters = "Customer: " + s.Customer.Name, Shop = shop,
                Columns = new[] { "Date", "Number", "Details", "Bought", "Paid", "Balance" },
                Right = new[] { false, false, false, true, true, true },
                Rows = new[] { new object[] { s.From, "", "Opening balance", null, null, new Cents(s.OpeningCents) } }
                    .Concat(s.Entries.Select(e => new object[] { e.Date, e.Number, e.Details, new Cents(e.ChargeCents), new Cents(e.PaidCents), new Cents(e.BalanceCents) })).ToList(),
                Totals = new object[] { null, null, "Closing balance", new Cents(s.Entries.Sum(e => e.ChargeCents)), new Cents(s.Entries.Sum(e => e.PaidCents)), new Cents(s.ClosingCents) }
            };
            if (ReportExport.Save(doc, path)) Say("Saved " + path);
        }
    }
}
