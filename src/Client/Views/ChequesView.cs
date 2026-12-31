using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;
using Madara.Shared;
using Newtonsoft.Json.Linq;

namespace Madara.Client.Views
{
    /// <summary>The cheque register, the shop's bank accounts and what was deposited (US-30). Owner only.</summary>
    public class ChequesView : View
    {
        public override string Title => "Cheques and banking";

        internal readonly FilterBar Tabs;
        internal readonly ComboBox Direction, Status;
        internal readonly CheckBox DueOnly;
        internal readonly NumericUpDown DueDays;
        internal readonly ListView Cheques, Accounts, Deposits;
        internal readonly Label Summary;
        private readonly Dictionary<string, Control> _pages = new Dictionary<string, Control>();
        private bool _stale;        // the tab or a filter moved while something was running

        private static readonly ReportView.Choice[] Directions =
            { new ReportView.Choice("", "All"), new ReportView.Choice("received", "Received"), new ReportView.Choice("given", "Given") };
        private static readonly ReportView.Choice[] Statuses =
            new[] { new ReportView.Choice("", "All") }.Concat(new[] { "pending", "deposited", "cleared", "bounced", "cancelled" }
                .Select(s => new ReportView.Choice(s, Capital(s)))).ToArray();

        private static string Capital(string s) => char.ToUpperInvariant(s[0]) + s.Substring(1);

        public ChequesView(Api api) : base(api)
        {
            Tabs = new FilterBar(Reload, ("", "Cheques"), ("accounts", "Bank accounts"), ("deposits", "Deposits"));
            Direction = Make.Combo(120);
            Direction.Items.AddRange(Directions);
            Direction.SelectedIndex = 0;
            Status = Make.Combo(120);
            Status.Items.AddRange(Statuses);
            Status.SelectedIndex = 0;
            DueOnly = new CheckBox { Text = "Only due in the next", AutoSize = true, Margin = new Padding(8, 12, 2, 4) };
            DueDays = new NumericUpDown { Minimum = 0, Maximum = 365, Value = 7, Width = 60, Margin = new Padding(2, 9, 2, 4), Font = Theme.Px("Segoe UI", 11f) };
            Direction.SelectionChangeCommitted += (s, e) => Reload();
            Status.SelectionChangeCommitted += (s, e) => Reload();
            DueOnly.CheckedChanged += (s, e) => Reload();
            DueDays.ValueChanged += (s, e) => { if (DueOnly.Checked) Reload(); };

            Cheques = Make.Grid("Party:150", "Type:72", "Due:96", "Cheque no:86", "Bank:80", "Amount, Rs:100:r", "Status:130", "Details:200");
            Cheques.MultiSelect = true;
            Accounts = Make.Grid("Bank:170", "Branch:130", "Account name:200", "Account no:130", "Deposited, Rs:120:r");
            Deposits = Make.Grid("Account:200", "Date:96", "Type:70", "Amount, Rs:110:r", "Cheques:70:r", "Slip no:90", "Note:160", "By:90");
            ColumnFit.Keep(Cheques, 0, 200, "Details", "Bank", "Type", "Cheque no");
            ColumnFit.Keep(Accounts, 0, 170, "Branch");
            ColumnFit.Keep(Deposits, 0, 200, "By", "Note", "Type", "Slip no");
            Summary = new Label { Dock = DockStyle.Bottom, Height = 40, ForeColor = Theme.Muted, TextAlign = ContentAlignment.MiddleLeft };

            Button Key(string text, string key, Func<Task> action, Color? back = null)
                => Theme.KeyHint(Make.Button(text, () => Do(action), back), key);

            var filters = Make.Row(DockStyle.Top, Make.Label("Type"), Direction, Make.Label("Status"), Status, DueOnly, DueDays, Make.Label("days"));
            var actions = Make.Row(DockStyle.Top,
                Key("Received cheque", "F2", NewCheque, Theme.Accent),
                Key("Deposit to bank", "F4", DepositCheques),
                Key("Deposited", "F6", () => Mark("deposited")),
                Key("Cleared", "F7", () => Mark("cleared")),
                Key("Bounced", "F8", () => Mark("bounced"), Color.Firebrick),
                Key("Cancel cheque", "F9", () => Mark("cancelled"), Color.Firebrick));
            var cheques = Page("", Cheques);
            cheques.Controls.Add(actions);
            cheques.Controls.Add(filters);
            Page("accounts", Accounts).Controls.Add(Make.Row(DockStyle.Top, Key("New account", "F2", NewAccount, Theme.Accent)));
            Page("deposits", Deposits).Controls.Add(Make.Row(DockStyle.Top, Key("Cash deposit", "F2", DepositCash, Theme.Accent)));

            Controls.Add(Summary);
            Controls.Add(Tabs);
        }

        private Panel Page(string tab, ListView list)
        {
            var page = new Panel { Dock = DockStyle.Fill, Visible = tab == "" };
            page.Controls.Add(Make.Fill(list));
            _pages[tab] = page;
            Controls.Add(page);
            return page;
        }

