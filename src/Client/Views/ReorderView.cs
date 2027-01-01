using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;
using Madara.Shared;

namespace Madara.Client.Views
{
    /// <summary>What to order, from recent sales and the minimum levels. Preparers see it without cost.</summary>
    public class ReorderView : View
    {
        public override string Title => "Reorder";
        private const string AllSuppliers = "All suppliers";

        internal readonly ComboBox Supplier;
        internal readonly ListView List;
        internal readonly Label Rule, Empty;
        private readonly bool _buys;
        private ReorderList _data = new ReorderList();
        private bool _filling;

        public ReorderView(Api api) : base(api)
        {
            _buys = api.CanManageStock;
            var columns = new List<string> { "Code:80", "Item:200", "Supplier:150", "Sold:60:r", "Stock:65:r", "On order:90:r", "Min:50:r", "Order qty:95:r", "Packs:65:r" };
            if (_buys) columns.Add("Estimate Rs:110:r");
            List = Make.Grid(columns.ToArray());
            List.MultiSelect = true;
            ColumnFit.Keep(List, 1, 200, "Min", "Sold", "Packs", "On order", "Supplier");     // the supplier is also the filter above
            Supplier = Make.Combo(220);
            Supplier.Items.Add(AllSuppliers);
            Supplier.SelectedIndex = 0;
            Supplier.SelectedIndexChanged += (s, e) => { if (!_filling) Fill(); };
            Rule = new Label { Dock = DockStyle.Bottom, Height = 40, ForeColor = Theme.Muted, AutoEllipsis = true };
            Empty = new Label { Dock = DockStyle.Top, Height = 24, ForeColor = Theme.Muted, Visible = false };

            var top = Make.Row(DockStyle.Top, Make.Field("Supplier", Supplier), Theme.KeyHint(Make.Button("Refresh", () => Run(LoadData)), "F5"));
            if (_buys) top.Controls.Add(Theme.KeyHint(Make.Button("Add to PO", () => Run(AddToOrder), Theme.Accent), "F2"));
            Controls.Add(Make.Fill(List));
            Controls.Add(Empty);
            Controls.Add(top);
            Controls.Add(Rule);
        }

        public override void Activated() => Run(LoadData);

        public override bool HandleKey(Keys key)
        {
            if (key == Keys.F5) Run(LoadData);
            else if (key == Keys.F2 && _buys) Run(AddToOrder);
            else return false;
            return true;
        }

        internal async Task LoadData()
        {
            _data = await Api.Get<ReorderList>("reorder-suggestions");
            var keep = Supplier.SelectedItem as NamedId;
            _filling = true;
            Supplier.Items.Clear();
            Supplier.Items.Add(AllSuppliers);
            foreach (var s in _data.Items.Where(i => i.SupplierId != null).GroupBy(i => i.SupplierId.Value)
                                  .Select(g => new NamedId { Id = g.Key, Name = g.First().Supplier }).OrderBy(s => s.Name))
                Supplier.Items.Add(s);
            Supplier.SelectedItem = (object)Supplier.Items.OfType<NamedId>().FirstOrDefault(s => s.Id == keep?.Id) ?? AllSuppliers;
            _filling = false;
            Rule.Text = $"Order up to the larger of the minimum level and {_data.CoverDays} days of sales (average of the last " +
                        $"{_data.SalesDays} days), less stock and open orders, in whole packs.";
            Fill();
        }

        private void Fill()
        {
            var supplier = Supplier.SelectedItem as NamedId;
            List.BeginUpdate();         // thousands of rows, one repaint (QP-11)
            List.Items.Clear();
            List.Items.AddRange(_data.Items.Where(i => supplier == null || i.SupplierId == supplier.Id).Select(i =>
            {
                var cells = new List<object> { i.Code, i.Name, i.Supplier ?? "-", i.SoldQty, i.OnHand, i.OnOrder, i.MinStock == 0 ? "" : i.MinStock.ToString(), i.OrderQty, i.Packs };
                if (_buys) cells.Add(i.AmountCents == null ? "" : Money.Format(i.AmountCents.Value));
                return Make.Item(i, cells.ToArray());
            }).ToArray());
            Theme.ApplySort(List);
            List.EndUpdate();
            ColumnFit.Fit(List);        // after the rows are in: inside the update the scroll bar is not yet known
            Empty.Visible = List.Items.Count == 0;
            Empty.Text = "Nothing needs ordering now. Set minimum levels in Products to be warned before an item runs out.";
        }

        /// <summary>The selected rows, or all those of the supplier shown, go on that supplier's draft order.</summary>
        internal async Task AddToOrder()
        {
            if (!_buys) return;
            var shown = Supplier.SelectedItem as NamedId;
            var rows = List.SelectedItems.Cast<ListViewItem>().Select(r => (ReorderRow)r.Tag).ToList();
            if (rows.Count == 0)
            {
                if (shown == null) { Ui.Error("Choose a supplier, or select the items to order."); return; }
                rows = List.Items.Cast<ListViewItem>().Select(r => (ReorderRow)r.Tag).ToList();
            }
            if (rows.Count == 0) return;
            var suppliers = rows.Where(r => r.SupplierId != null).Select(r => r.SupplierId.Value).Distinct().ToList();
            if (suppliers.Count > 1) { Ui.Error("The selected items come from more than one supplier. Order one supplier at a time."); return; }
            int supplier;
            string name;
            if (suppliers.Count == 1)
            {
                supplier = suppliers[0];
                name = rows.First(r => r.SupplierId != null).Supplier;
            }
            else
            {
                // never received before: ask who to order from
                var all = (await Api.Get<SupplierList>("suppliers")).Suppliers;
                if (all.Count == 0) { Ui.Error("Add a supplier first, under Purchase / GRN."); return; }
                var answer = Ui.Ask("Order from which supplier?", new[] { Field.Choice("supplier", "Supplier", all.Select(s => s.Name).ToArray()) });
                if (answer == null) return;
                var picked = all.First(s => s.Name == answer["supplier"]);
                supplier = picked.Id;
                name = picked.Name;
            }
            if (!Ui.Confirm($"Put {rows.Count} item(s) on the draft order for {name}?")) return;
            var order = await Api.Post<PurchaseOrderDto>("purchase-orders", new PurchaseOrderRequest
            {
                SupplierId = supplier, AppendToDraft = true,
                Lines = rows.Select(r => new PurchaseOrderRequestLine { ItemId = r.ItemId, Qty = (int)Math.Min(r.OrderQty, 1_000_000) }).ToList()
            });
            await LoadData();
            Say($"{rows.Count} item(s) added to {order.PoNo} for {name}.");
        }

        private class SupplierList { public List<NamedId> Suppliers = new List<NamedId>(); }
    }
}
