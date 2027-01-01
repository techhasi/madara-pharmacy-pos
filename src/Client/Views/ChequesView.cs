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
        public override string MenuText => "Cheques / bank";      // the full name does not fit the side menu

        internal readonly FilterBar Tabs;
        internal readonly ComboBox Direction, Status;
        internal readonly CheckBox DueOnly;
        internal readonly NumericUpDown DueDays;
        internal readonly ListView Cheques, Accounts, Deposits;
        internal readonly Label Summary;
        /// <summary>
        /// Cheques shown at a time, more when more are still open: a deposit takes cheques of one page only, so the
        /// page grows to hold every open one, up to the most the service sends. The totals are over all of them.
        /// </summary>
        internal const int PageSize = 500, MaxPage = 2000;
        private int _size = PageSize;
        private int _show;          // the cheque just recorded: its page is wanted
        internal readonly Button Earlier, Later;
        internal readonly Label PageText;
        private int _offset;
        private string _filters;        // those of the page shown: other filters start again at the first page
        private readonly Dictionary<string, Control> _pages = new Dictionary<string, Control>();
        private bool _stale;        // the tab or a filter moved while something was running
        private readonly bool _owner;       // a preparer only looks and marks a cheque not paid (OQ-151)

        private static readonly ReportView.Choice[] Directions =
            { new ReportView.Choice("", "All"), new ReportView.Choice("received", "Received"), new ReportView.Choice("given", "Given") };
        private static readonly ReportView.Choice[] Statuses =
            new[] { new ReportView.Choice("", "All") }.Concat(new[] { "pending", "deposited", "cleared", "bounced", "cancelled" }
                .Select(s => new ReportView.Choice(s, Shown(s)))).ToArray();

        private static string Capital(string s) => char.ToUpperInvariant(s[0]) + s.Substring(1);

        /// <summary>The stored status "bounced" is shown as "Not paid".</summary>
        private static string Shown(string status) => status == "bounced" ? "Not paid" : Capital(status);

        public ChequesView(Api api) : base(api)
        {
            _owner = api.Is("owner");
            Tabs = _owner ? new FilterBar(Reload, ("", "Cheques"), ("accounts", "Bank accounts"), ("deposits", "Deposits"))
                          : new FilterBar(Reload, ("", "Cheques"));
            Direction = Make.Combo(120);
            Direction.Items.AddRange(Directions);
            Direction.SelectedIndex = 0;
            Status = Make.Combo(120);
            Status.Items.AddRange(Statuses);
            Status.SelectedIndex = 0;
            DueOnly = new CheckBox { Text = "Only due in the next", AutoSize = true, Margin = new Padding(8, 12, 2, 4) };
            DueDays = new NumericUpDown { Minimum = 0, Maximum = 365, Value = 7, Width = 60, Margin = new Padding(2, 9, 2, 4), Font = Theme.Px("Segoe UI", 11f) };
            Earlier = Make.Button("Previous page", () => Turn(-_size));
            Later = Make.Button("Next page", () => Turn(_size));
            PageText = new Label { AutoSize = true, ForeColor = Theme.Muted, Margin = new Padding(8, 12, 8, 4) };
            Earlier.Visible = Later.Visible = PageText.Visible = false;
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

            var filters = Make.Row(DockStyle.Top, Make.Label("Type"), Direction, Make.Label("Status"), Status, DueOnly, DueDays, Make.Label("days"),
                                   Earlier, PageText, Later);
            var notPaid = Key("Not paid", "F8", () => Mark("bounced"), Color.Firebrick);
            var actions = !_owner ? Make.Row(DockStyle.Top, notPaid) : Make.Row(DockStyle.Top,
                Key("Received cheque", "F2", NewCheque, Theme.Accent),
                Key("Deposit to bank", "F4", DepositCheques),
                Key("Deposited", "F6", () => Mark("deposited")),
                Key("Cleared", "F7", () => Mark("cleared")),
                notPaid,
                Key("Cancel cheque", "F9", () => Mark("cancelled"), Color.Firebrick),
                Key("Reverse entry", "Del", ReverseCheque, Color.Firebrick));
            var cheques = Page("", Cheques);
            cheques.Controls.Add(actions);
            cheques.Controls.Add(filters);
            var accounts = Page("accounts", Accounts);
            var deposits = Page("deposits", Deposits);
            if (_owner)
            {
                accounts.Controls.Add(Make.Row(DockStyle.Top, Key("New account", "F2", NewAccount, Theme.Accent),
                    Key("Remove account", "Del", RemoveAccount, Color.Firebrick)));
                deposits.Controls.Add(Make.Row(DockStyle.Top, Key("Cash deposit", "F2", DepositCash, Theme.Accent),
                    Key("Reverse deposit", "Del", ReverseDeposit, Color.Firebrick)));
            }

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
            if (!_owner && key != Keys.F8) return false;
            if (key == Keys.F2) action = Tabs.Current == "accounts" ? NewAccount : Tabs.Current == "deposits" ? DepositCash : (Func<Task>)NewCheque;
            else if (Tabs.Current == "")
            {
                if (key == Keys.F4) action = DepositCheques;
                else if (key == Keys.F6) action = () => Mark("deposited");
                else if (key == Keys.F7) action = () => Mark("cleared");
                else if (key == Keys.F8) action = () => Mark("bounced");
                else if (key == Keys.F9) action = () => Mark("cancelled");
            }
            if (key == Keys.Delete && Tabs.Current == "accounts" && Accounts.Focused) action = RemoveAccount;
            if (key == Keys.Delete && _owner && Tabs.Current == "" && Cheques.Focused) action = ReverseCheque;
            if (key == Keys.Delete && Tabs.Current == "deposits" && Deposits.Focused) action = ReverseDeposit;
            if (action == null) return false;
            Do(action);
            return true;
        }

        private void Turn(int by) => Do(async () =>
        {
            _offset = Math.Max(0, _offset + by);
            await LoadData();
        });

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
                    : $"{deposits.Count} deposit(s), Rs {Money.Format(deposits.Where(d => !d.Reversed).Sum(d => d.AmountCents))} in all.";
            }
            else
            {
                string filters = $"cheques?direction={((ReportView.Choice)Direction.SelectedItem).Value}&status={((ReportView.Choice)Status.SelectedItem).Value}" +
                                 (DueOnly.Checked ? "&due_days=" + (int)DueDays.Value : "");
                if (filters != _filters) { _filters = filters; _offset = 0; }
                Task<ChequeListDto> Ask() => Api.Get<ChequeListDto>($"{filters}&limit={_size}&offset={_offset}" + (_show > 0 ? "&show=" + _show : ""));
                var list = await Ask();
                int size = Math.Max(PageSize, Math.Min(list.Open, MaxPage));
                if (size != _size)
                {
                    _size = size;
                    _offset = list.Offset / size * size;
                    list = await Ask();
                }
                _offset = list.Offset;
                // the last page may have emptied, for instance after a status change
                if (list.Cheques.Count == 0 && _offset > 0 && list.Total > 0)
                {
                    _offset = (list.Total - 1) / _size * _size;
                    list = await Ask();
                }
                _show = 0;
                bool paged = list.Total > _size;
                Earlier.Visible = Later.Visible = PageText.Visible = paged;
                Earlier.Enabled = _offset > 0;
                Later.Enabled = _offset + _size < list.Total;
                PageText.Text = $"{_offset + 1:#,##0} to {_offset + list.Cheques.Count:#,##0} of {list.Total:#,##0}";
                Fill(Cheques, () =>
                {
                    foreach (var c in list.Cheques)
                    {
                        var row = Cheques.Add(c, c.Party, Capital(c.Direction), c.DueDate ?? "not given", c.ChequeNo, c.Bank, Money.Format(c.AmountCents),
                            c.StatusDate == null ? Shown(c.Status) : $"{Shown(c.Status)} {c.StatusDate}", c.Details);
                        if (c.Status == "bounced") row.ForeColor = Theme.Danger;
                        else if (c.Status == "pending" && c.DueDate != null && Fmt.DaysTo(c.DueDate) <= 0) row.BackColor = Theme.TintOrange;
                    }
                });
                Summary.Text = list.Cheques.Count == 0 ? "No cheques to show. Cheques from supplier payments and bills appear here by themselves."
                    : $"Not yet cleared: received Rs {Money.Format(list.ReceivedCents)}, given Rs {Money.Format(list.GivenCents)}.";
                if (list.Open > MaxPage)
                    Summary.Text += $" {list.Open:#,##0} are open, more than one page: a deposit takes this page's cheques only.";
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
            bool notPaid = status == "bounced";
            var v = Ui.AskDestructive($"Mark cheque {cheque.ChequeNo} {(notPaid ? "not paid" : status)}", new[]
            {
                Field.Text("date", "Date (yyyy-MM-dd)", ReportView.Iso(DateTime.Today)), Field.Text("note", notPaid ? "Reason" : "Note")
            });
            if (v == null) return;
            if (notPaid && v["note"].Trim() == "") { Ui.Error("Enter the reason."); return; }
            var done = await Api.Post<JObject>($"cheques/{cheque.Id}/status", new ChequeStatusRequest { Status = status, Date = v["date"].Trim(), Note = v["note"] });
            await LoadData();
            string marked = $"Cheque {cheque.ChequeNo} for Rs {Money.Format(cheque.AmountCents)} is marked {(notPaid ? "not paid" : status)}.\n\n";
            if (cheque.Direction == "given" && status == "cancelled")
                Ui.Info(marked + "WARNING: the supplier dues still show this cheque as PAID. Nothing has been changed there: " +
                        "correct the supplier's account by hand.");
            else if (notPaid)
            {
                string account = (string)done["account"];
                Ui.Info(marked + (account == "supplier" ? "The amount is back on what we owe the supplier."
                                : account == "customer" ? "The amount is back on what the customer owes."
                                : account == "no_account" ? "The bill has no customer, so no account was changed. Collect the money by hand."
                                : account == "bill_cancelled" ? "Its bill was cancelled, so no account was changed. Check the bill's credit note."
                                : "This cheque paid no account, so no balance was changed."));
            }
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
            var made = await Api.Post<JObject>("cheques", new ChequeRequest
            { Party = v["party"], ChequeNo = v["number"], Bank = v["bank"], DueDate = v["due"].Trim(), AmountCents = cents, Note = v["note"] });
            int id = (int)made["id"];
            _show = id;
            await LoadData();
            var row = Cheques.Items.Cast<ListViewItem>().FirstOrDefault(r => ((ChequeDto)r.Tag).Id == id);
            if (row != null)
            {
                Cheques.SelectedItems.Clear();
                row.Selected = true;
                row.EnsureVisible();
            }
            Say(row != null ? "Cheque recorded" : "Cheque recorded. The filters above hide it.");
        }

        internal async Task ReverseCheque()
        {
            var chosen = Chosen;
            if (chosen.Count != 1) { Ui.Error("Choose one cheque first."); return; }
            var c = chosen[0];
            if (!await OwnerRemove.Ask(Api, $"Reverse cheque {c.ChequeNo}, Rs {Money.Format(c.AmountCents)}",
                                       "Use this for an entry made by mistake. A cheque from a payment reverses that payment too.", $"cheques/{c.Id}/reverse")) return;
            await LoadData();
            Say("Entry reversed.");
        }

        internal async Task ReverseDeposit()
        {
            var d = Deposits.Selected<BankDepositDto>();
            if (d == null || d.Reversed) { Ui.Error("Choose a deposit that is not reversed."); return; }
            if (!await OwnerRemove.Ask(Api, $"Reverse the deposit of Rs {Money.Format(d.AmountCents)}, {d.Date}",
                                       "It leaves the account's total. Its cheques are waiting again.", $"bank-deposits/{d.Id}/reverse")) return;
            await LoadData();
            Say("Deposit reversed.");
        }

        internal async Task NewAccount()
        {
            var v = Ui.Ask("New bank account", new[]
            { Field.Text("bank", "Bank"), Field.Text("branch", "Branch"), Field.Text("name", "Account name"), Field.Text("number", "Account number") });
            if (v == null) return;
            await Api.Post<JObject>("bank-accounts", new BankAccountDto { Bank = v["bank"], Branch = v["branch"], AccountName = v["name"], AccountNo = v["number"] });
            await LoadData();
        }

        internal async Task RemoveAccount()
        {
            var account = Accounts.Selected<BankAccountDto>();
            if (account == null) { Ui.Error("Choose an account in the list first."); return; }
            if (!Ui.ConfirmDestructive($"Remove the account {account}? Its deposits are kept. Adding the same number again brings it back.")) return;
            await Api.Post<JObject>($"bank-accounts/{account.Id}/deactivate", new { });
            await LoadData();
            Say("Account removed.");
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
            var v = Ui.AskDestructive("Cash deposit", DepositFields(accounts, Field.Text("amount", "Amount (Rs)")));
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
            var v = Ui.AskDestructive($"Deposit {chosen.Count} cheque(s), Rs {Money.Format(chosen.Sum(c => c.AmountCents))}", DepositFields(accounts));
            if (v == null) return;
            await Save(accounts, v, "cheque", 0, chosen.Select(c => c.Id).ToList());
        }
    }
}
