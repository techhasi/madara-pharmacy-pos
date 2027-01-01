using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;
using Madara.Shared;

namespace Madara.Client.Views
{
    /// <summary>
    /// Counting the shelves: the system quantity stays hidden while counting. The owner and chosen staff then look at
    /// the differences and post them as "counted" stock adjustments.
    /// </summary>
    public class StockCountView : View
    {
        public override string Title => "Stock count";

        internal readonly ComboBox Counts;
        internal readonly TextBox Search, Counted;
        internal readonly CheckBox Uncounted;
        internal readonly ListView Batches, Differences;
        internal readonly Label Summary, Empty;
        internal readonly Button NewButton, ReviewButton, PostButton, CancelButton, SaveButton, NoteButton, RemoveButton;
        private readonly Control _entry, _batchCard, _differenceCard;
        private bool _review, _canPost, _somePosted;
        private string _revision;

        private class Choice
        {
            public StockCountDto Count;
            public override string ToString() => $"{Count.Name}  ({Scope(Count)}){(Count.Status == "open" ? "" : " - " + Count.Status)}";
        }

        private StockCountDto Current => (Counts.SelectedItem as Choice)?.Count;

        public StockCountView(Api api) : base(api)
        {
            Counts = Make.Combo(260);
            Counts.SelectionChangeCommitted += (s, e) => { _review = false; Run(Reload); };
            NewButton = Theme.KeyHint(Make.Button("New count", () => Run(NewCount), Theme.Accent), "Ctrl+N");
            ReviewButton = Theme.KeyHint(Make.Button("Review differences", () => Run(ToggleReview)), "F6");
            PostButton = Theme.KeyHint(Make.Button("Post differences", () => Run(Post), Color.DarkGreen), "F9");
            CancelButton = Make.Button("Cancel count", () => Run(CancelCount), Color.Firebrick);

            RemoveButton = Theme.KeyHint(Make.Button("Remove figure", () => Run(RemoveFigure)), "Del");

            Search = Make.Box(220, () => Run(Find));
            Uncounted = new CheckBox { Text = "Not counted only", AutoSize = true, Margin = new Padding(8, 12, 8, 4) };
            Uncounted.CheckedChanged += (s, e) => Run(Reload);
            Counted = Make.Box(90, () => Run(Save));
            SaveButton = Theme.KeyHint(Make.Button("Save count", () => Run(Save), Color.DarkGreen), "Enter");
            NoteButton = Theme.KeyHint(Make.Button("Not in the system", () => Run(AddNote)), "F7");

            Batches = Make.Grid("Item:220", "Code:80", "Rack:60", "Batch:90", "Expiry:90", "Counted:80:r");
            Differences = Make.Grid("Item:200", "Batch:80", "Expiry:90", "Expected:75:r", "Counted:75:r", "Difference:80:r", "Held:55:r", "Note:150", "By:90");
            Theme.KeepColumnsFitted(Batches);
            Theme.KeepColumnsFitted(Differences);
            Batches.SelectedIndexChanged += (s, e) => Counted.Text = Batches.Selected<CountBatch>()?.CountedQty?.ToString() ?? "";
            Batches.ItemActivate += (s, e) => Counted.Focus();

            _batchCard = Make.Fill(Batches);
            _differenceCard = Make.Fill(Differences);
            _differenceCard.Visible = false;
            Empty = new Label { Dock = DockStyle.Top, Height = 28, ForeColor = Theme.Muted, TextAlign = ContentAlignment.MiddleLeft, Visible = false };
            Summary = new Label { Dock = DockStyle.Bottom, Height = 40, ForeColor = Theme.Muted, TextAlign = ContentAlignment.MiddleLeft };
            _entry = Make.Row(DockStyle.Top, Make.Field("Item code / barcode / name / batch", Search, 240),
                Theme.KeyHint(Make.Button("Find", () => Run(Find)), "Enter"), Uncounted,
                Make.Field("Counted qty", Counted, 110), SaveButton, NoteButton);

            Controls.Add(_batchCard);
            Controls.Add(_differenceCard);
            Controls.Add(Empty);
            Controls.Add(Summary);
            // docked from the top in reverse order
            Controls.Add(_entry);
            Controls.Add(Make.Row(DockStyle.Top, Make.Field("Count", Counts, 280), NewButton, ReviewButton, RemoveButton, PostButton, CancelButton));
        }

