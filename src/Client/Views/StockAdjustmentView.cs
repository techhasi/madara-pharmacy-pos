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
    /// <summary>Sets the quantity of a batch right, with a reason; the recent corrections are listed below.</summary>
    public class StockAdjustmentView : View
    {
        public override string Title => "Stock adjustment";

        private static readonly (string Value, string Text)[] Reasons =
        {
            ("counted", "Counted"), ("damaged", "Damaged"), ("expired", "Expired"), ("recalled", "Recalled"), ("other", "Other")
        };

        internal readonly TextBox Search, Counted, Note;
        internal readonly ComboBox Items, Batches, Reason, Mode;
        internal readonly Label Current, Free, Damaged, Difference;
        internal readonly ListView Recent;
        private readonly Label _qtyCaption;
        private const string Count = "Correct count", MoveToDamaged = "Move to damaged", WriteOffDamaged = "Write off damaged";

        private class Choice
        {
            public string Text;
            public int Id, Qty, Free, Damaged;
            public override string ToString() => Text;
        }

        public StockAdjustmentView(Api api) : base(api)
        {
            Search = Make.Box(160, () => Run(Find));
            Items = Make.Combo(300);
            Batches = Make.Combo(330);
            Reason = Make.Combo(130);
            Reason.Items.AddRange(Reasons.Select(r => (object)r.Text).ToArray());
            Reason.SelectedIndex = 0;
            Counted = Make.Box(80, () => Run(Save));
            Note = Make.Box(220, () => Run(Save));
            Label Figure() => new Label { Text = "-", Font = Theme.Heading, TextAlign = ContentAlignment.MiddleLeft, Width = 80 };
            Current = Figure();
            Free = Figure();
            Damaged = Figure();
            Difference = Figure();
            Mode = Make.Combo(170);
            Mode.Items.AddRange(new object[] { Count, MoveToDamaged, WriteOffDamaged });
            Mode.SelectedIndex = 0;
            var quantity = Make.Field("Counted qty", Counted, 110);
            _qtyCaption = quantity.Controls.OfType<Label>().Single();
            Recent = Make.Grid("Item:180", "Date:125", "Batch:80", "Before:60:r", "After:55:r", "Change:65:r", "Damaged:75:r", "Reason:80", "Note:110", "By:80");
            ColumnFit.Keep(Recent, 0, 200, "By", "Note", "Damaged", "Before", "After", "Batch");

            Items.SelectionChangeCommitted += (s, e) => Run(LoadBatches);
            Batches.SelectedIndexChanged += (s, e) => ShowFigures();
            Counted.TextChanged += (s, e) => ShowFigures();
            Mode.SelectedIndexChanged += (s, e) =>
            {
                _qtyCaption.Text = (string)Mode.SelectedItem == Count ? "Counted qty" : "Units";
                // moving to damaged has only one reason
                if ((string)Mode.SelectedItem != Count) Reason.SelectedItem = "Damaged";
                Reason.Enabled = (string)Mode.SelectedItem != MoveToDamaged;
                Counted.Text = "";
                ShowFigures();
            };

            Controls.Add(Make.Fill(Recent));
            var heading = Make.Label("Recent adjustments", bold: true);
            heading.Dock = DockStyle.Top;
            Controls.Add(heading);
            // docked from the top in reverse order
            Controls.Add(Make.Row(DockStyle.Top, Make.Field("Action", Mode, 180), Make.Field("Sellable", Current, 90), Make.Field("Of it free", Free, 90),
                Make.Field("Damaged", Damaged, 90), quantity,
                Make.Field("Difference", Difference, 100), Make.Field("Reason", Reason, 140), Make.Field("Note", Note, 230),
                Theme.KeyHint(Make.Button("Save adjustment", () => Run(Save), Color.DarkGreen), "Enter")));
            Controls.Add(Make.Row(DockStyle.Top, Make.Field("Item code / barcode / name", Search, 200),
                Theme.KeyHint(Make.Button("Find", () => Run(Find)), "Enter"), Make.Field("Item", Items, 260), Make.Field("Batch", Batches, 350),
                Theme.KeyHint(Make.Button("Free replacement...", () => Run(FreeReplacement)), "F6")));
        }

        public override void Activated() => Run(LoadData);

        internal async Task LoadData()
        {
            var r = await Api.Get<StockAdjustmentList>("stock-adjustments");
            Recent.Items.Clear();
            foreach (var a in r.Adjustments)
                Recent.Add(a, a.Name, Fmt.Time(a.AdjustedAt), a.BatchNo, a.QtyBefore, a.QtyAfter,
                    Signed(a.QtyChange), a.DamagedChange == 0 ? "" : Signed(a.DamagedChange),
                    Reasons.FirstOrDefault(x => x.Value == a.Reason).Text, a.Note, a.User);
            Theme.ApplySort(Recent);
            ColumnFit.Fit(Recent);
        }

        private static string Signed(int n) => n > 0 ? "+" + n : n.ToString();

        internal async Task Find()
        {
            string q = Search.Text.Trim();
            if (q.Length == 0) return;
            var found = await Api.Get<ItemSearchResponse>("items/search?limit=50&q=" + Uri.EscapeDataString(q));
            Clear();
            foreach (var i in found.Items) Items.Items.Add(new Choice { Id = i.Id, Text = $"{i.Code}  {i.Name}" });
            if (found.Items.Count == 0) { Say("No item matches."); return; }
            var exact = found.Items.FindIndex(i => i.Id == found.BarcodeItemId || string.Equals(i.Code, q, StringComparison.OrdinalIgnoreCase));
            Items.SelectedIndex = Math.Max(0, exact);
            if (found.Total > 1 && exact < 0) Say($"{found.Total} items match; check the item chosen.");
            await LoadBatches();
        }

        private void Clear()
        {
            Items.Items.Clear();
            Batches.Items.Clear();
            Counted.Text = "";
            ShowFigures();
        }

        internal async Task LoadBatches()
        {
            var item = Items.SelectedItem as Choice;
            Batches.Items.Clear();
            Counted.Text = "";
            if (item != null)
            {
                // empty and expired batches too: stock may be found on the shelf, or need writing off
                var r = await Api.Get<BatchList>($"items/{item.Id}/batches?include_expired=true&include_empty=true");
                foreach (var b in r.Batches)
                    Batches.Items.Add(new Choice
                    {
                        Id = b.Id, Qty = b.RemainingQty, Free = b.FreeQty, Damaged = b.DamagedQty,
                        Text = $"{b.BatchNo}  exp {b.ExpiryDate}  ({b.RemainingQty}{(b.DamagedQty > 0 ? $" + {b.DamagedQty} damaged" : "")})"
                    });
                if (Batches.Items.Count > 0) Batches.SelectedIndex = 0;
                else Say("This item has no batches yet.");
            }
            ShowFigures();
        }

        private void ShowFigures()
        {
            var batch = Batches.SelectedItem as Choice;
            Current.Text = batch == null ? "-" : batch.Qty.ToString();
            Free.Text = batch == null ? "-" : batch.Free.ToString();
            Damaged.Text = batch == null ? "-" : batch.Damaged.ToString();
            Difference.Text = batch == null || !int.TryParse(Counted.Text.Trim(), out int counted) || counted < 0 ? "-"
                : (string)Mode.SelectedItem == Count ? Signed(counted - batch.Qty) : Signed(-counted);
        }

        private class SupplierList { public List<Supplier> Suppliers = new List<Supplier>(); }
        private class Supplier { public int Id; public string Name; }

        /// <summary>Free units a rep or supplier gives for expired products, with no invoice (OQ-94).</summary>
        internal async Task FreeReplacement()
        {
            var item = Items.SelectedItem as Choice;
            if (item == null) { Ui.Error("Find the item first."); return; }
            var suppliers = (await Api.Get<SupplierList>("suppliers")).Suppliers;
            if (suppliers.Count == 0) { Ui.Error("Add the supplier first, under Goods received."); return; }
            var expired = (await Api.Get<BatchList>($"items/{item.Id}/batches?include_expired=true&include_empty=true")).Batches
                .Where(b => Fmt.DaysTo(b.ExpiryDate) < 0).ToList();
            const string choose = "(choose)", none = "(none)";
            string Label(BatchDto b) => $"{b.BatchNo}  exp {b.ExpiryDate}";
            var v = Ui.Ask("Free replacement - " + item.Text, new[]
            {
                Field.Choice("supplier", "Supplier", new[] { choose }.Concat(suppliers.Select(s => s.Name)).ToArray()),
                Field.Text("rep", "Rep's name (optional)"), Field.Text("batch", "Batch no (from the pack)"),
                Field.Text("expiry", "Expiry (MM/YY or dd/mm/yyyy)"), Field.Text("qty", "Free units"),
                Field.Choice("replaces", "Replaces expired batch", new[] { none }.Concat(expired.Select(Label)).ToArray()),
                Field.Text("note", "Note (optional)")
            });
            if (v == null) return;
            var supplier = suppliers.FirstOrDefault(s => s.Name == v["supplier"]);
            if (supplier == null) { Ui.Error("Choose the supplier."); return; }
            if (v["batch"].Trim() == "" || !Expiry.TryParse(v["expiry"], out var expiry) || !int.TryParse(v["qty"].Trim(), out int qty) || qty < 1)
            {
                Ui.Error("Check the batch, the expiry (MM/YY or dd/mm/yyyy) and the number of units.");
                return;
            }
            string date = expiry.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            if (!Ui.ConfirmDestructive($"Add {qty} free unit(s) of batch {v["batch"].Trim()}, expiry {date}, to stock at no cost?")) return;
            await Api.Post<object>("free-stock", new FreeStockRequest
            {
                ItemId = item.Id, BatchNo = v["batch"], ExpiryDate = date, Qty = qty, SupplierId = supplier.Id, RepName = v["rep"],
                ReplacesBatchId = expired.FirstOrDefault(b => Label(b) == v["replaces"])?.Id, Note = v["note"]
            });
            await LoadBatches();
            Say("Free units added to stock.");
        }

        internal async Task Save()
        {
            var batch = Batches.SelectedItem as Choice;
            if (batch == null) { Ui.Error("Find the item and choose a batch."); return; }
            string action = (string)Mode.SelectedItem;
            bool count = action == Count, writeOff = action == WriteOffDamaged;
            if (!int.TryParse(Counted.Text.Trim(), out int counted) || counted < 0)
            {
                Ui.Error(count ? "Enter the counted quantity." : "Enter the number of units.");
                return;
            }
            if (count && counted == batch.Qty) { Ui.Error("The counted quantity is the same as the current one."); return; }
            int held = writeOff ? batch.Damaged : batch.Qty;
            if (!count && (counted == 0 || counted > held)) { Ui.Error($"Enter 1 to {held}."); return; }
            string reason = Reasons[Reason.SelectedIndex].Value;
            if (reason == "other" && Note.Text.Trim() == "") { Ui.Error("Write a note to say why."); return; }
            if (!Ui.ConfirmDestructive(count
                    ? $"Change batch quantity from {batch.Qty} to {counted}?" +
                      (reason == "damaged" && counted < batch.Qty ? $"\nThe {batch.Qty - counted} unit(s) go into damaged stock." : "")
                    : writeOff ? $"Write off {counted} damaged unit(s)? They leave stock for good."
                    : $"Move {counted} unit(s) to damaged? They can no longer be sold.")) return;

            try
            {
                await Api.Post<StockAdjustmentList>("stock-adjustments", new StockAdjustmentRequest
                {
                    Lines = new List<StockAdjustmentLine>
                    {
                        new StockAdjustmentLine
                        {
                            BatchId = batch.Id, CountedQty = count ? counted : (int?)null, QtyChange = count ? (int?)null : -counted,
                            ExpectedQty = held, FromDamaged = writeOff, Reason = reason, Note = Note.Text
                        }
                    }
                });
            }
            catch (ApiException ex) when (ex.Code == "stock_changed")
            {
                await LoadBatches();        // show the new figure before another try
                throw;
            }
            Note.Text = "";
            Mode.SelectedIndex = 0;
            Reason.SelectedIndex = 0;
            await LoadBatches();
            await LoadData();
            Say("Stock adjusted.");
        }
    }
}
