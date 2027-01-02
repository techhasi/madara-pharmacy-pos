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
    /// <summary>
    /// The rest of the Sale screen: favourite buttons, other batches and brands, held sales, quotations and wholesale.
    /// </summary>
    public partial class SlipView
    {
        private const int FavouritesAcross = 6;

        internal bool Wholesale;
        internal string BuyerName;

        private bool CanSellWholesale => Api.Is("owner") || Api.CanManageStock;

        // the resumed held sale on screen; its stock is still reserved, so it counts as free to this sale
        private SlipResponse _resumed;
        private int Reserved(int batchId) => _resumed?.Lines.Where(l => l.BatchId == batchId).Sum(l => l.Qty) ?? 0;

        internal readonly List<FlatButton> FavouriteButtons = new List<FlatButton>();
        private readonly List<ItemDto> _favouriteItems = new List<ItemDto>();
        private TableLayoutPanel _favouriteRow;
        private FlatButton _wholesale;
        private ToolTip _tips;

        private long PriceOf(ItemDto item) => Wholesale ? item.WholesalePriceCents : item.SellingPriceCents;

        private TableLayoutPanel BuildFavouriteRow()
        {
            _favouriteRow = new TableLayoutPanel { Dock = DockStyle.Top, ColumnCount = FavouritesAcross, Visible = false, Padding = new Padding(0, 4, 0, 0) };
            for (int i = 0; i < FavouritesAcross; i++) _favouriteRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f / FavouritesAcross));
            _tips = new ToolTip();
            Disposed += (s, e) => _tips.Dispose();
            return _favouriteRow;
        }

        private TableLayoutPanel BuildTools()
        {
            var tools = new TableLayoutPanel { Dock = DockStyle.Bottom, Height = 46, RowCount = 1, Padding = new Padding(0, 6, 0, 0) };
            FlatButton Tool(string text, Action click, string key = null)
            {
                var button = new FlatButton { Text = text, Dock = DockStyle.Fill, MinimumSize = Size.Empty, Margin = new Padding(2, 0, 2, 0), Padding = new Padding(0), Font = Theme.Small };
                var run = Guard(click);
                button.Click += (s, e) => run();
                if (key != null) Theme.KeyHint(button, key);
                tools.Controls.Add(button);
                return button;
            }
            Tool("Batch", () => Run(ChangeBatch), "F8");
            Tool("Alternatives", () => Run(Alternatives), "F4");
            Tool("Hold", () => Run(Hold), "F6");
            Tool("Held sales", () => Run(HeldSales), "F7");
            Tool("Quotation", () => Run(Quotation));
            Tool("Quote list", () => Run(Quotations));
            if (CanSellWholesale)
            {
                _wholesale = Tool("Wholesale", ToggleWholesale);
                _wholesale.Kind = ButtonKind.Tile;
            }
            tools.ColumnCount = tools.Controls.Count;
            foreach (Control _ in tools.Controls) tools.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f / tools.Controls.Count));
            return tools;
        }

        // ── favourite buttons ────────────────────────────────────────────────
        private async void RefreshFavourites()
        {
            try { await LoadFavourites(); }
            catch (ApiException ex) { Say(ex.Message); }
        }

        internal async Task LoadFavourites()
        {
            var list = await Api.Get<FavouriteList>("favourites");
            if (IsDisposed) return;
            foreach (var old in FavouriteButtons) old.Dispose();
            FavouriteButtons.Clear();
            _favouriteItems.Clear();
            _favouriteItems.AddRange(list.Items);
            for (int i = 0; i < _favouriteItems.Count; i++)
            {
                int index = i;
                var button = new FlatButton
                {
                    Text = _favouriteItems[i].Name, Dock = DockStyle.Fill, MinimumSize = Size.Empty,
                    Margin = new Padding(2), Padding = new Padding(0), Font = Theme.Small, UseMnemonic = false
                };
                var pick = Guard(() => Run(() => AddFavourite(index)));
                button.Click += (s, e) => pick();
                string shortcut = i < 9 ? "Alt+" + (i + 1) : "F" + (i + 1);
                if (i < 12) Theme.KeyHint(button, shortcut);
                _tips.SetToolTip(button, $"{_favouriteItems[i].Name}  ({shortcut})");
                FavouriteButtons.Add(button);
                _favouriteRow.Controls.Add(button, i % FavouritesAcross, i / FavouritesAcross);
            }
            int rows = (_favouriteItems.Count + FavouritesAcross - 1) / FavouritesAcross;
            _favouriteRow.RowStyles.Clear();
            _favouriteRow.RowCount = Math.Max(1, rows);
            for (int i = 0; i < rows; i++) _favouriteRow.RowStyles.Add(new RowStyle(SizeType.Absolute, 34));
            _favouriteRow.Height = rows * 34 + _favouriteRow.Padding.Vertical;
            ShowFavouriteRow();
        }

        /// <summary>The buttons give way to the search matches, so the slip stays readable.</summary>
        private void ShowFavouriteRow() => _favouriteRow.Visible = _favouriteItems.Count > 0 && !_resultsShown;

        internal async Task AddFavourite(int index)
        {
            if (index >= _favouriteItems.Count) return;
            if (!int.TryParse(Qty.Text.Trim(), out int qty) || qty <= 0) { Ui.Error("Quantity must be a whole number above zero."); return; }
            // asked again, so the price and stock are today's
            var item = await Api.Get<ItemDto>("items/" + _favouriteItems[index].Id);
            if (await Add(item, qty)) { Qty.Text = "1"; Search.Focus(); }
        }

        /// <summary>Alt+1 to Alt+9, then F10 to F12; -1 for any other key.</summary>
        private static int FavouriteKey(Keys key)
        {
            if (key >= Keys.F10 && key <= Keys.F12) return 9 + (key - Keys.F10);
            if ((key & Keys.Modifiers) != Keys.Alt) return -1;
            var code = key & Keys.KeyCode;
            if (code >= Keys.D1 && code <= Keys.D9) return code - Keys.D1;
            if (code >= Keys.NumPad1 && code <= Keys.NumPad9) return code - Keys.NumPad1;
            return -1;
        }

        // ── another batch, another brand ─────────────────────────────────────
        /// <summary>Moves the selected line to a batch the seller picks. Earliest expiry stays the default.</summary>
        internal async Task ChangeBatch()
        {
            var line = Cart.Selected<CartLine>();
            if (line == null) { Ui.Error("Select a line on the sale first."); return; }
            var batches = (await Api.Get<BatchList>($"items/{line.ItemId}/batches")).Batches;
            var others = batches.Where(b => b.Id != line.BatchId)
                                .Select(b => (Batch: b, Free: b.AvailableQty + Reserved(b.Id) - Lines.Where(l => l.BatchId == b.Id).Sum(l => l.Qty)))
                                .Where(b => b.Free > 0).ToList();
            if (others.Count == 0) { Ui.Info($"No other unexpired batch of {line.Name} has stock."); return; }

            var labels = others.Select(b => $"{b.Batch.BatchNo}  |  expires {b.Batch.ExpiryDate}  |  {b.Free} free").ToArray();
            var v = Ui.Ask($"Batch for {line.Name} (now {line.BatchNo})", new[] { Field.Choice("batch", "Use batch", labels) });
            if (v == null || !Lines.Contains(line)) return;
            var picked = others[Math.Max(0, Array.IndexOf(labels, v["batch"]))];

            int move = Math.Min(line.Qty, picked.Free);
            var target = Lines.FirstOrDefault(l => l.BatchId == picked.Batch.Id);
            if (target == null)
            {
                target = new CartLine
                {
                    ItemId = line.ItemId, BatchId = picked.Batch.Id, Price = line.Price, Name = line.Name,
                    BatchNo = picked.Batch.BatchNo, Expiry = picked.Batch.ExpiryDate, Item = line.Item
                };
                Lines.Insert(Lines.IndexOf(line) + 1, target);
            }
            target.Qty += move;
            line.Qty -= move;
            if (line.Qty == 0) Lines.Remove(line);
            ShowCart();
            Cart.Items.Cast<ListViewItem>().First(r => r.Tag == target).Selected = true;
            ShowExpiry(target);
            if (line.Qty > 0) Ui.Info($"Batch {target.BatchNo} has only {move} free. {line.Qty} stay on batch {line.BatchNo}.");
        }

        /// <summary>Lists other items with the same generic name, cheapest first, where the search matches appear.</summary>
        internal async Task Alternatives()
        {
            var selected = Cart.Focused ? Cart.Selected<CartLine>()?.Item : null;
            var item = selected ?? (_resultsShown ? Items.Selected<ItemDto>() : null) ?? Cart.Selected<CartLine>()?.Item;
            if (item == null) { Ui.Error("Search for or select a medicine first."); return; }
            _debounce.Stop();
            ++_searchNo;        // a search still on its way must not replace the list
            var found = await Api.Get<ItemSearchResponse>($"items/{item.Id}/alternatives");
            if (found.Items.Count == 0)
            {
                Ui.Info(string.IsNullOrWhiteSpace(item.GenericName) ? $"{item.Name} has no generic name recorded."
                        : $"No other item has the generic name {item.GenericName}.");
                return;
            }
            ShowResults(found.Items, $"Same generic as {item.Name} ({item.GenericName}), cheapest first");
            Items.Focus();
        }

        // ── wholesale ────────────────────────────────────────────────────────
        internal void ToggleWholesale()
        {
            if (!CanSellWholesale) return;
            if (!Wholesale)
            {
                var v = Ui.Ask("Wholesale sale", new[] { Field.Text("buyer", "Buyer (business or clinic)") });
                if (v == null) return;
                string buyer = v["buyer"].Trim();
                if (buyer == "" || buyer.Length > 80) { Ui.Error("Enter the buyer's name, up to 80 characters."); return; }
                var missing = Lines.FirstOrDefault(l => l.Item.WholesalePriceCents <= 0);
                if (missing != null) { Ui.Error($"{missing.Name} has no wholesale price."); return; }
                SetWholesale(true, buyer);
            }
            else SetWholesale(false, null);
            foreach (var line in Lines) line.Price = PriceOf(line.Item);
            HideResults();
            ShowCart();
        }

        private void SetWholesale(bool wholesale, string buyer)
        {
            Wholesale = wholesale;
            BuyerName = buyer;
            if (_wholesale != null) _wholesale.Current = wholesale;
            ShowInfo();
        }

        private void ShowInfo()
        {
            _info.Text = Wholesale ? "WHOLESALE for " + BuyerName : $"{Api.DisplayName}  |  {Api.Station}  |  {DateTime.Now:ddd d MMM yyyy}";
            _info.ForeColor = Wholesale ? Theme.Warning : Theme.Muted;
        }

        // ── held sales ───────────────────────────────────────────────────────
        private CreateSlipRequest SaleRequest() => new CreateSlipRequest
        {
            Wholesale = Wholesale, BuyerName = BuyerName, ResumedSlipId = _resumed?.Id, CustomerId = Customer.Chosen?.Id,
            Lines = Lines.Select(l => new SlipLineRequest { ItemId = l.ItemId, BatchId = l.BatchId, Qty = l.Qty, UnitPriceCents = l.Price }).ToList()
        };

        /// <summary>Parks the sale with its stock reserved, as a slip is, until it is resumed or times out.</summary>
        internal async Task Hold()
        {
            if (Lines.Count == 0) { Ui.Error("Add items first."); return; }
            if (!Customer.Resolved()) return;
            var v = Ui.Ask("Hold sale", new[] { Field.Text("name", "Name or number (optional)") });
            if (v == null) return;
            var request = SaleRequest();
            request.Hold = true;
            request.HoldName = v["name"];
            var slip = await Api.Post<SlipResponse>("slips", request);
            _resumed = null;        // replaced by the new hold; nothing to release
            Clear();
            Say($"Sale held. Its stock is kept until {Fmt.Time(slip.ExpiresAt)}.");
        }

        internal async Task HeldSales()
        {
            var holds = (await Api.Get<HoldListResponse>("holds")).Holds;
            if (holds.Count == 0) { Ui.Info("There are no held sales."); return; }
            var labels = holds.Select(h => $"{h.Name}  |  Rs {Money.Format(h.TotalCents)}  |  {h.SlipNo}" + (h.Wholesale ? "  wholesale" : "")).ToArray();
            var v = Ui.Ask("Held sales", new[]
            {
                Field.Choice("hold", "Sale", labels), Field.Choice("action", "Action", new[] { "Resume", "Discard" })
            });
            if (v == null) return;
            var hold = holds[Math.Max(0, Array.IndexOf(labels, v["hold"]))];
            if (v["action"] == "Discard")
            {
                if (!Ui.ConfirmDestructive($"Discard the held sale {hold.Name}? It cannot be brought back.")) return;
                await Api.Post<JObject>($"holds/{hold.Id}/discard", new { });
                if (_resumed?.Id == hold.Id) _resumed = null;
                Say($"Held sale {hold.Name} discarded.");
                return;
            }
            if (Lines.Count > 0) { Ui.Error("Finish or hold the current sale first."); return; }
            var slip = await Api.Post<SlipResponse>($"holds/{hold.Id}/resume", new { });
            Clear();
            _resumed = slip;
            SetWholesale(slip.Wholesale, slip.BuyerName);
            if (slip.CustomerId != null) Customer.Set(await Api.Get<CustomerDto>("customers/" + slip.CustomerId));
            await LoadLines(slip.Lines.Select(l => (l.ItemId, (int?)l.BatchId, l.Qty, l.UnitPriceCents)).ToList());
            Say($"Resumed {hold.Name}. Press F5 to save the slip.");
        }

        /// <summary>
        /// Puts earlier lines back on the sale at today's prices and from what is in stock now, and says what changed.
        /// </summary>
        private async Task LoadLines(List<(int Item, int? Batch, int Qty, long Price)> wanted, string first = null)
        {
            var notes = new List<string>();
            if (first != null) notes.Add(first);
            foreach (var w in wanted)
            {
                var item = await Api.Get<ItemDto>("items/" + w.Item);
                if (PriceOf(item) <= 0) { notes.Add($"{item.Name}: no price now, left out."); continue; }
                var batches = (await Api.Get<BatchList>($"items/{item.Id}/batches")).Batches;
                int free = batches.Sum(b => Math.Max(0, b.AvailableQty + Reserved(b.Id) - Lines.Where(l => l.BatchId == b.Id).Sum(l => l.Qty)));
                int n = Math.Min(w.Qty, free);
                if (n < w.Qty) notes.Add($"{item.Name}: only {n} of {w.Qty} in stock.");
                if (n > 0) await Add(item, n, w.Batch);
                if (PriceOf(item) != w.Price) notes.Add($"{item.Name}: price is now {Money.Format(PriceOf(item))}, was {Money.Format(w.Price)}.");
            }
            if (notes.Count > 0) Ui.Info(string.Join("\n", notes));
        }

        // ── quotations ───────────────────────────────────────────────────────
        /// <summary>Prints a price quote for the sale on screen. No stock is reserved and the sale stays.</summary>
        internal async Task Quotation()
        {
            if (Lines.Count == 0) { Ui.Error("Add items first."); return; }
            var quote = await Api.Post<QuotationDto>("quotations", new CreateQuotationRequest
            {
                Wholesale = Wholesale, BuyerName = BuyerName,
                Lines = Lines.GroupBy(l => l.ItemId).Select(g => new QuotationLineRequest { ItemId = g.Key, Qty = g.Sum(l => l.Qty) }).ToList()
            });
            bool printed = await PrintQuote(quote);
            Say($"Quotation {quote.QuoteNo} {(printed ? "printed" : "saved but not printed")}. No stock is reserved.");
        }

        private async Task<bool> PrintQuote(QuotationDto quote)
        {
            var shop = await Api.Get<ShopDto>("shop");
            return Printing.TryPrint("Quotation " + quote.QuoteNo, Printing.Quotation(quote, shop));
        }

        internal async Task Quotations()
        {
            var quotes = (await Api.Get<QuotationListResponse>("quotations")).Quotations;
            if (quotes.Count == 0) { Ui.Info("There are no quotations."); return; }
            var labels = quotes.Select(q => $"{q.QuoteNo}  |  Rs {Money.Format(q.TotalCents)}  |  until {q.ValidUntil}").ToArray();
            var v = Ui.Ask("Quotations", new[]
            {
                Field.Choice("quote", "Quotation", labels), Field.Choice("action", "Action", new[] { "Reprint", "Convert to slip", "Remove" })
            });
            if (v == null) return;
            var chosen = quotes[Math.Max(0, Array.IndexOf(labels, v["quote"]))];
            if (v["action"] == "Remove")
            {
                if (!Ui.ConfirmDestructive($"Remove quotation {chosen.QuoteNo}? It leaves the quote list.")) return;
                await Api.Post<JObject>($"quotations/{chosen.Id}/remove", new { });
                Say($"Quotation {chosen.QuoteNo} removed.");
                return;
            }
            var quote = await Api.Get<QuotationDto>("quotations/" + chosen.Id);
            if (v["action"] == "Reprint") { if (await PrintQuote(quote)) await PrintLog.Add(Api, "quotation", quote.QuoteNo); return; }

            if (Lines.Count > 0) { Ui.Error("Finish or hold the current sale first."); return; }
            if (quote.Wholesale && !CanSellWholesale) { Ui.Error("Only the owner or chosen staff can make a wholesale sale."); return; }
            Clear();
            SetWholesale(quote.Wholesale, quote.BuyerName);
            bool expired = string.CompareOrdinal(quote.ValidUntil, DateTime.Today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)) < 0;
            await LoadLines(quote.Lines.Select(l => (l.ItemId, (int?)null, l.Qty, l.UnitPriceCents)).ToList(),
                expired ? $"{quote.QuoteNo} was valid until {quote.ValidUntil}. Today's prices are used." : null);
            Say($"{quote.QuoteNo} is on the sale. Check it and press F5 to save the slip.");
        }
    }
}
