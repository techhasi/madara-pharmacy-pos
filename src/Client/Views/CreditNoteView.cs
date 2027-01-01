using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;
using Madara.Shared;

namespace Madara.Client.Views
{
    internal class ReturnLine
    {
        public CreditLineRequest Request;
        public string Name;
    }

    /// <summary>Customer returns, with or without the original bill (US-07).</summary>
    public class CreditNoteView : View
    {
        public override string Title => "Returns";
        public override string MenuText => "Customer return";

        internal readonly TextBox BillNo, Item, Reason, CnNo;
        internal readonly Label Balance;
        /// <summary>The credit note whose figures are shown, for a cash refund.</summary>
        internal CreditNoteDetail Note;
        /// <summary>The last refund sent and not yet answered; pressing again repeats it under the same id.</summary>
        private (int Note, long Cents, string Id) _attempt;
        internal readonly ListView BillLines, Returns;
        internal readonly Label Total;
        internal readonly List<ReturnLine> Chosen = new List<ReturnLine>();
        internal BillDetail Bill;

        public CreditNoteView(Api api) : base(api)
        {
            BillNo = Make.Box(140, () => Run(LoadBill));
            Item = Make.Box(160, () => Run(AddWithoutBill));
            Reason = Make.Box(260);
            BillLines = Make.Grid("Sold item:300", "Batch:120", "Qty:60:r", "Price:100:r");
            Returns = Make.Grid("Returning:300", "Qty:60:r", "Price:100:r", "Back to stock:110");
            Total = Make.Label("Credit Rs 0.00", bold: true);
            CnNo = Make.Box(120, () => Run(LoadNote));
            Balance = Make.Label("");
            Balance.MaximumSize = new Size(720, 0);         // the reason for a cap wraps
            // figures belong to the number they were loaded for
            CnNo.TextChanged += (s, e) => { Note = null; Balance.Text = ""; _apply.Visible = false; };

            var split = new SplitContainer { Dock = DockStyle.Fill, Orientation = Orientation.Horizontal, SplitterWidth = 10 };
            BillLines.Controls.Add(_noBill);
            Returns.Controls.Add(_noReturns);
            split.Panel1.Controls.Add(Make.Fill(BillLines));
            split.Panel2.Controls.Add(Make.Fill(Returns));
            // the items being returned get half the height
            split.SizeChanged += (s, e) => { if (split.Height > 120) split.SplitterDistance = (split.Height - split.SplitterWidth) / 2; };
            Controls.Add(split);
            Controls.Add(Make.Row(DockStyle.Top, Make.Field("Invoice no", BillNo), Make.Button("Load", () => Run(LoadBill)),
                Make.Button("Return selected line", () => Run(AddFromBill)),
                Make.Field("No bill? Code / barcode", Item, 190), Make.Button("Add", () => Run(AddWithoutBill))));
            Controls.Add(Make.Row(DockStyle.Bottom, Make.Field("Reason", Reason), 
                Make.Button("Issue credit note", () => Run(Issue), Color.SteelBlue), Make.Button("Clear", Clear),
                Theme.KeyHint(Make.Button("Remove line", RemoveReturn), "Del"), Total));
            var money = Make.Row(DockStyle.Bottom, Make.Field("Credit note no", CnNo), Make.Button("Find", () => Run(LoadNote)));
            if (api.Is("cashier", "owner")) money.Controls.Add(Make.Button("Refund cash", () => Run(Refund), Color.DarkGreen));
            _apply = Theme.KeyHint(Make.Button("Apply to account", () => Run(ApplyToAccount), Color.SteelBlue), "F8");
            _apply.Visible = false;
            money.Controls.Add(_apply);
            money.Controls.Add(Balance);
            Controls.Add(money);
            BillLines.ItemActivate += (s, e) => Run(AddFromBill);
        }

        internal async Task LoadNote()
        {
            string no = CnNo.Text.Trim();
            if (no.Length == 0) return;
            var note = await Api.Get<CreditNoteDetail>("credit-notes?cn_no=" + Uri.EscapeDataString(no));
            _attempt = default;         // the refunds recorded so far are now on the screen
            Show(note);
        }