        public override void Activated() => Reload();

        /// <summary>The page changes at once; while something is running the figures follow when it ends.</summary>
        private void Reload()
        {
            ShowPage();
            if (!Pending.IsCompleted) { _stale = true; return; }
            Run(LoadData);
        }

        /// <summary>An action, then whatever was asked for on the screen while it ran, even if it failed.</summary>
        private void Do(Func<Task> action) => Run(async () =>
        {
            try { await action(); }
            finally { if (_stale) await LoadData(); }
        });

        public override bool HandleKey(Keys key)
        {
            Func<Task> action = null;
            if (key == Keys.F2) action = Tabs.Current == "accounts" ? NewAccount : Tabs.Current == "deposits" ? DepositCash : (Func<Task>)NewCheque;
            else if (Tabs.Current == "")
            {
                if (key == Keys.F4) action = DepositCheques;
                else if (key == Keys.F6) action = () => Mark("deposited");
                else if (key == Keys.F7) action = () => Mark("cleared");
                else if (key == Keys.F8) action = () => Mark("bounced");
                else if (key == Keys.F9) action = () => Mark("cancelled");
            }
            if (action == null) return false;
            Do(action);
            return true;
        }

        private void ShowPage()
        {
            foreach (var page in _pages) page.Value.Visible = page.Key == Tabs.Current;
        }

        internal Task ShowTab()
        {
            ShowPage();
            return LoadData();
        }

        /// <summary>The tab on the screen, for the filters now chosen; asked again while they keep moving.</summary>
        internal async Task LoadData()
        {
            do { _stale = false; await LoadTab(); }
            while (_stale);
        }

        private async Task LoadTab()
        {
            if (Tabs.Current == "accounts")
            {
                var accounts = (await Api.Get<BankAccountsDto>("bank-accounts")).Accounts;
                Fill(Accounts, () =>
                {
                    foreach (var a in accounts) Accounts.Add(a, a.Bank, a.Branch, a.AccountName, a.AccountNo, Money.Format(a.DepositedCents));
                });
                Summary.Text = accounts.Count == 0 ? "No bank accounts yet. Press F2 to add one." : $"{accounts.Count} account(s).";
            }
            else if (Tabs.Current == "deposits")
            {
                var deposits = (await Api.Get<BankDepositsDto>("bank-deposits")).Deposits;
                Fill(Deposits, () =>
                {
                    foreach (var d in deposits)
                        Deposits.Add(d, d.Account, d.Date, Capital(d.Method), Money.Format(d.AmountCents),
                            d.Cheques == 0 ? "" : d.Cheques.ToString(CultureInfo.InvariantCulture), d.SlipNo, d.Note, d.By);
                });
                Summary.Text = deposits.Count == 0 ? "No deposits recorded yet. Cash: press F2. Cheques: choose them on the Cheques tab, then F4."
                    : $"{deposits.Count} deposit(s), Rs {Money.Format(deposits.Sum(d => d.AmountCents))} in all.";
            }
            else
            {
                string path = $"cheques?direction={((ReportView.Choice)Direction.SelectedItem).Value}&status={((ReportView.Choice)Status.SelectedItem).Value}" +
                              (DueOnly.Checked ? "&due_days=" + (int)DueDays.Value : "");
                var list = await Api.Get<ChequeListDto>(path);
                Fill(Cheques, () =>
                {
                    foreach (var c in list.Cheques)
                    {
                        var row = Cheques.Add(c, c.Party, Capital(c.Direction), c.DueDate ?? "not given", c.ChequeNo, c.Bank, Money.Format(c.AmountCents),
                            c.StatusDate == null ? Capital(c.Status) : $"{Capital(c.Status)} {c.StatusDate}", c.Details);
                        if (c.Status == "bounced") row.ForeColor = Theme.Danger;
                        else if (c.Status == "pending" && c.DueDate != null && Fmt.DaysTo(c.DueDate) <= 0) row.BackColor = Theme.TintOrange;
                    }
                });
                Summary.Text = list.Cheques.Count == 0 ? "No cheques to show. Cheques from supplier payments and bills appear here by themselves."
                    : $"Not yet cleared: received Rs {Money.Format(list.ReceivedCents)}, given Rs {Money.Format(list.GivenCents)}.";
            }
        }

        private static void Fill(ListView list, Action rows)
        {
            list.BeginUpdate();
            list.Items.Clear();
            rows();
            Theme.ApplySort(list);
            list.EndUpdate();
            ColumnFit.Fit(list);
        }

        private List<ChequeDto> Chosen => Cheques.SelectedItems.Cast<ListViewItem>().Select(i => (ChequeDto)i.Tag).ToList();

