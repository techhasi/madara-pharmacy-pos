using System;
using System.Drawing;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;
using Madara.Shared;

namespace Madara.Client.Views
{
    /// <summary>Changing many prices at once, with a preview, and what each supplier charged. Owner and chosen staff.</summary>
    public class PriceUpdateView : View
    {
        public override string Title => "Price update";
        private const string Percent = "Change price by +/- %", OverCost = "Latest cost plus margin %";
        private static readonly (string Text, int Cents)[] Rounding = { ("No rounding", 0), ("Up to Rs 1", 100), ("Up to Rs 5", 500), ("Up to Rs 10", 1000) };

        internal readonly FilterBar Tabs;
        internal readonly ComboBox Supplier, Manufacturer, Category, Mode, RoundUp;
        internal readonly TextBox Search, Selling, Wholesale, CompareSearch;
        internal readonly CheckBox All;
        internal readonly ListView Preview, Compare;
        internal readonly Label Summary, CompareSummary;
        private readonly Button _apply;
        private readonly Panel _update, _compare;
        private BulkPriceRequest _previewed;
        private int _previewCount;
        private bool _filling;

        public PriceUpdateView(Api api) : base(api)
        {
            Tabs = new FilterBar(() => Run(ShowTab), ("", "Bulk update"), ("compare", "Price comparison"));

            Supplier = Make.Combo(160);
            Manufacturer = Make.Combo(150);
            Category = Make.Combo(120);
            Search = Make.Box(140, () => Run(ShowPreview));
            All = new CheckBox { Text = "All items", AutoSize = true, Margin = new Padding(8, 12, 4, 4) };
            Mode = Make.Combo(210);
            Mode.Items.AddRange(new object[] { Percent, OverCost });
            Mode.SelectedIndex = 0;
            Selling = Make.Box(80, () => Run(ShowPreview));
            Wholesale = Make.Box(80, () => Run(ShowPreview));
            RoundUp = Make.Combo(130);
            RoundUp.Items.AddRange(Rounding.Select(r => (object)r.Text).ToArray());
            RoundUp.SelectedIndex = 0;
            foreach (var combo in new[] { Supplier, Manufacturer, Category, Mode, RoundUp }) combo.SelectedIndexChanged += (s, e) => Stale();
            foreach (var box in new[] { Search, Selling, Wholesale }) box.TextChanged += (s, e) => Stale();
            All.CheckedChanged += (s, e) => Stale();

            Preview = Make.Grid("Code:70", "Item:200", "Cost:75:r", "Selling:80:r", "New selling:110:r", "Wholesale:95:r", "New w'sale:105:r", "Retail:75:r", "Check:150");
            Summary = new Label { Dock = DockStyle.Bottom, Height = 24, ForeColor = Theme.Muted, AutoEllipsis = true };
            _apply = Theme.KeyHint(Make.Button("Apply", () => Run(Apply), System.Drawing.Color.DarkGreen), "F9");

            _update = new Panel { Dock = DockStyle.Fill };
            var card = Make.Fill(Preview);
            card.Controls.Add(new Legend((Theme.TintRed, "Below cost"), (Theme.TintOrange, "Differs from printed retail")));
            _update.Controls.Add(card);
            _update.Controls.Add(Make.Row(DockStyle.Top, Make.Field("How", Mode), Make.Field("Selling %", Selling, 90),
                Make.Field("Wholesale % (blank = keep)", Wholesale, 180), Make.Field("Round", RoundUp),
                Theme.KeyHint(Make.Button("Preview", () => Run(ShowPreview), Theme.Accent), "F5"), _apply));
            _update.Controls.Add(Make.Row(DockStyle.Top, Make.Field("Supplier", Supplier), Make.Field("Manufacturer", Manufacturer),
                Make.Field("Category", Category), Make.Field("Name or code contains", Search, 170), All));
            _update.Controls.Add(Summary);

            CompareSearch = Make.Box(220, () => Run(ShowComparison));
            Compare = Make.Grid("Code:80", "Item:220", "Supplier:180", "Cost Rs:90:r", "Last bought:110", "Selling Rs:95:r", "Margin %:90:r", "Cheapest:90");
            ColumnFit.Keep(Preview, 1, 160, "Retail", "Wholesale", "New w'sale");
            ColumnFit.Keep(Compare, 1, 160, "Cheapest", "Last bought");
            CompareSummary = new Label { Dock = DockStyle.Bottom, Height = 24, ForeColor = Theme.Muted, AutoEllipsis = true };
            _compare = new Panel { Dock = DockStyle.Fill, Visible = false };
            _compare.Controls.Add(Make.Fill(Compare));
            _compare.Controls.Add(Make.Row(DockStyle.Top, Make.Field("Name or code", CompareSearch, 240),
                Theme.KeyHint(Make.Button("Show", () => Run(ShowComparison), Theme.Accent), "Enter")));
            _compare.Controls.Add(CompareSummary);

            Controls.Add(_update);
            Controls.Add(_compare);
            Controls.Add(Tabs);
            Stale();
        }

