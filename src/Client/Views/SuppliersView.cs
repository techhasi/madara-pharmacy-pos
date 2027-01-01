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
    /// <summary>What is owed to each supplier, their statement, payments and goods sent back.</summary>
    public class SuppliersView : View
    {
        public override string Title => "Suppliers";
        public override string MenuText => "Suppliers / dues";

        private static readonly (string Code, string Text)[] Reasons =
            { ("expired", "Expired"), ("damaged", "Damaged"), ("recalled", "Recalled"), ("wrong_item", "Wrong item"), ("other", "Other") };

        internal readonly ComboBox Supplier, Reason;
        internal readonly TextBox Note;
        internal readonly FilterBar Tabs;
        internal readonly ListView Accounts, Entries, Invoices, Stock;
        internal readonly Label Summary;
        private readonly Dictionary<string, Control> _pages = new Dictionary<string, Control>();
        private readonly Dictionary<int, (int Sellable, int Damaged)> _toReturn = new Dictionary<int, (int, int)>();      // batch id to units
        private SupplierStatementDto _statement;

        public SuppliersView(Api api) : base(api)
        {
            Supplier = Make.Combo(220);
            Supplier.SelectionChangeCommitted += (s, e) => Run(ShowTab);
            Tabs = new FilterBar(() => Run(ShowTab), ("", "Suppliers"), ("statement", "Statement"), ("invoices", "Open invoices"), ("return", "Return stock"));
            Summary = new Label { Dock = DockStyle.Bottom, Height = 40, ForeColor = Theme.Muted, TextAlign = ContentAlignment.MiddleLeft };

            Accounts = Make.Grid("Supplier:170", "Phone:95", "Credit days:95:r", "Outstanding:105:r", "Overdue:85:r", "Due in 7 days:110:r",
                                 "Limit:85:r", "Over by:80:r");
            Entries = Make.Grid("Date:108", "Number:90", "Details:200", "Charged Rs:95:r", "Credited Rs:100:r", "Balance Rs:100:r");
            Invoices = Make.Grid("Invoice no:150", "Date:108", "Due:108", "Invoice Rs:100:r", "Paid against:110:r", "Open Rs:100:r");
            Invoices.MultiSelect = true;
            var stock = new List<string> { "Item:180", "Batch:80", "Expiry:108", "Sellable:80:r", "Damaged:85:r", "Reserved:85:r", "Return:90:r" };
            if (api.CanManageStock) stock.Insert(6, "Cost Rs:80:r");      // cost is for the owner and chosen staff
            Stock = Make.Grid(stock.ToArray());

            ColumnFit.Keep(Accounts, 0, 200, "Credit days", "Phone", "Due in 7 days", "Limit");
            ColumnFit.Keep(Entries, 2, 200, "Number");
            ColumnFit.Keep(Invoices, 0, 150);
            ColumnFit.Keep(Stock, 0, 200, "Reserved", "Cost Rs");

            Reason = Make.Combo(120);
            Reason.Items.AddRange(Reasons.Select(r => (object)r.Text).ToArray());
            Note = Make.Box(160);

            var top = Make.Row(DockStyle.Top, Make.Field("Supplier", Supplier), Make.Button("New supplier", () => Run(NewSupplier)),
                Make.Button("Edit supplier", () => Run(EditSupplier)));
            if (api.Role == "owner") top.Controls.Add(Make.Button("Record payment", () => Run(RecordPayment), Theme.Accent));
            if (api.Is("owner")) top.Controls.Add(Make.Button("Remove supplier", () => Run(RemoveSupplier), Color.Firebrick));

            var export = ReportExport.Button("Export statement", type => Run(() => Export(type)), null);
            Page("", Accounts, null);
            var statementActions = Make.Row(DockStyle.Top, export, Make.Button("Print return note", () => Run(PrintNote)));
            if (api.Is("owner")) statementActions.Controls.Add(Make.Button("Reverse payment", () => Run(ReversePayment), Color.Firebrick));
            Page("statement", Entries, statementActions);
            Page("invoices", Invoices, null);
            Page("return", Stock, Make.Row(DockStyle.Top, Make.Button("Set quantity", () => Run(SetQuantity)),
                Theme.KeyHint(Make.Button("Remove from return", RemoveFromReturn), "Del"), Make.Field("Reason", Reason),
                Make.Field("Note", Note), Make.Button("Issue return", () => Run(IssueReturn), Color.DarkGreen)));

            Controls.Add(Summary);
            Controls.Add(Tabs);
            Controls.Add(top);
            Accounts.ItemActivate += (s, e) => { Tabs.Current = "statement"; Run(ShowTab); };
            Accounts.SelectedIndexChanged += (s, e) => { if (Accounts.Selected<SupplierAccount>() is SupplierAccount a) Pick(a.Id); };
            Stock.ItemActivate += (s, e) => Run(SetQuantity);
        }

        private void Page(string tab, ListView list, Control actions)
        {
            var page = new Panel { Dock = DockStyle.Fill, Visible = tab == "" };
            page.Controls.Add(Make.Fill(list));
            if (actions != null) page.Controls.Add(actions);
            _pages[tab] = page;
            Controls.Add(page);
        }

        public override void Activated() => Run(LoadData);

        private SupplierAccount Chosen => Supplier.SelectedItem as SupplierAccount;

        internal void Pick(int id)
        {
            var account = Supplier.Items.Cast<SupplierAccount>().FirstOrDefault(a => a.Id == id);
            if (account != Supplier.SelectedItem) { _toReturn.Clear(); _statement = null; }
            Supplier.SelectedItem = account;
        }

        internal async Task LoadData()
        {
            var keep = Chosen?.Id;
            var all = (await Api.Get<SupplierAccountsDto>("supplier-accounts")).Suppliers;
            Supplier.Items.Clear();
            Accounts.Items.Clear();
            foreach (var a in all)
            {
                Supplier.Items.Add(a);
                var row = Accounts.Add(a, a.Name, a.Phone, a.CreditDays, Money.Format(a.OutstandingCents),
                    Money.Format(a.OverdueCents), Money.Format(a.DueWeekCents),
                    a.CreditLimitCents == 0 ? "" : Money.Format(a.CreditLimitCents),
                    a.OverLimit ? Money.Format(a.OutstandingCents - a.CreditLimitCents) : "");
                if (a.OverdueCents > 0) row.ForeColor = Theme.Danger;
                if (a.OverLimit) row.BackColor = Theme.TintOrange;
            }
            Theme.ApplySort(Accounts);
            ColumnFit.Fit(Accounts);
            Supplier.SelectedItem = Supplier.Items.Cast<SupplierAccount>().FirstOrDefault(a => a.Id == keep);
            await ShowTab();
        }

        /// <summary>Loads and shows the chosen tab for the chosen supplier.</summary>
        internal async Task ShowTab()
        {
            string tab = Tabs.Current;
            foreach (var page in _pages) page.Value.Visible = page.Key == tab;
            // a page hidden while the window was resized still has its old widths
            ColumnFit.Fit(tab == "" ? Accounts : tab == "statement" ? Entries : tab == "invoices" ? Invoices : Stock);
            if (tab == "")
            {
                var all = Supplier.Items.Cast<SupplierAccount>().ToList();
                Summary.Text = $"Owed Rs {Money.Format(all.Sum(a => a.OutstandingCents))}, of which overdue Rs {Money.Format(all.Sum(a => a.OverdueCents))}" +
                               $" and due in 7 days Rs {Money.Format(all.Sum(a => a.DueWeekCents))}" +
                               (all.Any(a => a.OverLimit) ? $"\n{all.Count(a => a.OverLimit)} supplier(s) over the credit limit (shaded)." : "");
                return;
            }
            var chosen = Chosen;
            if (chosen == null)
            {
                Entries.Items.Clear();
                Invoices.Items.Clear();
                Stock.Items.Clear();
                Summary.Text = "Choose a supplier.";
                return;
            }
            if (tab == "return")
            {
                var batches = (await Api.Get<ReturnableDto>($"suppliers/{chosen.Id}/batches")).Batches;
                Stock.Items.Clear();
                foreach (var b in batches)
                {
                    _toReturn.TryGetValue(b.BatchId, out var qty);
                    var cells = new List<object> { b.Name, b.BatchNo, b.ExpiryDate, b.Remaining, b.Damaged, b.Reserved, ReturnText(qty) };
                    if (Api.CanManageStock) cells.Insert(6, b.CostCents == null ? "" : Money.Format(b.CostCents.Value));
                    Stock.Add(b, cells.ToArray()).BackColor = Fmt.ExpiryTint(b.ExpiryDate);
                }
                Theme.ApplySort(Stock);
                ColumnFit.Fit(Stock);
                ShowReturnTotal();
                return;
            }

            _statement = await Api.Get<SupplierStatementDto>($"suppliers/{chosen.Id}/statement");
            Entries.Items.Clear();
            foreach (var e in _statement.Entries)
                Entries.Add(e, e.Date, e.Number, e.Details, e.ChargeCents == 0 ? "" : Money.Format(e.ChargeCents),
                    e.CreditCents == null || e.CreditCents == 0 ? "" : Money.Format(e.CreditCents.Value),
                    e.BalanceCents == null ? "" : Money.Format(e.BalanceCents.Value));
            Invoices.Items.Clear();
            foreach (var i in _statement.Invoices)
            {
                var row = Invoices.Add(i, i.InvoiceNo, i.InvoiceDate, i.DueDate, Money.Format(i.TotalCents), Money.Format(i.PaidCents), Money.Format(i.OpenCents));
                if (i.DueDate != null && Fmt.DaysTo(i.DueDate) < 0) row.ForeColor = Theme.Danger;
            }
            Theme.ApplySort(Entries);
            Theme.ApplySort(Invoices);
            ColumnFit.Fit(Entries);
            ColumnFit.Fit(Invoices);
            var account = _statement.Supplier;
            Summary.Text = tab == "statement"
                ? $"{account.Name}: owed Rs {Money.Format(account.OutstandingCents)}, overdue Rs {Money.Format(account.OverdueCents)}" +
                  (account.CreditLimitCents == 0 ? "" : $", credit limit Rs {Money.Format(account.CreditLimitCents)}" + (account.OverLimit ? " - OVER THE LIMIT" : ""))
                : "Select invoices (Ctrl+click for several), then Record payment." +
                  (_statement.UnallocatedCents > 0 ? $"\nRs {Money.Format(_statement.UnallocatedCents.Value)} of payments and returns is not set against an invoice." : "");
        }

        private Field[] SupplierFields(SupplierAccount a)
        {
            var fields = new List<Field>
            {
                Field.Text("name", "Name", a?.Name), Field.Text("phone", "Phone", a?.Phone), Field.Text("address", "Address", a?.Address),
                Field.Text("credit", "Credit days (0 = none)", (a?.CreditDays ?? 0).ToString(CultureInfo.InvariantCulture)),
                Field.Text("payee", "Cheques payable to", a?.ChequePayee)
            };
            if (Api.Role == "owner")
                fields.Add(Field.Text("limit", "Credit limit Rs (empty = none)", a == null || a.CreditLimitCents == 0 ? "" : Money.Format(a.CreditLimitCents)));
            return fields.ToArray();
        }

        private static CreateSupplierRequest Request(Dictionary<string, string> v)
        {
            if (v["name"].Trim() == "" || !int.TryParse(v["credit"], out int days) || days < 0 || days > 365)
            {
                Ui.Error("Enter a name, and credit days from 0 to 365.");
                return null;
            }
            long? limit = null;     // left out by anyone but the owner: unchanged
            if (v.TryGetValue("limit", out var typed))
            {
                long cents = 0;
                if (typed.Trim() != "" && !Money.TryParse(typed, out cents)) { Ui.Error("Enter the credit limit in rupees, or leave it empty."); return null; }
                limit = cents;
            }
            return new CreateSupplierRequest { Name = v["name"].Trim(), Phone = v["phone"].Trim(), Address = v["address"].Trim(), CreditDays = days, ChequePayee = v["payee"].Trim(), CreditLimitCents = limit };
        }

        internal async Task NewSupplier()
        {
            var v = Ui.Ask("New supplier", SupplierFields(null));
            var request = v == null ? null : Request(v);
            if (request == null) return;
            var made = await Api.Post<JObject>("suppliers", request);
            await LoadData();
            Pick((int)made["id"]);
            await ShowTab();
        }

        internal async Task EditSupplier()
        {
            var chosen = Chosen;
            if (chosen == null) { Ui.Error("Choose a supplier first."); return; }
            var v = Ui.Ask("Edit supplier", SupplierFields(chosen));
            var request = v == null ? null : Request(v);
            if (request == null) return;
            await Api.Patch<JObject>("suppliers/" + chosen.Id, request);
            await LoadData();
            Say("Supplier saved.");
        }

        internal async Task RemoveSupplier()
        {
            var chosen = Chosen;
            if (chosen == null) { Ui.Error("Choose a supplier first."); return; }
            if (!Ui.ConfirmDestructive($"Remove {chosen.Name} from the supplier lists? Past invoices and payments are kept. Adding the same name again brings it back.")) return;
            await Api.Post<JObject>($"suppliers/{chosen.Id}/deactivate", new { });
            _toReturn.Clear();
            await LoadData();
            Say(chosen.Name + " removed.");
        }

        internal async Task RecordPayment()
        {
            var chosen = Chosen;
            if (chosen == null) { Ui.Error("Choose a supplier first."); return; }
            List<SupplierInvoice> Selected() => Tabs.Current == "invoices"
                ? Invoices.SelectedItems.Cast<ListViewItem>().Select(r => (SupplierInvoice)r.Tag)
                    .OrderBy(i => _statement.Invoices.IndexOf(i)).ToList()       // earliest due first, however the list is sorted
                : new List<SupplierInvoice>();
            var picked = Selected();
            long suggested = picked.Count > 0 ? picked.Sum(i => i.OpenCents) : Math.Max(0, chosen.OutstandingCents);

            var made = await SendEntry("payment|" + chosen.Id, "Payment to " + chosen.Name, new[]
            {
                Field.Text("amount", "Amount (Rs)", suggested > 0 ? Money.Format(suggested) : ""),
                Field.Choice("method", "Paid by", new[] { "cash", "cheque", "transfer" }),
                Field.Text("cheque_no", "Cheque no"), Field.Text("cheque_date", "Cheque date (yyyy-mm-dd)"),
                Field.Text("payee", "Cheque payable to", chosen.ChequePayee),
                Field.Text("reference", "Reference"), Field.Text("note", "Note")
            }, (v, last) =>
            {
                if (!Money.TryParse(v["amount"], out long amount) || amount == 0) { Ui.Error("Enter the amount paid."); return null; }
                var invoices = Selected();
                // a screen built again after a new sign-in has nothing selected: that is not a change
                if (invoices.Count == 0 && last != null) invoices = (List<SupplierInvoice>)last.Chosen;
                var request = new SupplierPaymentRequest
                {
                    SupplierId = chosen.Id, AmountCents = amount, Method = v["method"], ChequeNo = v["cheque_no"].Trim(),
                    ChequeDate = v["cheque_date"].Trim(), Payee = v["payee"].Trim(), Reference = v["reference"].Trim(),
                    Note = v["note"].Trim(), RequestId = Guid.NewGuid().ToString()
                };
                string what = string.Join("|", amount, request.Method, request.ChequeNo, request.ChequeDate, request.Payee,
                    request.Reference, request.Note, string.Join(",", invoices.Select(i => i.GrnId)));
                if (what != last?.What && amount > chosen.OutstandingCents &&
                    !Ui.ConfirmDestructive($"This is more than the Rs {Money.Format(chosen.OutstandingCents)} owed. Record it anyway?")) return null;
                long left = amount;
                foreach (var i in invoices)       // in the order shown: the earliest due first
                {
                    long part = Math.Min(left, i.OpenCents);
                    if (part <= 0) break;
                    request.Allocations.Add(new PaymentAllocation { GrnId = i.GrnId, AmountCents = part });
                    left -= part;
                }
                return new Unanswered { What = what, Path = "supplier-payments", Body = request, Chosen = invoices };
            });
            if (made == null) return;
            await LoadData();
            if (!AlreadySaved(made, "payment"))
                Say($"Payment saved. Rs {Money.Format((long)made["outstanding_cents"])} is now owed to {chosen.Name}.");
        }

        internal Task SetQuantity()
        {
            var batch = Stock.Selected<ReturnableBatch>();
            if (batch == null) { Ui.Error("Choose a batch first."); return Task.CompletedTask; }
            int free = batch.Remaining - batch.Reserved;
            var fields = new List<Field> { Field.Text("qty", $"Sellable units to return (up to {free})", batch.Damaged > 0 ? "0" : free.ToString()) };
            if (batch.Damaged > 0) fields.Add(Field.Text("damaged", $"Damaged units to return (up to {batch.Damaged})", batch.Damaged.ToString()));
            var v = Ui.Ask($"{batch.Name}, batch {batch.BatchNo}", fields.ToArray());
            if (v == null) return Task.CompletedTask;
            if (!int.TryParse(v["qty"], out int qty) || qty < 0 || qty > free) { Ui.Error($"Enter 0 to {free}."); return Task.CompletedTask; }
            int damaged = 0;
            if (batch.Damaged > 0 && (!int.TryParse(v["damaged"], out damaged) || damaged < 0 || damaged > batch.Damaged))
            {
                Ui.Error($"Enter 0 to {batch.Damaged} damaged units.");
                return Task.CompletedTask;
            }
            if (qty == 0 && damaged == 0) _toReturn.Remove(batch.BatchId);
            else _toReturn[batch.BatchId] = (qty, damaged);
            Stock.SelectedItems[0].SubItems[Stock.Columns.Count - 1].Text = ReturnText((qty, damaged));
            ShowReturnTotal();
            return Task.CompletedTask;
        }

        public override bool HandleKey(Keys key)
        {
            if (key != Keys.Delete || Tabs.Current != "return" || !Stock.Focused) return false;
            RemoveFromReturn();
            return true;
        }

        /// <summary>Takes a batch off the return being typed in; nothing was saved yet.</summary>
        internal void RemoveFromReturn()
        {
            var batch = Stock.Selected<ReturnableBatch>();
            if (batch == null) { Ui.Error("Choose a batch first."); return; }
            _toReturn.Remove(batch.BatchId);
            Stock.SelectedItems[0].SubItems[Stock.Columns.Count - 1].Text = "";
            ShowReturnTotal();
        }

        private static string ReturnText((int Sellable, int Damaged) q)
            => q.Damaged == 0 ? q.Sellable == 0 ? "" : q.Sellable.ToString()
             : q.Sellable == 0 ? $"{q.Damaged} dmg" : $"{q.Sellable} + {q.Damaged} dmg";

        private void ShowReturnTotal()
        {
            long total = Stock.Items.Cast<ListViewItem>().Select(r => (ReturnableBatch)r.Tag)
                .Sum(b => _toReturn.TryGetValue(b.BatchId, out var q) ? (Math.Min(q.Sellable, b.Remaining - b.Free) + Math.Min(q.Damaged, b.Damaged - b.DamagedFree)) * (b.CostCents ?? 0) : 0);
            Summary.Text = "Set the units on each batch to send back." + (Api.CanManageStock ? $" To be credited: Rs {Money.Format(total)}" : "");
        }

        internal async Task IssueReturn()
        {
            var chosen = Chosen;
            if (chosen == null || _toReturn.Count == 0) { Ui.Error("Choose a supplier and set how many units to return."); return; }
            if (Reason.SelectedIndex < 0) { Ui.Error("Choose the reason for the return."); return; }
            if (!Ui.ConfirmDestructive($"Send this stock back to {chosen.Name}? It is taken out of stock now.")) return;

            var shop = await Api.Get<ShopDto>("shop");      // before saving, so the note can always be printed
            var note = await Api.Post<SupplierReturnDto>("supplier-returns", new SupplierReturnRequest
            {
                SupplierId = chosen.Id, Reason = Reasons[Reason.SelectedIndex].Code, Note = Note.Text.Trim(),
                Lines = _toReturn.SelectMany(p => new[]
                {
                    new SupplierReturnLine { BatchId = p.Key, Qty = p.Value.Sellable },
                    new SupplierReturnLine { BatchId = p.Key, Qty = p.Value.Damaged, FromDamaged = true }
                }).Where(l => l.Qty > 0).ToList()
            });
            _toReturn.Clear();
            Note.Clear();
            Reason.SelectedIndex = -1;
            Printing.Print(note.SrNo, Printing.ReturnNote(note, shop));
            await LoadData();
            Say(note.TotalCents == null ? $"{note.SrNo} saved." : $"{note.SrNo} saved: Rs {Money.Format(note.TotalCents.Value)} credited.");
        }

        internal async Task ReversePayment()
        {
            var entry = Entries.Selected<StatementEntry>();
            if (entry == null || entry.Type != "payment") { Ui.Error("Choose a payment in the statement first."); return; }
            if (!await OwnerRemove.Ask(Api, $"Reverse payment {entry.Number}", "The money is owed again. The payment stays on the statement, marked reversed.",
                                       $"supplier-payments/{entry.Id}/reverse")) return;
            await LoadData();
            Say($"Payment {entry.Number} reversed.");
        }

        internal async Task PrintNote()
        {
            var entry = Entries.Selected<StatementEntry>();
            if (entry == null || entry.Type != "return") { Ui.Error("Choose a return in the statement first."); return; }
            var shop = await Api.Get<ShopDto>("shop");
            var note = await Api.Get<SupplierReturnDto>("supplier-returns/" + entry.Id);
            if (!Printing.TryPrint("Copy of " + note.SrNo, Printing.ReturnNote(note, shop))) return;
            await PrintLog.Add(Api, "supplier_return", note.SrNo);
        }

        private static object Shown(long? cents) => cents == null ? null : (object)new Cents(cents.Value);

        internal async Task Export(string type)
        {
            if (Chosen == null) { Ui.Error("Choose a supplier first."); return; }
            await ShowTab();        // the figures as they are now
            var statement = _statement;
            var shop = await Api.Get<ShopDto>("shop");
            string today = DateTime.Today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            string path = ReportView.PickFile($"supplier-statement-{statement.Supplier.Id}-{today}.{type}");
            if (path == null) return;
            var doc = new ReportDocument
            {
                Title = "Supplier statement", Sheet = "Statement", Period = "AS AT " + ReportExport.Day(today),
                Filters = "Supplier: " + statement.Supplier.Name, Shop = shop,
                Columns = new[] { "Date", "Number", "Details", "Charged", "Credited", "Balance" },
                Right = new[] { false, false, false, true, true, true },
                Rows = statement.Entries.Select(e => new object[]
                    { e.Date, e.Number, e.Details, new Cents(e.ChargeCents), Shown(e.CreditCents), Shown(e.BalanceCents) }).ToList(),
                Totals = new object[]
                {
                    null, null, "Outstanding", new Cents(statement.Entries.Sum(e => e.ChargeCents)),
                    // a total of credits with some hidden would be wrong, so it is left blank
                    statement.Entries.Any(e => e.CreditCents == null) ? null : Shown(statement.Entries.Sum(e => e.CreditCents)),
                    new Cents(statement.Supplier.OutstandingCents)
                }
            };
            long vat = statement.Entries.Sum(e => e.VatCents);
            if (vat != 0) doc.Summary.Add(("VAT included in goods received, Rs", new Cents(vat)));
            if (ReportExport.Save(doc, path)) Say("Saved " + path);
        }
    }
}
