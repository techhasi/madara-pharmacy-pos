using System;
using System.Collections.Generic;
using System.Drawing;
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
        internal readonly ComboBox Items, Batches, Reason;
        internal readonly Label Current, Difference;
        internal readonly ListView Recent;

        private class Choice
        {
            public string Text;
            public int Id, Qty;
            public override string ToString() => Text;
        }

        public StockAdjustmentView(Api api) : base(api)
        {
            Search = Make.Box(160, () => Run(Find));
            Items = Make.Combo(300);
            Batches = Make.Combo(260);
            Reason = Make.Combo(130);
            Reason.Items.AddRange(Reasons.Select(r => (object)r.Text).ToArray());
            Reason.SelectedIndex = 0;
            Counted = Make.Box(80, () => Run(Save));
            Note = Make.Box(220, () => Run(Save));
            Label Figure() => new Label { Text = "-", Font = Theme.Heading, TextAlign = ContentAlignment.MiddleLeft, Width = 80 };
            Current = Figure();
            Difference = Figure();
            Recent = Make.Grid("Item:180", "Date:125", "Batch:80", "Before:60:r", "After:55:r", "Change:65:r", "Reason:80", "Note:110", "By:80");
            Theme.KeepColumnsFitted(Recent);

            Items.SelectionChangeCommitted += (s, e) => Run(LoadBatches);
            Batches.SelectedIndexChanged += (s, e) => ShowFigures();
            Counted.TextChanged += (s, e) => ShowFigures();

            Controls.Add(Make.Fill(Recent));
            var heading = Make.Label("Recent adjustments", bold: true);
            heading.Dock = DockStyle.Top;
            Controls.Add(heading);
            // docked from the top in reverse order
            Controls.Add(Make.Row(DockStyle.Top, Make.Field("Current qty", Current, 110), Make.Field("Counted qty", Counted, 110),
                Make.Field("Difference", Difference, 100), Make.Field("Reason", Reason, 140), Make.Field("Note", Note, 230),
                Make.Button("Save adjustment", () => Run(Save), Color.DarkGreen)));
            Controls.Add(Make.Row(DockStyle.Top, Make.Field("Item code / barcode / name", Search, 200),
                Make.Button("Find", () => Run(Find)), Make.Field("Item", Items, 260), Make.Field("Batch", Batches, 280)));
        }

        public override void Activated() => Run(LoadData);

        internal async Task LoadData()
        {
            var r = await Api.Get<StockAdjustmentList>("stock-adjustments");
            Recent.Items.Clear();
            foreach (var a in r.Adjustments)
                Recent.Add(a, a.Name, Fmt.Time(a.AdjustedAt), a.BatchNo, a.QtyBefore, a.QtyAfter,
                    a.QtyChange > 0 ? "+" + a.QtyChange : a.QtyChange.ToString(),
                    Reasons.FirstOrDefault(x => x.Value == a.Reason).Text, a.Note, a.User);
            Theme.ApplySort(Recent);
            Theme.FitColumns(Recent);
        }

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
                    Batches.Items.Add(new Choice { Id = b.Id, Qty = b.RemainingQty, Text = $"{b.BatchNo}  exp {b.ExpiryDate}  ({b.RemainingQty})" });
                if (Batches.Items.Count > 0) Batches.SelectedIndex = 0;
                else Say("This item has no batches yet.");
            }
            ShowFigures();
        }

        private void ShowFigures()
        {
            var batch = Batches.SelectedItem as Choice;
            Current.Text = batch == null ? "-" : batch.Qty.ToString();
            Difference.Text = batch == null || !int.TryParse(Counted.Text.Trim(), out int counted) || counted < 0 ? "-"
                : counted > batch.Qty ? "+" + (counted - batch.Qty) : (counted - batch.Qty).ToString();
        }

        internal async Task Save()
        {
            var batch = Batches.SelectedItem as Choice;
            if (batch == null) { Ui.Error("Find the item and choose a batch."); return; }
            if (!int.TryParse(Counted.Text.Trim(), out int counted) || counted < 0) { Ui.Error("Enter the counted quantity."); return; }
            if (counted == batch.Qty) { Ui.Error("The counted quantity is the same as the current one."); return; }
            string reason = Reasons[Reason.SelectedIndex].Value;
            if (reason == "other" && Note.Text.Trim() == "") { Ui.Error("Write a note to say why."); return; }
            if (!Ui.Confirm($"Change batch quantity from {batch.Qty} to {counted}?")) return;

            try
            {
                await Api.Post<StockAdjustmentList>("stock-adjustments", new StockAdjustmentRequest
                {
                    Lines = new List<StockAdjustmentLine>
                    {
                        new StockAdjustmentLine { BatchId = batch.Id, CountedQty = counted, ExpectedQty = batch.Qty, Reason = reason, Note = Note.Text }
                    }
                });
            }
            catch (ApiException ex) when (ex.Code == "stock_changed")
            {
                await LoadBatches();        // show the new figure before another try
                throw;
            }
            Note.Text = "";
            Reason.SelectedIndex = 0;
            await LoadBatches();
            await LoadData();
            Say("Stock adjusted.");
        }
    }
}