        private void Show(CreditNoteDetail note)
        {
            CnNo.Text = note.CnNo;          // clears the old figures
            Note = note;
            Balance.Text = $"Amount Rs {Money.Format(note.TotalCents)}    Already refunded Rs {Money.Format(note.RefundedCents)}    " +
                           $"Balance Rs {Money.Format(note.BalanceCents)}" +
                           (note.AppliedCents == 0 ? "" : $"    Taken off account Rs {Money.Format(note.AppliedCents)}") +
                           (note.CapReason == null ? "" : "\n" + note.CapReason) + (note.Warning == null ? "" : "\n" + note.Warning);
            Balance.ForeColor = note.CapReason == null && note.Warning == null ? Theme.Muted : Theme.Danger;
            _apply.Visible = note.CanApplyCents > 0 && Api.Is("cashier", "owner");
        }

        private readonly Button _apply;
        private readonly Label _noBill = EmptyNote.Make("Load an invoice to see what was sold.");
        private readonly Label _noReturns = EmptyNote.Make("Nothing to return yet. Return a sold line, or add by code.");

        /// <summary>A note on a pay later bill comes off what the customer owes, instead of cash.</summary>
        internal async Task ApplyToAccount()
        {
            if (Note == null) await LoadNote();
            if (Note == null) { Ui.Error("Enter the credit note number."); return; }
            if (Note.CanApplyCents <= 0) { Ui.Error("Nothing on this note can be applied to an account."); return; }
            if (!Ui.ConfirmDestructive($"Take Rs {Money.Format(Note.CanApplyCents)} off the customer's pay later account?\nNo cash is given for this amount.")) return;
            long cents = Note.CanApplyCents;
            var after = await Api.Post<CreditNoteDetail>($"credit-notes/{Note.Id}/apply-to-account", new { });
            Show(after);
            Say($"Rs {Money.Format(cents)} taken off the account from {Note.CnNo}");
        }

        public override bool HandleKey(Keys key)
        {
            if (key == Keys.Delete && Returns.Focused) { RemoveReturn(); return true; }
            if (key != Keys.F8 || !_apply.Visible) return false;
            Run(ApplyToAccount);
            return true;
        }

        internal async Task Refund()
        {
            if (Note == null) await LoadNote();
            if (Note == null) { Ui.Error("Enter the credit note number."); return; }
            if (Note.BalanceCents > 0 && Note.RefundableCents == 0) { Ui.Error(Note.CapReason ?? Note.Warning); return; }
            if (Note.Warning != null && !Ui.ConfirmDestructive(Note.Warning + "\nRefund it?")) return;
            var v = Ui.AskDestructive($"Refund cash on {Note.CnNo} - up to Rs {Money.Format(Note.RefundableCents)}",
                new[] { Field.Text("amount", "Cash given back (Rs)", Money.Format(Note.RefundableCents).Replace(",", "")) });
            if (v == null) return;
            if (!Money.TryParse(v["amount"], out long cents) || cents <= 0) { Ui.Error("Enter an amount above zero."); return; }
            if (_attempt.Id == null || _attempt.Note != Note.Id || _attempt.Cents != cents)
                _attempt = (Note.Id, cents, Guid.NewGuid().ToString());
            var after = await Api.Post<CreditNoteDetail>($"credit-notes/{Note.Id}/refunds",
                new CreditRefundRequest { AmountCents = cents, RequestId = _attempt.Id });
            _attempt = default;
            Show(after);
            Say($"Refunded Rs {Money.Format(cents)} on {Note.CnNo}");
            Ui.Info($"Give Rs {Money.Format(cents)} from the drawer.\nBalance left on {Note.CnNo}: Rs {Money.Format(Note.BalanceCents)}");
        }

        internal async Task LoadBill()
        {
            if (BillNo.Text.Trim().Length == 0) return;
            Clear();
            Bill = await Api.Get<BillDetail>("bills?bill_no=" + Uri.EscapeDataString(BillNo.Text.Trim()));
            foreach (var l in Bill.Lines) BillLines.Add(l, l.Name, l.BatchNo, l.Qty, Money.Format(l.UnitPriceCents));
            Theme.ApplySort(BillLines);
            _noBill.Visible = BillLines.Items.Count == 0;
        }

        internal Task AddFromBill()
        {
            var line = BillLines.Selected<BillLineDto>();
            if (line == null) return Task.CompletedTask;
            var v = Ui.Ask("Return " + line.Name, new[] { Field.Text("qty", "Quantity", "1"), Field.Flag("stock", "Put back into stock", true) });
            if (v == null) return Task.CompletedTask;
            if (!int.TryParse(v["qty"], out int qty) || qty <= 0 || qty > line.Qty) { Ui.Error($"Enter 1 to {line.Qty}."); return Task.CompletedTask; }
            Add(line.Name, new CreditLineRequest
            {
                ItemId = line.ItemId, BatchId = line.BatchId, Qty = qty, UnitPriceCents = line.UnitPriceCents, ReturnStock = v["stock"] == "1"
            });
            return Task.CompletedTask;
        }