        public override void Activated() => Run(LoadData);

        public override bool HandleKey(Keys key)
        {
            if (Tabs.Current == "compare") return false;
            if (key == Keys.F5) Run(ShowPreview);
            else if (key == Keys.F9) Run(Apply);
            else return false;
            return true;
        }

        internal async Task LoadData()
        {
            var f = await Api.Get<BulkFilters>("prices/bulk-filters");
            _filling = true;
            void Put(ComboBox combo, string any, object[] choices)
            {
                string keep = combo.SelectedItem?.ToString();
                combo.Items.Clear();
                combo.Items.Add(any);
                combo.Items.AddRange(choices);
                combo.SelectedIndex = Math.Max(0, combo.Items.Cast<object>().ToList().FindIndex(c => c.ToString() == keep));
            }
            Put(Supplier, "Any supplier", f.Suppliers.Cast<object>().ToArray());
            Put(Manufacturer, "Any manufacturer", f.Manufacturers.Cast<object>().ToArray());
            Put(Category, "Any category", f.Categories.Cast<object>().ToArray());
            _filling = false;
        }

        internal async Task ShowTab()
        {
            bool compare = Tabs.Current == "compare";
            _compare.Visible = compare;
            _update.Visible = !compare;
            if (compare) await ShowComparison();
        }

        /// <summary>Anything changed after a preview needs a new one before Apply.</summary>
        private void Stale()
        {
            if (_filling) return;
            _previewed = null;
            _apply.Enabled = false;
            Preview.Items.Clear();
            Summary.Text = "Choose the items and the change, then Preview. Nothing is saved until Apply.";
        }

        /// <summary>A percentage with an optional sign, as hundredths of a percent.</summary>
        private static bool TryBps(string text, out int bps)
        {
            bps = 0;
            text = text.Trim();
            int sign = text.StartsWith("-") ? -1 : 1;
            if (text.StartsWith("-") || text.StartsWith("+")) text = text.Substring(1);
            // a comma is refused: "2,5" would otherwise read as 25
            if (text.Any(c => (c < '0' || c > '9') && c != '.') || !Money.TryParse(text, out long value) || value > 100000) return false;
            bps = sign * (int)value;
            return true;
        }

        private BulkPriceRequest Request()
        {
            int selling, wholesale = 0;
            if (!TryBps(Selling.Text, out selling) || (Wholesale.Text.Trim() != "" && !TryBps(Wholesale.Text, out wholesale)))
            {
                Ui.Error("Enter the percentage, for example 5 or -2.5.");
                return null;
            }
            var request = new BulkPriceRequest
            {
                SupplierId = (Supplier.SelectedItem as NamedId)?.Id,
                CategoryId = (Category.SelectedItem as NamedId)?.Id,
                Manufacturer = Manufacturer.SelectedIndex > 0 ? (string)Manufacturer.SelectedItem : null,
                Q = Search.Text.Trim(), All = All.Checked,
                Mode = (string)Mode.SelectedItem == Percent ? "percent" : "margin",
                SellingBps = selling, WholesaleBps = Wholesale.Text.Trim() == "" ? (int?)null : wholesale,
                RoundToCents = Rounding[Math.Max(0, RoundUp.SelectedIndex)].Cents
            };
            if (!request.All && request.SupplierId == null && request.CategoryId == null && request.Manufacturer == null && request.Q == "")
            {
                Ui.Error("Choose a supplier, manufacturer, category or name, or tick All items.");
                return null;
            }
            return request;
        }

