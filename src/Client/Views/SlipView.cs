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
    public class BatchList { public List<BatchDto> Batches = new List<BatchDto>(); }

    internal class CartLine
    {
        public int ItemId, BatchId, Qty;
        public long Price;
        public string Name, BatchNo, Expiry;
        public ItemDto Item;
    }

    /// <summary>Search items, build a slip, print its barcode (US-01, US-02).</summary>
    public partial class SlipView : View
    {
        public override string Title => "Slip";

        internal readonly TextBox Search, Qty;
        internal readonly ListView Items, Cart;
        internal readonly Label Total;
        internal readonly CustomerPicker Customer;
        internal readonly List<CartLine> Lines = new List<CartLine>();
        internal readonly TextBox LineQty;      // typed over the Qty cell of a line on the slip
        private CartLine _editing;
        private readonly Timer _debounce = new Timer { Interval = 150 };
        private int _searchNo;

        private readonly CardPanel _results;
        private readonly Label _expiry, _count, _info, _caption;
        private bool _resultsShown;

        public override string MenuText => "Sale";

        public SlipView(Api api) : base(api)
        {
            Search = Make.Box(330, () => Run(ScanOrPick));
            Qty = Make.Box(60, () => Run(AddSelected));
            Qty.Text = "1";
            Items = Make.Grid("Name:200", "Pack:80", "Code:70", "Generic:125", "Price:80:r", "Stock:60:r", "Rack:55", "Expiry:115");
            Cart = Make.Grid("Code:80", "Description:220", "Batch:70", "Expiry:115", "Qty:85", "Price:85:r", "Amount:100:r");
            Theme.DisableSort(Cart);
            ColumnFit.Keep(Items, 0, 220, "Code", "Generic", "Rack", "Pack");
            ColumnFit.Keep(Cart, 1, 220, "Expiry", "Price");
            Cart.Columns[4].TextAlign = HorizontalAlignment.Center;

            LineQty = new TextBox { Name = "lineQty", Visible = false, BorderStyle = BorderStyle.FixedSingle, TextAlign = HorizontalAlignment.Center };
            Cart.Controls.Add(LineQty);
            // going to one of this screen's buttons keeps the entry, so that the button can refuse (see Guard)
            LineQty.Leave += (s, e) => { if (!(Active() is ButtonBase button && Contains(button))) Abandon(); };
            // the entry sits over one row: it must not stay there when the rows move
            LineQty.MouseWheel += (s, e) => Abandon();
            Cart.MouseWheel += (s, e) => Abandon();
            // a resize or column fit (often a deferred one, just after a scan) moves the entry with its cell; it does not
            // cancel it, or a quick Enter after a scan could find the entry gone and Esc would then start a new sale
            Cart.SizeChanged += (s, e) => KeepOverCellSoon();
            Cart.ColumnWidthChanged += (s, e) => KeepOverCellSoon();

            // top: the single entry line
            _info = Make.Label("");
            _info.Margin = new Padding(8, 2, 2, 0);
            _info.Font = Theme.Small;
            Search.Font = Qty.Font = Theme.Input;
            var find = Make.Field("Item code or name  F3", Search, 300);
            var add = Theme.KeyHint(Make.Button("Add", Guard(() => Run(AddSelected)), Color.ForestGreen), "F2");
            add.MinimumSize = new Size(100, 36);
            Customer = new CustomerPicker(api, a => Run(a), 210);
            var row = Make.Row(DockStyle.Top, find, Make.Field("Qty", Qty, 72), add, Customer.Panel);
            var entry = new CardPanel { Dock = DockStyle.Top, Height = 80, Padding = new Padding(8, 8, 8, 6) };
            entry.Controls.Add(row);
            // the search box takes what the other controls leave
            entry.SizeChanged += (s, e) => find.Width = Math.Max(160, Math.Min(520,
                entry.Width - entry.Padding.Horizontal - row.Controls.Cast<Control>().Where(c => c != find).Sum(c => c.Width + c.Margin.Horizontal) - find.Margin.Horizontal - 4));

            // middle: matches appear above the bill lines while you search
            _results = new CardPanel { Dock = DockStyle.Top, Height = 190, Visible = false };
            _results.Controls.Add(Items);
            _caption = new Label { Dock = DockStyle.Top, Height = 22, Font = Theme.Strong, Visible = false, UseMnemonic = false, AutoEllipsis = true };
            _results.Controls.Add(_caption);

            _expiry = Make.Label("", bold: true);
            _expiry.UseMnemonic = false;
            _expiry.AutoEllipsis = true;
            _expiry.Margin = new Padding(0);
            _expiry.Dock = DockStyle.Bottom;
            _expiry.AutoSize = false;
            _expiry.Height = 30;
            _expiry.TextAlign = ContentAlignment.MiddleLeft;
            // after the layout has finished: words changed during it leave a docked label at its small default size
            _expiry.SizeChanged += (s, e) => { if (_expiry.IsHandleCreated) _expiry.BeginInvoke((Action)WriteExpiry); };
            var lines = new CardPanel { Dock = DockStyle.Fill };
            lines.Controls.Add(Cart);
            lines.Controls.Add(_expiry);

            // bottom: item count and actions on the left, the total and save on the right
            var confirm = Theme.KeyHint(Make.Button("Save slip", Guard(() => Run(Confirm)), Color.SteelBlue), "F5");
            confirm.AutoSize = false;
            confirm.Dock = DockStyle.Right;
            confirm.Width = 160;
            Total = Make.Label("Total Rs 0.00", bold: true);
            Total.Dock = DockStyle.Fill;
            Total.AutoSize = false;
            Total.Font = Theme.Figure;
            Total.TextAlign = ContentAlignment.MiddleRight;
            Theme.Fit(Total, Theme.Figure, Theme.Heading, Theme.Strong);
            // fitting the font resets the label to its small default size while the window is laying out; dock it again
            void Redock()
            {
                if (Total.IsHandleCreated) Total.BeginInvoke((Action)(() => Total.Parent?.PerformLayout()));
            }
            Total.SizeChanged += (s, e) => Redock();
            Total.HandleCreated += (s, e) => Redock();
            _count = Make.Label("Number of items: 0");
            _count.ForeColor = Theme.Muted;
            _count.Font = Theme.Small;
            var actions = Make.Row(DockStyle.Top, Theme.KeyHint(Make.Button("Remove", Guard(RemoveSelected)), "Del"),
                Theme.KeyHint(Make.Button("Set qty", Guard(() => EditQty(Cart.Selected<CartLine>()))), "Enter"), Theme.KeyHint(Make.Button("New sale", Guard(Clear)), "Esc"));
            if (api.Is("assistant", "cashier", "owner")) actions.Controls.Add(Theme.KeyHint(Make.Button("Return", Guard(() => Go("Returns"))), "F9"));
            // all the actions on one row: Return must not wrap under the others, out of sight
            actions.WrapContents = false;
            var left = new Panel { Dock = DockStyle.Left, Width = Math.Max(370, actions.Controls.Cast<Control>().Sum(c => c.GetPreferredSize(Size.Empty).Width + c.Margin.Horizontal) + 4) };
            var about = Make.Row(DockStyle.Top, _count, _info);
            about.Padding = new Padding(0);
            about.WrapContents = false;     // a long name must not push the buttons under it out of sight
            _count.Margin = new Padding(4, 2, 2, 0);
            _info.AutoSize = false;
            _info.AutoEllipsis = true;
            _info.Size = new Size(left.Width - TextRenderer.MeasureText("Number of items: 000", Theme.Small).Width - 24,
                TextRenderer.MeasureText("Ag", Theme.Small).Height + 1);
            left.Controls.Add(actions);
            left.Controls.Add(about);
            var bottom = new CardPanel { Dock = DockStyle.Bottom, Height = 92 };
            bottom.Controls.Add(Total);
            bottom.Controls.Add(confirm);
            bottom.Controls.Add(left);

            Controls.Add(lines);
            Controls.Add(BuildTools());
            Controls.Add(_results);
            Controls.Add(BuildFavouriteRow());
            Controls.Add(new Panel { Dock = DockStyle.Top, Height = 8 });
            Controls.Add(entry);
            Controls.Add(new Panel { Dock = DockStyle.Bottom, Height = 8 });
            Controls.Add(bottom);
            Controls.Add(new Label
            {
                Name = "keys", Dock = DockStyle.Bottom, Height = 20, Font = Theme.Px("Segoe UI", 8f), ForeColor = Theme.Muted,
                TextAlign = ContentAlignment.BottomCenter, AutoEllipsis = true, UseMnemonic = false,
                Text = "F2 Add · F3 Find · F4 Alternatives · F5 Save · F6 Hold · F7 Held · F8 Batch · " +
                       (api.Is("assistant", "cashier", "owner") ? "F9 Return · " : "") +
                       "F10-F12, Alt+1-9 Favourites · Enter Qty · Del Remove · Esc New"
            });
            // a small window gives the matches less room, so the slip stays readable
            SizeChanged += (s, e) => _results.Height = Math.Max(110, Math.Min(190, (Height - 270) / 2));

            Search.TextChanged += (s, e) => { _debounce.Stop(); _debounce.Start(); };
            _debounce.Tick += async (s, e) =>
            {
                _debounce.Stop();
                try { await DoSearch(Search.Text.Trim()); }
                catch (ApiException ex) { Say(ex.Message); }
            };
            Items.ItemActivate += (s, e) => Run(AddSelected);
            Cart.SelectedIndexChanged += (s, e) => ShowExpiry(Cart.Selected<CartLine>());
            Cart.MouseClick += (s, e) => CartClicked(e.Location);
            Cart.MouseDoubleClick += (s, e) => CartDoubleClicked(e.Location);
            Disposed += (s, e) => _debounce.Dispose();
        }

        public override void Activated()
        {
            ShowInfo();
            RefreshBands();
            RefreshFavourites();
            Abandon();
            Search.Focus();
        }

        private Control Active()
        {
            Control active = FindForm();
            while (active is ContainerControl box && box.ActiveControl != null) active = box.ActiveControl;
            return active;
        }

        /// <summary>Now, and again once the column fit that follows a resize has run (it is posted, not done at once).</summary>
        private void KeepOverCellSoon()
        {
            if (_editing == null) return;
            KeepOverCell();
            if (Cart.IsHandleCreated) Cart.BeginInvoke((Action)KeepOverCell);
        }

        /// <summary>Puts the entry back over its line's Qty cell; cancels it if that line is no longer shown.</summary>
        private void KeepOverCell()
        {
            if (_editing == null) return;
            var row = Cart.Items.Cast<ListViewItem>().FirstOrDefault(r => r.Tag == _editing);
            var cell = row?.SubItems[4].Bounds ?? Rectangle.Empty;
            if (row == null || cell.Width <= 0 || !Cart.ClientRectangle.IntersectsWith(cell)) { Abandon(); return; }
            LineQty.Bounds = cell;
        }

        private void Abandon()
        {
            if (_editing == null) return;
            CloseQty();
            Say("Quantity not changed.");
        }

        /// <summary>A button clicked while a quantity is half typed does nothing but say so, as F5 does.</summary>
        private Action Guard(Action action) => () =>
        {
            if (_editing == null) { action(); return; }
            LineQty.Focus();
            Say("Press Enter or Esc first.");
        };

        public override bool HandleKey(Keys key)
        {
            // Tab can carry the focus from a button on to another box: Enter there must not be taken for the entry's
            if (_editing != null && Active() != LineQty && !(Active() is ButtonBase)) Abandon();
            if (_editing != null)
            {
                if (key == Keys.Enter) Run(CommitQty);
                else if (key == Keys.Escape) CloseQty();
                // a half-typed quantity must not be left behind by a save, a hold or another item
                else if ((key >= Keys.F1 && key <= Keys.F12) || FavouriteKey(key) >= 0 || key == (Keys.Control | Keys.U))
                    Say("Press Enter or Esc first.");
                else return false;
                return true;
            }
            if (key == Keys.F2) Run(AddSelected);
            else if (key == Keys.F3) { Search.Focus(); Search.SelectAll(); }
            else if (key == (Keys.Control | Keys.U)) Customer.Focus();
            else if (key == Keys.F5) Run(Confirm);
            else if (key == Keys.F4) Run(Alternatives);
            else if (key == Keys.F6) Run(Hold);
            else if (key == Keys.F7) Run(HeldSales);
            else if (key == Keys.F8) Run(ChangeBatch);
            else if (FavouriteKey(key) >= 0) Run(() => AddFavourite(FavouriteKey(key)));
            else if (key == Keys.F9) Go("Returns");
            else if (key == Keys.Escape) Clear();
            else if (key == Keys.Delete && Cart.Focused) RemoveSelected();
            else if (key == Keys.Enter && Cart.Focused && Cart.Selected<CartLine>() is CartLine edit) EditQty(edit);
            else if (Cart.Focused && Digit(key) >= 0 && Cart.Selected<CartLine>() is CartLine typed) EditQty(typed, Digit(key).ToString(CultureInfo.InvariantCulture));
            else if (Cart.Focused && Cart.Selected<CartLine>() is CartLine more && (key == Keys.Add || key == Keys.Oemplus)) Run(() => Change(more, 1));
            else if (Cart.Focused && Cart.Selected<CartLine>() is CartLine less && (key == Keys.Subtract || key == Keys.OemMinus)) Run(() => Change(less, -1));
            else return false;
            return true;
        }

        private static int Digit(Keys key)
        {
            if (key >= Keys.D0 && key <= Keys.D9) return key - Keys.D0;
            if (key >= Keys.NumPad0 && key <= Keys.NumPad9) return key - Keys.NumPad0;
            return -1;
        }

        private void HideResults()
        {
            Items.Items.Clear();
            _results.Visible = _resultsShown = false;
            _caption.Visible = false;
            ShowFavouriteRow();
        }

        private void ShowResults(List<ItemDto> found, string caption = null)
        {
            Items.Items.Clear();
            _results.Visible = _resultsShown = found.Count > 0;
            _caption.Text = caption;
            _caption.Visible = caption != null;
            ShowFavouriteRow();
            foreach (var item in found)
            {
                var row = Items.Add(item, item.Name, $"{item.PackSize} {item.UnitName}".Trim(), item.Code, item.GenericName, Money.Format(PriceOf(item)), item.AvailableQty, item.RackLocation, item.NearestExpiry);
                if (item.AvailableQty == 0) row.ForeColor = Theme.Muted;
            }
            Theme.ResetSort(Items);      // Enter adds the first row, which must be the best match
            ColumnFit.Fit(Items);
            if (Items.Items.Count > 0) Items.Items[0].Selected = true;
        }

        internal Label ExpiryBar => _expiry;
        private List<int> _bands;

        /// <summary>The shop's expiry bands, the same as the Expiry notices list uses.</summary>
        private async Task LoadBands()
        {
            var shop = await Api.Get<ShopDto>("shop");
            _bands = (shop.ExpiryBands ?? "").Split(',')
                .Select(v => int.TryParse(v.Trim(), out int d) ? d : 0).Where(d => d > 0).Distinct().OrderBy(d => d).ToList();
        }

        private async void RefreshBands()
        {
            try { await LoadBands(); }
            catch (ApiException ex) { Say(ex.Message); }
        }

        /// <summary>A bar "Expires 2027-01-04 — 5 days" or "— 7 months", tinted by the shop's expiry band.</summary>
        private void ShowExpiry(CartLine line)
        {
            if (line == null || !DateTime.TryParseExact(line.Expiry, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
            {
                _expiryName = _expiry.Text = "";
                _expiry.BackColor = Theme.Card;
                return;
            }
            int days = (date - DateTime.Today).Days;
            int months = (date.Year - DateTime.Today.Year) * 12 + date.Month - DateTime.Today.Month;
            if (DateTime.Today.AddMonths(months) > date) months--;
            string left = days < 0 ? "expired" : months >= 1 ? $"{months} month{(months == 1 ? "" : "s")}" : $"{days} day{(days == 1 ? "" : "s")}";
            _expiryName = line.Name;
            _expiryDue = $":  Expires {line.Expiry} \u2014 {left}";
            WriteExpiry();
            _expiry.BackColor = Theme.ExpiryBandTint(days, (IReadOnlyList<int>)_bands ?? new int[0]);
        }

        private string _expiryName = "", _expiryDue = "";

        /// <summary>A long medicine name is shortened so that the date and the time left are always seen.</summary>
        private void WriteExpiry()
        {
            if (string.IsNullOrEmpty(_expiryName)) return;
            int room = _expiry.Width - 8;
            bool Fits(string words) => TextRenderer.MeasureText(words, _expiry.Font, Size.Empty, TextFormatFlags.NoPrefix).Width <= room;
            string text = _expiryName + _expiryDue;
            // by whole characters as read: a Sinhala vowel sign stays with its letter
            var starts = StringInfo.ParseCombiningCharacters(_expiryName);
            for (int keep = starts.Length - 1; keep > 0 && !Fits(text); keep--)
                text = _expiryName.Substring(0, starts[keep]).TrimEnd() + "..." + _expiryDue;
            _expiry.Text = text;
        }

        internal async Task<ItemSearchResponse> DoSearch(string q)
        {
            int no = ++_searchNo;
            if (q.Length == 0) { HideResults(); return null; }
            var found = await Api.Get<ItemSearchResponse>("items/search?limit=50&q=" + Uri.EscapeDataString(q));
            if (no != _searchNo) return null;       // a newer search has overtaken this one

            ShowResults(found.Items);
            Say($"{found.Total} item(s)");
            return found;
        }

        /// <summary>Enter in the search box: a scanned barcode goes straight onto the slip with quantity 1.</summary>
        internal async Task ScanOrPick()
        {
            _debounce.Stop();
            // Enter on an empty box types the quantity of the line just scanned (or picked on the slip). The focus stays
            // in Search after a scan, never on the slip: a scanner types digits and Enter, and the next barcode must not
            // be read as a quantity. A scanner does not send Enter alone.
            if (Search.Text.Trim().Length == 0 && !_resultsShown && Cart.Selected<CartLine>() is CartLine last) { EditQty(last); return; }
            var found = await DoSearch(Search.Text.Trim());
            if (found == null) return;
            var scanned = found.BarcodeItemId == null ? null : found.Items.FirstOrDefault(i => i.Id == found.BarcodeItemId);
            if (scanned != null)
            {
                if (await Add(scanned, 1)) { Search.Clear(); HideResults(); Say("Added. Enter: quantity."); }
            }
            else if (found.Items.Count == 1) { Qty.Focus(); Qty.SelectAll(); }
            else Items.Focus();
        }

        internal async Task AddSelected()
        {
            var item = Items.Selected<ItemDto>();
            if (item == null) return;
            if (!int.TryParse(Qty.Text.Trim(), out int qty) || qty <= 0) { Ui.Error("Quantity must be a whole number above zero."); return; }
            if (await Add(item, qty)) { Qty.Text = "1"; Search.Clear(); HideResults(); Search.Focus(); }
        }

        /// <summary>
        /// Takes stock from the batch that expires first, moving to the next when it runs out. A resumed sale asks for
        /// the batch it had first.
        /// </summary>
        private async Task<bool> Add(ItemDto item, int qty, int? batch = null, bool typedTotal = false)
        {
            if (Wholesale && item.WholesalePriceCents <= 0) { Ui.Error($"{item.Name} has no wholesale price."); return false; }
            if (_bands == null) await LoadBands();
            var batches = (await Api.Get<BatchList>($"items/{item.Id}/batches")).Batches
                          .OrderByDescending(b => b.Id == batch).ToList();      // stable: the rest stay by expiry
            var take = new List<CartLine>();
            int wanted = qty;
            foreach (var b in batches)
            {
                int free = b.AvailableQty + Reserved(b.Id) - Lines.Where(l => l.BatchId == b.Id).Sum(l => l.Qty);
                int n = Math.Min(free, wanted);
                if (n <= 0) continue;
                take.Add(new CartLine
                {
                    ItemId = item.Id, BatchId = b.Id, Qty = n, Price = PriceOf(item), Name = item.Name,
                    BatchNo = b.BatchNo, Expiry = b.ExpiryDate, Item = item
                });
                wanted -= n;
                if (wanted == 0) break;
            }
            if (wanted > 0)
            {
                // a typed quantity is the total on the sale, so the limit is told as a total too
                Ui.Error(typedTotal ? $"Only {OnSale(item.Id) + qty - wanted} of {item.Name} in stock." : $"Only {qty - wanted} of {item.Name} can be added.");
                return false;
            }

            foreach (var line in take)
            {
                var existing = Lines.FirstOrDefault(l => l.BatchId == line.BatchId);
                if (existing != null) existing.Qty += line.Qty;
                else Lines.Add(line);
            }
            ShowCart();
            var added = Lines.First(l => l.BatchId == take.Last().BatchId);
            SelectLine(added);
            ShowExpiry(added);
            return true;
        }

        private void SelectLine(CartLine line)
        {
            var row = Cart.Items.Cast<ListViewItem>().FirstOrDefault(r => r.Tag == line);
            if (row == null) return;
            row.Selected = true;
            if (Cart.IsHandleCreated) row.EnsureVisible();
        }

        private void ShowCart()
        {
            CloseQty();     // its line is about to be drawn again
            Cart.Items.Clear();
            foreach (var l in Lines) Cart.Add(l, l.Item.Code, l.Name, l.BatchNo, l.Expiry, $"\u2212  {l.Qty}  +", Money.Format(l.Price), Money.Format(l.Price * l.Qty));
            ColumnFit.Fit(Cart);
            _count.Text = "Number of items: " + Lines.Count;
            if (Lines.Count == 0) ShowExpiry(null);
            Total.Text = (Wholesale ? "Wholesale Rs " : "Total Rs ") + Money.Format(Lines.Sum(l => l.Price * l.Qty));
        }

        /// <summary>One more (from the earliest batch with stock) or one fewer of a line on the slip.</summary>
        internal async Task Change(CartLine line, int by)
        {
            if (by > 0) { if (!await Add(line.Item, 1)) return; }
            else
            {
                if (--line.Qty <= 0) Lines.Remove(line);
                ShowCart();
            }
            SelectLine(line);
        }

        // ── typing a quantity on the slip ────────────────────────────────────
        /// <summary>This many characters or more in the entry is a barcode that was scanned into it, not a quantity.</summary>
        private const int ScannedLength = 6;

        private int OnSale(int itemId) => Lines.Where(l => l.ItemId == itemId).Sum(l => l.Qty);

        /// <summary>
        /// Opens the entry over the line's Qty cell. The number is how many of the medicine are on the sale, over all
        /// its batch lines. <paramref name="typed"/> is the digit that opened it.
        /// </summary>
        internal void EditQty(CartLine line, string typed = null)
        {
            if (line == null) { Say("Select a line on the sale first."); return; }
            SelectLine(line);
            var row = Cart.Items.Cast<ListViewItem>().First(r => r.Tag == line);
            _editing = line;
            LineQty.Bounds = row.SubItems[4].Bounds;
            LineQty.Text = typed ?? OnSale(line.ItemId).ToString(CultureInfo.InvariantCulture);
            LineQty.Visible = true;
            LineQty.Focus();
            if (typed == null) LineQty.SelectAll();
            else LineQty.SelectionStart = LineQty.TextLength;
            Say("Enter sets, Esc cancels, 0 removes.");
        }

        private void CloseQty()
        {
            if (_editing == null) return;
            _editing = null;
            if (LineQty.Focused) Search.Focus();
            LineQty.Visible = false;
        }

        internal async Task CommitQty()
        {
            var line = _editing;
            if (line == null) return;
            string text = LineQty.Text.Trim();
            CloseQty();
            Search.Focus();
            if (text.Length >= ScannedLength) { await ScannedIntoEntry(text); return; }
            if (!int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out int qty)) { Ui.Error("Quantity must be a whole number, 0 or above."); return; }

            int now = OnSale(line.ItemId);
            if (qty > now) { if (!await Add(line.Item, qty - now, typedTotal: true)) return; }
            else
            {
                // units come off the medicine's last line on the slip first
                int off = now - qty;
                for (int i = Lines.Count - 1; i >= 0 && off > 0; i--)
                {
                    if (Lines[i].ItemId != line.ItemId) continue;
                    int n = Math.Min(off, Lines[i].Qty);
                    Lines[i].Qty -= n;
                    off -= n;
                    if (Lines[i].Qty == 0) Lines.RemoveAt(i);
                }
                ShowCart();
                SelectLine(Lines.Contains(line) ? line : Lines.LastOrDefault(l => l.ItemId == line.ItemId));
            }
            int batches = Lines.Count(l => l.ItemId == line.ItemId);
            Say(qty == 0 ? "Removed." : $"{qty} on the sale" + (batches > 1 ? $", {batches} batches." : "."));
        }

        /// <summary>
        /// A barcode scanned while the entry was open, or on a selected line. Digits typed before the scan and not yet
        /// entered are in front of it: they are cut off, up to a quantity's five, and reported as not applied.
        /// </summary>
        private async Task ScannedIntoEntry(string text)
        {
            Search.Clear();
            HideResults();
            for (int cut = 0; cut < ScannedLength && text.Length - cut >= ScannedLength; cut++)
            {
                if (cut > 0 && !char.IsDigit(text[cut - 1])) break;
                var found = await Api.Get<ItemSearchResponse>("items/search?limit=50&q=" + Uri.EscapeDataString(text.Substring(cut)));
                var item = found.BarcodeItemId == null ? null : found.Items.FirstOrDefault(i => i.Id == found.BarcodeItemId);
                if (item == null) continue;
                bool added = await Add(item, 1);
                if (cut > 0) Ui.Error($"Quantity {text.Substring(0, cut)} was not applied. " + (added ? $"{item.Name} was scanned and added." : "Scan and type it again."));
                else if (added) Say("Added. Enter: quantity.");
                return;
            }
            Ui.Error($"\"{text}\" is not a known barcode. Nothing was added or changed. Scan or type again.");
        }

        /// <summary>A fast second click on - or + counts as another; anywhere else on a line opens the quantity entry.</summary>
        internal void CartDoubleClicked(Point at)
        {
            var hit = Cart.HitTest(at);
            if (!(hit.Item?.Tag is CartLine line)) return;
            var cell = hit.Item.SubItems[4].Bounds;
            if (hit.SubItem == hit.Item.SubItems[4] && Math.Abs(at.X - (cell.Left + cell.Width / 2)) > 8) CartClicked(at);
            else EditQty(line);
        }

        /// <summary>The quantity cell reads "- 3 +", centred: a click left or right of the figure is that button.</summary>
        internal void CartClicked(Point at)
        {
            var hit = Cart.HitTest(at);
            var line = hit.Item?.Tag as CartLine;
            if (line == null || hit.SubItem != hit.Item.SubItems[4]) return;
            var cell = hit.SubItem.Bounds;
            int middle = cell.Left + cell.Width / 2;
            if (at.X < middle - 8) Run(() => Change(line, -1));
            else if (at.X > middle + 8) Run(() => Change(line, 1));
        }

        private void RemoveSelected()
        {
            var line = Cart.Selected<CartLine>();
            if (line == null) return;
            Lines.Remove(line);
            ShowCart();
        }

        /// <summary>A resumed sale that is abandoned gives its stock back at once, not at the time limit.</summary>
        private async void Release(int slipId)
        {
            try { await Api.Post<JObject>($"holds/{slipId}/discard", new { }); }
            catch (ApiException ex) { Say(ex.Message); }
        }

        private void Clear()
        {
            if (_resumed != null) Release(_resumed.Id);
            _resumed = null;
            Lines.Clear();
            Customer.Set(null);
            SetWholesale(false, null);
            ShowCart();
            Search.Clear();
            HideResults();
            Search.Focus();
        }

        internal async Task Confirm()
        {
            if (Lines.Count == 0) { Ui.Error("Add items first."); return; }
            if (!Customer.Resolved()) return;

            var slip = await Api.Post<SlipResponse>("slips", SaleRequest());
            _resumed = null;        // replaced by the new slip; nothing to release
            Printing.Print("Slip " + slip.SlipNo, Printing.Slip(slip));
            Clear();
            // no pop-up: the customer takes the printed slip to the cashier, and the counter goes straight on (owner, 2027-01-01)
            Say($"Slip {slip.SlipNo} created. Pay before {Fmt.Time(slip.ExpiresAt)}.");
        }
    }
}