        public override void Activated() => Run(LoadData);

        public override bool HandleKey(Keys key)
        {
            if (key == Keys.Delete && (Batches.Focused || Differences.Focused)) { Run(RemoveFigure); return true; }
            var button = key == (Keys.Control | Keys.N) ? NewButton : key == Keys.F6 ? ReviewButton
                : key == Keys.F7 ? NoteButton : key == Keys.F9 ? PostButton : null;
            if (button == null || !button.Visible || !button.Enabled) return false;
            button.PerformClick();
            return true;
        }

        private static string Scope(StockCountDto c)
            => c.Scope == "rack" ? "rack " + c.Rack : c.Scope == "supplier" ? c.SupplierName : "everything";

        internal async Task LoadData()
        {
            int? chosen = Current?.Id;
            var r = await Api.Get<StockCountList>("stock-counts");
            _canPost = r.CanPost;
            Counts.Items.Clear();
            foreach (var c in r.Counts) Counts.Items.Add(new Choice { Count = c });
            if (Counts.Items.Count > 0)
                Counts.SelectedIndex = Math.Max(0, r.Counts.FindIndex(c => c.Id == chosen));     // open ones come first
            await Reload();
        }

        private async Task Reload()
        {
            var count = Current;
            bool open = count?.Status == "open";
            if (!_canPost) _review = false;
            ReviewButton.Text = _review ? "Back to counting" : "Review differences";
            ReviewButton.Visible = _canPost && count != null;
            PostButton.Visible = CancelButton.Visible = _canPost && open;
            PostButton.Enabled = _review;           // only what has been looked at is posted
            _entry.Visible = open && !_review;
            RemoveButton.Visible = open;
            _batchCard.Visible = !_review;
            _differenceCard.Visible = _review;
            Counted.Text = "";

            Batches.Items.Clear();
            Differences.Items.Clear();
            Summary.Text = "";
            if (count == null)
            {
                Say2("No stock count yet. Press New count to start one.");
                return;
            }
            var detail = await Api.Get<StockCountDetail>($"stock-counts/{count.Id}" + (_review ? "?review=true" : ""));
            _revision = detail.Revision;
            _somePosted = detail.Lines.Any(l => l.Posted);
            var notes = detail.Lines.Count(l => l.BatchId == 0);
            Summary.Text = $"{detail.Lines.Count - notes} batch(es) counted, {detail.Uncounted} not counted" +
                           (notes > 0 ? $", {notes} noted as not in the system" : "") + ".";
            if (_review) ShowDifferences(detail);
            else if (open) await ShowBatches(count.Id);
            else Say2($"This count is {count.Status}." + (_canPost ? " Press Review differences to see it." : ""));
        }

        /// <summary>The line above the list: why it is empty, or nothing.</summary>
        private void Say2(string text)
        {
            Empty.Text = text;
            Empty.Visible = text != "";
        }

        private async Task ShowBatches(int id)
        {
            var r = await Api.Get<CountBatchList>($"stock-counts/{id}/batches?q={Uri.EscapeDataString(Search.Text.Trim())}" +
                                                  (Uncounted.Checked ? "&uncounted=true" : ""));
            Batches.Items.Clear();
            foreach (var b in r.Batches)
                Batches.Add(b, b.Name, b.Code, b.Rack, b.BatchNo, b.ExpiryDate, b.Posted ? b.CountedQty + " posted" : b.CountedQty?.ToString());
            Theme.ApplySort(Batches);
            Theme.FitColumns(Batches);
            Say2(r.Total == 0 ? (Uncounted.Checked && Search.Text.Trim() == "" ? "Everything in this count has been counted." : "No batch matches in this count.")
                : r.Total > r.Batches.Count ? $"Showing the first {r.Batches.Count} of {r.Total}. Search to find the rest." : "");
        }