        internal async Task ShowPreview()
        {
            var request = Request();
            if (request == null) return;
            var r = await Api.Post<BulkPricePreview>("prices/bulk-preview", request);
            Preview.Items.Clear();
            foreach (var x in r.Rows)
            {
                var row = Preview.Add(x, x.Code, x.Name, Money.Format(x.CostCents), Money.Format(x.OldSellingCents), Money.Format(x.NewSellingCents),
                    Money.Format(x.OldWholesaleCents), Money.Format(x.NewWholesaleCents), x.RetailCents == null ? "" : Money.Format(x.RetailCents.Value),
                    string.Join(", ", new[] { x.BelowCost ? "Below cost" : null, x.OffRetail ? "Off retail" : null }.Where(t => t != null)));
                row.BackColor = x.BelowCost ? Theme.TintRed : x.OffRetail ? Theme.TintOrange : System.Drawing.Color.Empty;
            }
            Theme.ApplySort(Preview);
            ColumnFit.Fit(Preview);
            request.Token = r.Token;
            _previewed = request;
            _previewCount = r.Rows.Count;
            _apply.Enabled = r.Rows.Count > 0;
            Summary.Text = (r.Rows.Count == 0 ? "No price would change." : $"{r.Rows.Count} price(s) would change, {r.Rows.Count(x => x.BelowCost)} below cost.")
                           + (r.Skipped > 0 ? $" {r.Skipped} item(s) left out: no cost, or no price left." : "");
        }

        internal async Task Apply()
        {
            if (_previewed == null || _previewCount == 0) { Ui.Info("Preview the new prices first."); return; }
            int below = Preview.Items.Cast<ListViewItem>().Count(r => ((BulkPriceRow)r.Tag).BelowCost);
            if (!Ui.ConfirmDestructive($"Change {_previewCount} price(s)?" + (below > 0 ? $"\n\n{below} of them would be BELOW COST." : ""))) return;
            BulkPriceResult done;
            try { done = await Api.Post<BulkPriceResult>("prices/bulk-apply", _previewed); }
            catch (ApiException ex) when (ex.Code == "preview_stale")
            {
                Stale();
                throw;
            }
            Stale();
            Selling.Clear();
            Wholesale.Clear();
            Summary.Text = $"{done.Changed} price(s) changed. Bills and slips already saved keep their prices.";
            Say(Summary.Text);
        }

        internal async Task ShowComparison()
        {
            var r = await Api.Get<PriceComparison>("reports/price-comparison?q=" + Uri.EscapeDataString(CompareSearch.Text.Trim()));
            Compare.Items.Clear();
            foreach (var x in r.Rows)
            {
                var row = Compare.Add(x, x.Code, x.Name, x.Supplier, Money.Format(x.CostCents), x.Date, Money.Format(x.SellingCents),
                    (x.MarginBps / 100m).ToString("0.00", System.Globalization.CultureInfo.InvariantCulture), x.Cheapest ? "Cheapest" : "");
                if (x.Cheapest) row.BackColor = Theme.TintGreen;
            }
            Theme.ApplySort(Compare);
            ColumnFit.Fit(Compare);
            int shown = r.Rows.Select(x => x.ItemId).Distinct().Count();
            CompareSummary.Text = r.Rows.Count == 0 ? "Nothing received from a supplier in the last 12 months matches."
                : (shown < r.TotalItems ? $"First {shown} of {r.TotalItems} items; type a name to narrow. " : "") +
                  "Each supplier's last cost in the past 12 months.";
        }
    }
}