        internal async Task Mark(string status)
        {
            var chosen = Chosen;
            if (chosen.Count != 1) { Ui.Error("Choose one cheque first."); return; }
            var cheque = chosen[0];
            // a received cheque is deposited into one of the shop's accounts
            if (status == "deposited" && cheque.Direction == "received") { await DepositCheques(); return; }
            var v = Ui.Ask($"Mark cheque {cheque.ChequeNo} {status}", new[]
            {
                Field.Text("date", "Date (yyyy-MM-dd)", ReportView.Iso(DateTime.Today)), Field.Text("note", "Note")
            });
            if (v == null) return;
            await Api.Post<JObject>($"cheques/{cheque.Id}/status", new ChequeStatusRequest { Status = status, Date = v["date"].Trim(), Note = v["note"] });
            await LoadData();
            string marked = $"Cheque {cheque.ChequeNo} for Rs {Money.Format(cheque.AmountCents)} is marked {status}.\n\n";
            if (cheque.Direction == "given" && (status == "bounced" || status == "cancelled"))
                Ui.Info(marked + "WARNING: the supplier dues still show this cheque as PAID. Nothing has been changed there: " +
                        "correct the supplier's account by hand.");
            else if (status == "bounced")
                Ui.Info(marked + "No balance or bill has been changed. Record the correction yourself: collect the money, or correct the customer's account.");
        }

        internal async Task NewCheque()
        {
            var v = Ui.Ask("Received cheque", new[]
            {
                Field.Text("party", "Received from"), Field.Text("number", "Cheque number"), Field.Text("bank", "Bank"),
                Field.Text("due", "Cheque date (yyyy-MM-dd)", ReportView.Iso(DateTime.Today)), Field.Text("amount", "Amount (Rs)"), Field.Text("note", "Note")
            });
            if (v == null) return;
            if (!Money.TryParse(v["amount"], out long cents) || cents <= 0) { Ui.Error("Enter the amount in rupees, for example 2500.00"); return; }
            await Api.Post<JObject>("cheques", new ChequeRequest
            { Party = v["party"], ChequeNo = v["number"], Bank = v["bank"], DueDate = v["due"].Trim(), AmountCents = cents, Note = v["note"] });
            await LoadData();
            Say("Cheque recorded");
        }

        internal async Task NewAccount()
        {
            var v = Ui.Ask("New bank account", new[]
            { Field.Text("bank", "Bank"), Field.Text("branch", "Branch"), Field.Text("name", "Account name"), Field.Text("number", "Account number") });
            if (v == null) return;
            await Api.Post<JObject>("bank-accounts", new BankAccountDto { Bank = v["bank"], Branch = v["branch"], AccountName = v["name"], AccountNo = v["number"] });
            await LoadData();
        }

        private async Task<List<BankAccountDto>> AccountsToUse()
        {
            var accounts = (await Api.Get<BankAccountsDto>("bank-accounts")).Accounts;
            if (accounts.Count == 0) Ui.Error("Add a bank account first (Bank accounts tab).");
            return accounts;
        }

        private static Field[] DepositFields(List<BankAccountDto> accounts, params Field[] more)
            => new[] { Field.Choice("account", "Into account", accounts.Select(a => a.ToString()).ToArray()) }.Concat(more).Concat(new[]
            {
                Field.Text("date", "Date (yyyy-MM-dd)", ReportView.Iso(DateTime.Today)), Field.Text("slip", "Deposit slip no"), Field.Text("note", "Note")
            }).ToArray();

        private async Task Save(List<BankAccountDto> accounts, Dictionary<string, string> v, string method, long cents, List<int> cheques)
        {
            await Api.Post<JObject>("bank-deposits", new BankDepositRequest
            {
                AccountId = accounts.First(a => a.ToString() == v["account"]).Id, Method = method, AmountCents = cents, ChequeIds = cheques,
                Date = v["date"].Trim(), SlipNo = v["slip"], Note = v["note"]
            });
            await LoadData();
            Say("Deposit recorded");
        }

        internal async Task DepositCash()
        {
            var accounts = await AccountsToUse();
            if (accounts.Count == 0) return;
            var v = Ui.Ask("Cash deposit", DepositFields(accounts, Field.Text("amount", "Amount (Rs)")));
            if (v == null) return;
            if (!Money.TryParse(v["amount"], out long cents) || cents <= 0) { Ui.Error("Enter the amount in rupees, for example 2500.00"); return; }
            await Save(accounts, v, "cash", cents, null);
        }

        internal async Task DepositCheques()
        {
            var chosen = Chosen;
            if (chosen.Count == 0 || chosen.Any(c => c.Direction != "received" || c.Status != "pending"))
            {
                Ui.Error("Choose the pending received cheques to deposit (Ctrl+click for several).");
                return;
            }
            var accounts = await AccountsToUse();
            if (accounts.Count == 0) return;
            var v = Ui.Ask($"Deposit {chosen.Count} cheque(s), Rs {Money.Format(chosen.Sum(c => c.AmountCents))}", DepositFields(accounts));
            if (v == null) return;
            await Save(accounts, v, "cheque", 0, chosen.Select(c => c.Id).ToList());
        }
    }
}