        private void ShowDifferences(StockCountDetail detail)
        {
            foreach (var l in detail.Lines)
            {
                bool note = l.BatchId == 0;
                var row = Differences.Add(l, note ? l.Note : l.Name, l.BatchNo, l.ExpiryDate, l.Expected, l.CountedQty,
                    note ? "" : l.Difference > 0 ? "+" + l.Difference : l.Difference.ToString(), l.Held > 0 ? l.Held.ToString() : "",
                    note ? "Not in the system" : l.Posted ? "Posted" : l.Held > 0 && l.Difference != 0 ? "Held by a slip"
                        : l.SoldDuringCount ? "Sold during count" : "", l.CountedBy);
                if (!l.Posted && !note && l.Difference != 0) row.BackColor = l.Held > 0 ? Theme.TintRed : Theme.TintOrange;
            }
            Theme.ApplySort(Differences);
            Theme.FitColumns(Differences);
            Say2(detail.Lines.Count == 0 ? "Nothing has been counted yet." : "");
        }

        internal async Task NewCount()
        {
            var options = await Api.Get<StockCountOptions>("stock-counts/options");
            var given = Ui.Ask("New stock count", new[]
            {
                Field.Text("name", "Name", "Count " + DateTime.Today.ToString("yyyy-MM-dd")),
                Field.Choice("scope", "What to count", new[] { "Everything", "One rack", "One supplier" })
            });
            if (given == null) return;
            var request = new CreateStockCountRequest { Name = given["name"], Scope = "all" };
            if (given["scope"] == "One rack")
            {
                if (options.Racks.Count == 0) { Ui.Error("No product has a rack yet. Set the rack on the product first."); return; }
                var rack = Ui.Ask("Which rack", new[] { Field.Choice("rack", "Rack", options.Racks.ToArray()) });
                if (rack == null) return;
                request.Scope = "rack";
                request.Rack = rack["rack"];
            }
            else if (given["scope"] == "One supplier")
            {
                if (options.Suppliers.Count == 0) { Ui.Error("There is no supplier yet."); return; }
                var supplier = Ui.Ask("Which supplier", new[] { Field.Choice("supplier", "Supplier", options.Suppliers.Select(s => s.Name).ToArray()) });
                if (supplier == null) return;
                request.Scope = "supplier";
                request.SupplierId = options.Suppliers.FirstOrDefault(s => s.Name == supplier["supplier"])?.Id;
            }
            var made = await Api.Post<StockCountDto>("stock-counts", request);
            _review = false;
            Search.Text = "";
            Counts.SelectedItem = null;
            await LoadData();
            Counts.SelectedItem = Counts.Items.Cast<Choice>().FirstOrDefault(c => c.Count.Id == made.Id);
            await Reload();
            Say("Count started.");
        }

        internal async Task Find()
        {
            if (Current == null) return;
            await ShowBatches(Current.Id);
            // one match: the quantity can be typed at once
            if (Batches.Items.Count == 1) { Batches.Items[0].Selected = true; Counted.Focus(); }
        }

        internal async Task Save()
        {
            var count = Current;
            var batch = Batches.Selected<CountBatch>();
            if (count == null || batch == null) { Ui.Error("Choose the batch that was counted."); return; }
            if (batch.Posted) { Ui.Error("This batch is already posted."); return; }
            string text = Counted.Text.Trim();
            int qty = 0;
            // an empty box takes an earlier figure out again
            if (text == "" ? batch.CountedQty == null : !int.TryParse(text, out qty) || qty < 0)
            {
                Ui.Error("Enter the counted quantity.");
                return;
            }
            try
            {
                await Put(count.Id, new CountEntry { BatchId = batch.BatchId, CountedQty = text == "" ? (int?)null : qty, Seen = batch.Seen });
            }
            catch (ApiException ex) when (ex.Code == "stock_moved")
            {
                await Reload();         // a fresh stamp for the recount
                throw;
            }
            int next = Batches.SelectedIndices[0] + 1;
            await Reload();
            if (Search.Text.Trim() != "") { Search.Text = ""; await ShowBatches(count.Id); Search.Focus(); }
            else if (Uncounted.Checked) next--;
            if (next >= 0 && next < Batches.Items.Count && Search.Text == "")
            {
                Batches.Items[next].Selected = true;
                Batches.EnsureVisible(next);
                Counted.Focus();
            }
            Say(text == "" ? $"Figure removed for {batch.Name}." : $"Saved {qty} for {batch.Name} {batch.BatchNo}.");
        }