        internal async Task AddWithoutBill()
        {
            if (Bill != null) { Ui.Error("Press Clear first to return without a bill."); return; }
            string q = Item.Text.Trim();
            if (q.Length == 0) return;
            var found = await Api.Get<ItemSearchResponse>("items/search?limit=2&q=" + Uri.EscapeDataString(q));
            var item = found.Items.FirstOrDefault(i => i.Id == found.BarcodeItemId || string.Equals(i.Code, q, StringComparison.OrdinalIgnoreCase))
                       ?? (found.Total == 1 ? found.Items[0] : null);
            if (item == null) { Ui.Error("Scan the barcode or type the exact item code."); return; }

            var batches = (await Api.Get<BatchList>($"items/{item.Id}/batches?include_expired=true")).Batches;
            var names = new[] { "(do not return to stock)" }.Concat(batches.Select(b => $"{b.BatchNo}  exp {b.ExpiryDate}")).ToArray();
            var v = Ui.Ask("Return " + item.Name, new[]
            {
                Field.Text("qty", "Quantity", "1"),
                Field.Text("price", "Refund per unit (Rs)", Money.Format(item.SellingPriceCents)),
                Field.Choice("batch", "Back into batch", names)
            });
            if (v == null) return;
            if (!int.TryParse(v["qty"], out int qty) || qty <= 0 || !Money.TryParse(v["price"], out long price))
            {
                Ui.Error("Check the quantity and price.");
                return;
            }
            int pick = Array.IndexOf(names, v["batch"]) - 1;
            Add(item.Name, new CreditLineRequest
            {
                ItemId = item.Id, BatchId = pick >= 0 ? batches[pick].Id : (int?)null, Qty = qty, UnitPriceCents = price, ReturnStock = pick >= 0
            });
            Item.Clear();
        }

        private void Add(string name, CreditLineRequest line)
        {
            Chosen.Add(new ReturnLine { Name = name, Request = line });
            Returns.Add(line, name, line.Qty, Money.Format(line.UnitPriceCents), line.ReturnStock ? "yes" : "no");
            Theme.ApplySort(Returns);
            _noReturns.Visible = false;
            ShowTotal();
        }

        /// <summary>Takes one line off the return being typed in; nothing was saved yet.</summary>
        internal void RemoveReturn()
        {
            var line = Returns.Selected<CreditLineRequest>();
            if (line == null) return;
            Chosen.RemoveAll(c => c.Request == line);
            Returns.Items.Remove(Returns.SelectedItems[0]);
            _noReturns.Visible = Chosen.Count == 0;
            ShowTotal();
        }

        private void ShowTotal() => Total.Text = "Credit Rs " + Money.Format(Chosen.Sum(c => c.Request.Qty * c.Request.UnitPriceCents));

        internal async Task Issue()
        {
            if (Chosen.Count == 0) { Ui.Error("Add the returned items first."); return; }
            string reason = Reason.Text.Trim();
            if (reason.Length == 0) { Ui.Error("Enter the reason for the return."); return; }
            var note = await Api.Post<CreditNoteResponse>("credit-notes", new CreditNoteRequest
            {
                OriginalBillId = Bill?.Id, Reason = reason, Lines = Chosen.Select(c => c.Request).ToList()
            });
            Printing.Print("Credit note " + note.CnNo, Printing.CreditVoucher(note, reason, Api.DisplayName));
            Clear();
            BillNo.Clear();
            Say($"Credit note {note.CnNo} issued for Rs {Money.Format(note.TotalCents)}");
            CnNo.Text = note.CnNo;
            await LoadNote();
            Ui.Info($"Credit note {note.CnNo}\nValue: Rs {Money.Format(note.TotalCents)}" + BillActions.BroughtBack(note));
        }

        private void Clear()
        {
            Bill = null;
            Chosen.Clear();
            BillLines.Items.Clear();
            Returns.Items.Clear();
            _noBill.Visible = _noReturns.Visible = true;
            Reason.Clear();
            Total.Text = "Credit Rs 0.00";
        }
    }
}
