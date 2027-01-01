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
    /// <summary>The catalogue with stock levels, filtered by name and stock state.</summary>
    public class ItemsView : View
    {
        public override string Title => "Items";
        public override string MenuText => "Products";
        private const int PageSize = 50;

        internal readonly TextBox Search;
        internal readonly ListView List;
        internal readonly Label Range;
        internal readonly FilterBar Filters;
        private readonly Button _previous, _next, _inactive;
        private readonly bool _cost;
        private readonly Timer _debounce = new Timer { Interval = 250 };
        private int _offset, _total, _loadNo;

        public ItemsView(Api api) : base(api)
        {
            _cost = api.CanManageStock;
            var columns = new List<string> { "Code:85", "Name:200", "Rack:55", "Price:80:r", "Sellable:88:r", "Free:50:r", "Damaged:92:r", "Available:95:r", "Min:50:r", "Expiry:108", "State:85" };
            if (_cost) columns.Insert(4, "Cost:80:r");
            List = Make.Grid(columns.ToArray());
            Theme.StockList(List);
            ColumnFit.Keep(List, 1, 220, "Damaged", "Free", "Min", "Rack", "Sellable", "Cost", "State");
            ColumnFit.Keep(List, 1, 220, "Damaged", "Free", "Min", "Rack", "Sellable", "Cost", "State");
            ColumnFit.Keep(List, 1, 220, "Damaged", "Free", "Min", "Rack", "Sellable", "Cost", "State");
            ColumnFit.Keep(List, 1, 220, "Damaged", "Free", "Min", "Rack", "Sellable", "Cost", "State");
            ColumnFit.Keep(List, 1, 220, "Damaged", "Free", "Min", "Rack", "Sellable", "Cost", "State");
            ColumnFit.Keep(List, 1, 220, "Damaged", "Free", "Min", "Rack", "Sellable", "Cost", "State");
            ColumnFit.Keep(List, 1, 220, "Damaged", "Free", "Min", "Rack", "Sellable", "Cost", "State");
            ColumnFit.Keep(List, 1, 220, "Damaged", "Free", "Min", "Rack", "Sellable", "Cost", "State");
            ColumnFit.Keep(List, 1, 220, "Damaged", "Free", "Min", "Rack", "Sellable", "Cost", "State");
            ColumnFit.Keep(List, 1, 220, "Damaged", "Free", "Min", "Rack", "Sellable", "Cost", "State");
            ColumnFit.Keep(List, 1, 220, "Damaged", "Free", "Min", "Rack", "Sellable", "Cost", "State");
            Search = Make.Box(200, () => Reload());
            Range = Make.Label("");
            Filters = new FilterBar(Reload, ("", "All"), ("low", "Low stock"), ("out", "Out of stock"), ("expiring", "Expiring"), ("expired", "Expired"));
            if (api.CanManageStock) Filters.Controls.Add(_inactive = Make.Button("Inactive", () => { Filters.Current = "inactive"; _inactive.Invalidate(); Reload(); }));
            if (_inactive != null) _inactive.Margin = new System.Windows.Forms.Padding(4, 2, 2, 2);      // as the other filter buttons
            _previous = Make.Button("Previous", () => { _offset = Math.Max(0, _offset - PageSize); Run(LoadData); });
            _next = Make.Button("Next", () => { _offset += PageSize; Run(LoadData); });

            var top = Make.Row(DockStyle.Top, Make.Field("Search", Search, 260));
            if (api.CanManageStock)
            {
                top.Controls.Add(Make.Button("New item", () => Run(Add), Theme.Accent));
                top.Controls.Add(Make.Button("Edit", () => Run(Edit)));
                top.Controls.Add(Theme.KeyHint(Make.Button("Remove", () => Run(Remove), Color.Firebrick), "Del"));
            }
            top.Controls.Add(Theme.KeyHint(Make.Button("Batches", () => Run(Batches)), "Enter"));     // Enter on the list
            top.Controls.Add(Make.Button("Print label", () => Run(PrintLabel)));

            var card = Make.Fill(List);
            card.Controls.Add(new Legend((Theme.TintRed, "Expired"), (Theme.TintOrange, "Expiring soon"), (Theme.TintViolet, "Low stock"), (Theme.TintGrey, "Out of stock")));
            Controls.Add(card);
            Controls.Add(Filters);
            Controls.Add(top);
            Controls.Add(Make.Row(DockStyle.Bottom, _previous, _next, Range));

            Search.TextChanged += (s, e) => { _debounce.Stop(); _debounce.Start(); };
            _debounce.Tick += async (s, e) =>
            {
                _debounce.Stop();
                _offset = 0;
                try { await LoadData(); }
                catch (ApiException ex) { Say(ex.Message); }
            };
            List.ItemActivate += (s, e) => Run(Batches);
            Disposed += (s, e) => _debounce.Dispose();
        }

        public override void Activated() => Run(LoadData);

        /// <summary>Set by the dashboard before the screen is shown.</summary>
        public override void Choose(string filter)
        {
            Search.Text = "";
            _debounce.Stop();
            _offset = 0;
            Filters.Current = filter;
        }

        private void Reload()
        {
            _debounce.Stop();
            _offset = 0;
            Run(LoadData);
        }

        internal async Task LoadData()
        {
            int no = ++_loadNo;
            var r = await Api.Get<ItemListResponse>($"items?limit={PageSize}&offset={_offset}&filter={Filters.Current}&q={Uri.EscapeDataString(Search.Text.Trim())}");
            if (no != _loadNo) return;          // a newer search has overtaken this one

            _total = r.Total;
            if (_inactive != null)
            {
                _inactive.Text = $"Inactive  {r.Counts.Inactive}";
                ((FlatButton)_inactive).Kind = Filters.Current == "inactive" ? ButtonKind.Primary : ButtonKind.Secondary;
                _inactive.Invalidate();
            }
            Filters.Counts(r.Counts.All, r.Counts.Low, r.Counts.Out, r.Counts.Expiring, r.Counts.Expired);
            List.Items.Clear();
            foreach (var i in r.Items)
            {
                string state = i.ExpiredQty > 0 ? "Expired" : i.OnHandQty == 0 ? "Out" : i.MinStock > 0 && i.OnHandQty <= i.MinStock ? "Low" : i.ExpiringQty > 0 ? "Expiring" : "OK";
                var cells = new List<object> { i.Code, i.Name, i.RackLocation, Money.Format(i.SellingPriceCents), i.OnHandQty, i.FreeQty == 0 ? "" : i.FreeQty.ToString(), i.DamagedQty == 0 ? "" : i.DamagedQty.ToString(), i.AvailableQty,
                                               i.MinStock == 0 ? "" : i.MinStock.ToString(), i.NearestExpiry, state };
                if (_cost) cells.Insert(4, i.CostCents == null ? "" : Money.Format(i.CostCents.Value));
                var row = List.Add(i, cells.ToArray());
                row.BackColor = state == "Expired" ? Theme.TintRed : state == "Expiring" ? Theme.TintOrange
                    : state == "Low" ? Theme.TintViolet : state == "Out" ? Theme.TintGrey : Color.Empty;
            }
            Theme.ApplySort(List);
            ColumnFit.Fit(List);
            Range.Text = _total == 0 ? "No items" : $"{_offset + 1}-{_offset + r.Items.Count} of {_total}";
            _previous.Enabled = _offset > 0;
            _next.Enabled = _offset + r.Items.Count < _total;
        }

        internal async Task Add()
        {
            if (!Api.CanManageStock) return;
            string code;
            using (var form = new ProductForm(Api, null))
            {
                await ProductForm.Open(form);
                code = form.Saved ? form.SavedCode : null;
            }
            if (code == null) return;
            Say($"Item {code} created.");
            Search.Text = code;
            _debounce.Stop();
            Filters.Current = "";
            _offset = 0;
            await LoadData();
        }

        internal async Task Edit()
        {
            var item = List.Selected<ItemRow>();
            if (item == null) { Ui.Info("Select a product first."); return; }
            var detail = await Api.Get<ItemDetailDto>($"items/{item.Id}/details");
            using (var form = new ProductForm(Api, detail))
            {
                await ProductForm.Open(form);
                if (!form.Saved) return;
            }
            Say($"{item.Code} saved.");
            await LoadData();
        }

        public override bool HandleKey(Keys key)
        {
            if (key != Keys.Delete || !List.Focused || !Api.CanManageStock) return false;
            Run(Remove);
            return true;
        }

        /// <summary>Takes a product out of use. Nothing is deleted; its sales and batches stay.</summary>
        internal async Task Remove()
        {
            var item = List.Selected<ItemRow>();
            if (item == null) { Ui.Info("Select a product first."); return; }
            if (!Ui.ConfirmDestructive($"Remove {item.Name} from the product lists? Past sales are kept. " +
                    "To bring it back, add it again with the same code and name.")) return;
            await Api.Post<JObject>($"items/{item.Id}/deactivate", new { });
            await LoadData();
            Say(item.Name + " removed.");
        }

        internal async Task PrintLabel()
        {
            var item = List.Selected<ItemRow>();
            if (item == null) { Ui.Info("Select a product first."); return; }
            await LabelDialog.Open(Api, item.Name, itemId: item.Id);
        }

        internal async Task Batches()
        {
            var item = List.Selected<ItemRow>();
            if (item == null) return;
            // empty ones are asked for too: a batch may hold only damaged units
            var batches = (await Api.Get<BatchList>($"items/{item.Id}/batches?include_expired=true&include_empty=true")).Batches
                .Where(b => b.RemainingQty > 0 || b.DamagedQty > 0).ToList();
            var sheet = new DetailSheet(item.Name).Field("Generic name", item.GenericName);
            sheet.Section("Batches");
            if (batches.Count == 0) sheet.Text("No stock.");
            else sheet.Columns("Batch", "Expires", "Sellable:r", "Paid:r", "Free:r", "Damaged:r", "Note");
            foreach (var b in batches)
                sheet.Row(b.BatchNo, b.ExpiryDate, b.RemainingQty, b.RemainingQty - b.FreeQty, b.FreeQty, b.DamagedQty,
                    Fmt.DaysTo(b.ExpiryDate) < 0 ? "EXPIRED" : "");
            Ui.Details(sheet);
        }
    }
}
