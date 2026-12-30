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

        internal readonly TextBox BillNo, Item, Reason;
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

            var split = new SplitContainer { Dock = DockStyle.Fill, Orientation = Orientation.Horizontal, SplitterWidth = 10 };
            split.Panel1.Controls.Add(Make.Fill(BillLines));
            split.Panel2.Controls.Add(Make.Fill(Returns));
            Controls.Add(split);
            Controls.Add(Make.Row(DockStyle.Top, Make.Field("Invoice no", BillNo), Make.Button("Load", () => Run(LoadBill)),
                Make.Button("Return selected line", () => Run(AddFromBill)),
                Make.Field("No bill? Code / barcode", Item, 190), Make.Button("Add", () => Run(AddWithoutBill))));
            Controls.Add(Make.Row(DockStyle.Bottom, Make.Field("Reason", Reason), 
                Make.Button("Issue credit note", () => Run(Issue), Color.SteelBlue), Make.Button("Clear", Clear), Total));
            BillLines.ItemActivate += (s, e) => Run(AddFromBill);
        }

        internal async Task LoadBill()
        {
            if (BillNo.Text.Trim().Length == 0) return;
            Clear();
            Bill = await Api.Get<BillDetail>("bills?bill_no=" + Uri.EscapeDataString(BillNo.Text.Trim()));
            foreach (var l in Bill.Lines) BillLines.Add(l, l.Name, l.BatchNo, l.Qty, Money.Format(l.UnitPriceCents));
            Theme.ApplySort(BillLines);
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
            Total.Text = "Credit Rs " + Money.Format(Chosen.Sum(c => c.Request.Qty * c.Request.UnitPriceCents));
        }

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
            Ui.Info($"Credit note {note.CnNo}\nValue: Rs {Money.Format(note.TotalCents)}");
        }

        private void Clear()
        {
            Bill = null;
            Chosen.Clear();
            BillLines.Items.Clear();
            Returns.Items.Clear();
            Reason.Clear();
            Total.Text = "Credit Rs 0.00";
        }
    }
}