        /// <summary>Takes out a counted figure, or a "not in the system" note, that has not been posted.</summary>
        internal async Task RemoveFigure()
        {
            var count = Current;
            if (count == null) return;
            CountEntry entry;
            string what;
            if (_review)
            {
                var line = Differences.Selected<StockCountLine>();
                if (line == null) { Ui.Error("Choose the note to remove."); return; }
                if (line.BatchId != 0) { Ui.Error("Go back to counting to remove a counted figure."); return; }
                entry = new CountEntry { LineId = line.LineId };
                what = $"the note \"{line.Note}\"";
            }
            else
            {
                var batch = Batches.Selected<CountBatch>();
                if (batch == null || batch.CountedQty == null) { Ui.Error("Choose a batch that has a counted figure."); return; }
                if (batch.Posted) { Ui.Error("This batch is already posted."); return; }
                entry = new CountEntry { BatchId = batch.BatchId, Seen = batch.Seen };
                what = $"the figure {batch.CountedQty} for {batch.Name}, batch {batch.BatchNo}";
            }
            // the figure is saved already, so it is asked first
            if (!Ui.ConfirmDestructive($"Remove {what} from the count?")) return;
            await Put(count.Id, entry);
            await Reload();
            Say("Removed from the count.");
        }

        private Task Put(int countId, CountEntry entry)
            => Api.Put<StockCountDto>($"stock-counts/{countId}/lines", new CountEntriesRequest { Lines = new List<CountEntry> { entry } });

        internal async Task AddNote()
        {
            var count = Current;
            if (count == null) return;
            var given = Ui.Ask("Found on the shelf but not in the system",
                new[] { Field.Text("note", "Item, batch, expiry"), Field.Text("qty", "Quantity") });
            if (given == null) return;
            if (given["note"].Trim() == "" || !int.TryParse(given["qty"].Trim(), out int qty) || qty < 0)
            {
                Ui.Error("Say what was found and how many.");
                return;
            }
            await Put(count.Id, new CountEntry { Note = given["note"], CountedQty = qty });
            await Reload();
            Say("Noted. Stock is not changed: enter it through goods received or stock adjustment.");
        }

        internal async Task ToggleReview()
        {
            _review = !_review;
            await Reload();
        }

        internal async Task Post()
        {
            var count = Current;
            if (count == null || !_review) return;
            var lines = Differences.Items.Cast<ListViewItem>().Select(i => (StockCountLine)i.Tag).Where(l => l.BatchId != 0 && !l.Posted).ToList();
            int changes = lines.Count(l => l.Difference != 0);
            if (!Ui.ConfirmDestructive(lines.Count == 0 && _somePosted ? "Close this count as posted?"
                    : $"Post {changes} difference(s) to stock?\nBatches that were not counted stay as they are.")) return;
            StockCountPostResult r;
            try { r = await Api.Post<StockCountPostResult>($"stock-counts/{count.Id}/post", new PostStockCountRequest { Revision = _revision }); }
            catch (ApiException ex) when (ex.Code == "count_changed")
            {
                await Reload();         // show what is there now
                throw;
            }
            await LoadData();
            string done = $"{r.Posted} batch(es) adjusted, {r.Unchanged} already right.";
            Say(done);
            if (r.Refused.Count > 0)
                Ui.Info(done + $"\n\nNot posted; the count stays open:\n" +
                        string.Join("\n", r.Refused.Take(15).Select(x => $"{x.Name} {x.BatchNo}: {x.Reason}")) +
                        (r.Refused.Count > 15 ? $"\n... and {r.Refused.Count - 15} more" : ""));
            else if (r.Noted > 0)
                Ui.Info(done + $"\n\n{r.Noted} note(s) about stock not in the system still need goods received or an adjustment.");
        }

        internal async Task CancelCount()
        {
            var count = Current;
            if (count == null || !Ui.ConfirmDestructive(_somePosted
                    ? $"Close the count \"{count.Name}\"?\nWhat was already posted stays; the other figures are not posted."
                    : $"Cancel the count \"{count.Name}\"?\nIts figures are not posted.")) return;
            var closed = await Api.Post<StockCountDto>($"stock-counts/{count.Id}/cancel", new { });
            _review = false;
            await LoadData();
            Say(closed.Status == "posted" ? "Count closed as posted." : "Count cancelled.");
        }
    }
}
