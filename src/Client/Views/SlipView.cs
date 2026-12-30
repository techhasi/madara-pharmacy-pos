using System;
using System.Collections.Generic;
using System.Drawing;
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
        public bool Schedule3;
        public ItemDto Item;
    }

    /// <summary>Search items, build a slip, print its barcode (US-01, US-02).</summary>
    public class SlipView : View
    {
        public override string Title => "Slip";

        internal readonly TextBox Search, Qty;
        internal readonly ListView Items, Cart;
        internal readonly Label Total;
        internal readonly List<CartLine> Lines = new List<CartLine>();
        internal int? PrescriptionId;
        private readonly Timer _debounce = new Timer { Interval = 150 };
        private int _searchNo;

        public SlipView(Api api) : base(api)
        {
            Search = Make.Box(260, () => Run(ScanOrPick));
            Qty = Make.Box(60, () => Run(AddSelected));
            Qty.Text = "1";
            Items = Make.Grid("Code:80", "Name:210", "Price:80:r", "Available:90:r", "Rack:60");
            Cart = Make.Grid("Name:110", "Batch:66", "Qty:84:r", "Unit:60:r", "Amount:75:r");
            Total = Make.Label("Total Rs 0.00", bold: true);
            Cart.Columns[2].TextAlign = HorizontalAlignment.Center;

            var find = new CardPanel { Dock = DockStyle.Fill };
            find.Controls.Add(Items);
            find.Controls.Add(Make.Row(DockStyle.Top, Make.Label("Search"), Search, Make.Label("Qty"), Qty,
                Make.Button("Add  F2", () => Run(AddSelected), Color.ForestGreen)));

            var confirm = Make.Button("Confirm slip   F5", () => Run(Confirm), Color.SteelBlue);
            confirm.Dock = DockStyle.Top;
            confirm.MinimumSize = new Size(0, 46);
            Total.Dock = DockStyle.Top;
            Total.AutoSize = false;
            Total.Height = 58;
            Total.Font = Theme.Figure;
            Total.TextAlign = ContentAlignment.MiddleRight;

            var cart = new CardPanel { Dock = DockStyle.Right, Width = 430 };
            cart.Controls.Add(Cart);
            var heading = Make.Label("Current slip", bold: true);
            heading.Dock = DockStyle.Top;
            heading.AutoSize = false;
            heading.Height = 40;
            cart.Controls.Add(heading);
            var actions = new Panel { Dock = DockStyle.Bottom, Height = 156 };
            actions.Controls.Add(confirm);
            actions.Controls.Add(Total);
            actions.Controls.Add(Make.Row(DockStyle.Bottom, Make.Button("Remove  Del", RemoveSelected),
                Make.Button("Prescription", () => Run(AddPrescription)), Make.Button("Clear  Esc", Clear)));
            cart.Controls.Add(actions);

            Controls.Add(find);
            Controls.Add(new Panel { Dock = DockStyle.Right, Width = 12 });
            Controls.Add(cart);

            Search.TextChanged += (s, e) => { _debounce.Stop(); _debounce.Start(); };
            _debounce.Tick += async (s, e) =>
            {
                _debounce.Stop();
                try { await DoSearch(Search.Text.Trim()); }
                catch (ApiException ex) { Say(ex.Message); }
            };
            Items.ItemActivate += (s, e) => Run(AddSelected);
            Cart.MouseClick += (s, e) => CartClicked(e.Location);
            Cart.MouseDoubleClick += (s, e) => CartClicked(e.Location);      // a fast second click counts too
            Disposed += (s, e) => _debounce.Dispose();
        }

        public override void Activated() => Search.Focus();

        public override bool HandleKey(Keys key)
        {
            if (key == Keys.F2) Run(AddSelected);
            else if (key == Keys.F5) Run(Confirm);
            else if (key == Keys.Escape) Clear();
            else if (key == Keys.Delete && Cart.Focused) RemoveSelected();
            else if (Cart.Focused && Cart.Selected<CartLine>() is CartLine more && (key == Keys.Add || key == Keys.Oemplus)) Run(() => Change(more, 1));
            else if (Cart.Focused && Cart.Selected<CartLine>() is CartLine less && (key == Keys.Subtract || key == Keys.OemMinus)) Run(() => Change(less, -1));
            else return false;
            return true;
        }

        internal async Task<ItemSearchResponse> DoSearch(string q)
        {
            int no = ++_searchNo;
            if (q.Length == 0) { Items.Items.Clear(); return null; }
            var found = await Api.Get<ItemSearchResponse>("items/search?limit=50&q=" + Uri.EscapeDataString(q));
            if (no != _searchNo) return null;       // a newer search has overtaken this one

            Items.Items.Clear();
            foreach (var item in found.Items)
            {
                var row = Items.Add(item, item.Code, item.Name, Money.Format(item.SellingPriceCents), item.AvailableQty, item.RackLocation);
                if (item.AvailableQty == 0) row.ForeColor = Theme.Muted;
            }
            if (Items.Items.Count > 0) Items.Items[0].Selected = true;
            Say($"{found.Total} item(s)");
            return found;
        }

        /// <summary>Enter in the search box: a scanned barcode goes straight onto the slip with quantity 1.</summary>
        internal async Task ScanOrPick()
        {
            _debounce.Stop();
            var found = await DoSearch(Search.Text.Trim());
            if (found == null) return;
            var scanned = found.BarcodeItemId == null ? null : found.Items.FirstOrDefault(i => i.Id == found.BarcodeItemId);
            if (scanned != null)
            {
                if (await Add(scanned, 1)) { Search.Clear(); Items.Items.Clear(); }
            }
            else if (found.Items.Count == 1) { Qty.Focus(); Qty.SelectAll(); }
            else Items.Focus();
        }

        internal async Task AddSelected()
        {
            var item = Items.Selected<ItemDto>();
            if (item == null) return;
            if (!int.TryParse(Qty.Text.Trim(), out int qty) || qty <= 0) { Ui.Error("Quantity must be a whole number above zero."); return; }
            if (await Add(item, qty)) { Qty.Text = "1"; Search.Focus(); Search.SelectAll(); }
        }

        /// <summary>Takes stock from the batch that expires first, moving to the next when it runs out.</summary>
        private async Task<bool> Add(ItemDto item, int qty)
        {
            var batches = (await Api.Get<BatchList>($"items/{item.Id}/batches")).Batches;
            var take = new List<CartLine>();
            int wanted = qty;
            foreach (var b in batches)
            {
                int free = b.AvailableQty - Lines.Where(l => l.BatchId == b.Id).Sum(l => l.Qty);
                int n = Math.Min(free, wanted);
                if (n <= 0) continue;
                take.Add(new CartLine
                {
                    ItemId = item.Id, BatchId = b.Id, Qty = n, Price = item.SellingPriceCents, Name = item.Name,
                    BatchNo = b.BatchNo, Expiry = b.ExpiryDate, Schedule3 = item.IsSchedule3, Item = item
                });
                wanted -= n;
                if (wanted == 0) break;
            }
            if (wanted > 0) { Ui.Error($"Only {qty - wanted} of {item.Name} can be added."); return false; }

            foreach (var line in take)
            {
                var existing = Lines.FirstOrDefault(l => l.BatchId == line.BatchId);
                if (existing != null) existing.Qty += line.Qty;
                else Lines.Add(line);
            }
            ShowCart();
            return true;
        }

        private void ShowCart()
        {
            Cart.Items.Clear();
            foreach (var l in Lines) Cart.Add(l, l.Name, l.BatchNo, $"\u2212  {l.Qty}  +", Money.Format(l.Price), Money.Format(l.Price * l.Qty));
            Total.Text = "Total Rs " + Money.Format(Lines.Sum(l => l.Price * l.Qty))
                       + (PrescriptionId == null ? "" : $"   (Rx {PrescriptionId})");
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
            var row = Cart.Items.Cast<ListViewItem>().FirstOrDefault(r => r.Tag == line);
            if (row != null) row.Selected = true;
        }

        /// <summary>The quantity cell reads "- 3 +", centred: a click left or right of the figure is that button.</summary>
        internal void CartClicked(Point at)
        {
            var hit = Cart.HitTest(at);
            var line = hit.Item?.Tag as CartLine;
            if (line == null || hit.SubItem != hit.Item.SubItems[2]) return;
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

        private void Clear()
        {
            Lines.Clear();
            PrescriptionId = null;
            ShowCart();
            Search.Clear();
            Search.Focus();
        }

        internal async Task AddPrescription()
        {
            if (Api.Role == "cashier") { Ui.Error("Prescriptions are recorded by the assistant or pharmacist."); return; }
            var medicines = Lines.Where(l => l.Schedule3).Select(l => (l.ItemId, l.Name)).Distinct().ToList();
            var id = await PrescriptionView.Record(Api, medicines);
            if (id != null) { PrescriptionId = id; ShowCart(); }
        }

        internal async Task Confirm()
        {
            if (Lines.Count == 0) { Ui.Error("Add items first."); return; }
            if (PrescriptionId == null && Lines.Any(l => l.Schedule3))
            {
                if (Api.Role != "cashier") await AddPrescription();
                if (PrescriptionId == null &&
                    !Ui.Confirm("This slip has Schedule III medicine and no prescription. The cashier may not be able to take payment. Create it anyway?"))
                    return;
            }

            var request = new CreateSlipRequest
            {
                PrescriptionId = PrescriptionId,
                Lines = Lines.Select(l => new SlipLineRequest { ItemId = l.ItemId, BatchId = l.BatchId, Qty = l.Qty, UnitPriceCents = l.Price }).ToList()
            };
            var slip = await Api.Post<SlipResponse>("slips", request);
            Printing.Print("Slip " + slip.SlipNo, Printing.Slip(slip));
            Clear();
            Say($"Slip {slip.SlipNo} created. Pay before {Fmt.Time(slip.ExpiresAt)}.");
            Ui.Info($"Slip {slip.SlipNo} created.\nHand the printed slip to the cashier.");
        }
    }
}
