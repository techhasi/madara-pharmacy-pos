using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Forms;
using Madara.Shared;
using Newtonsoft.Json.Linq;
using Choice = Madara.Client.Views.ReportView.Choice;

namespace Madara.Client.Views
{
    /// <summary>How each medicine is selling, by day or month, with filters and export. See docs/specs/reports.md.</summary>
    public class MedicineSalesView : View
    {
        public override string Title => "Medicine sales";

        private const int PageSize = 500;

        // filters
        internal readonly ComboBox Period, GroupBy, Staff, Method, SaleType, Manufacturer, Supplier, Rack, Show, Sort;
        internal readonly DateTimePicker From, To;
        internal readonly TextBox Search;
        internal readonly CheckBox Schedule3;
        // figures
        internal readonly Label MedicinesSold, UnitsSold, NetSales;
        internal readonly ComboBox Measure;
        internal readonly ReportChart Chart = new ReportChart { Dock = DockStyle.Fill };
        internal readonly ListView Table;
        internal readonly Button AllMedicines, ExportByPeriod;
        internal readonly Label Note = new Label { Dock = DockStyle.Fill, Margin = new Padding(0), ForeColor = Theme.Muted, Font = Theme.Small, TextAlign = ContentAlignment.MiddleLeft, AutoEllipsis = true, UseMnemonic = false };

        internal bool IncludeChart;
        private ShopDto _shop;
        private string _filters;                        // in words, for exports
        private MedicineReportDto _report, _one;        // _one: the chosen medicine alone
        private int _picked;                            // 0 = all medicines
        private string _query;                          // the filters of the figures on the screen
        private bool _filling, _stale, _staffLoaded;

        public MedicineSalesView(Api api) : base(api)
        {
            _filling = true;
            Period = ReportView.Combo(ReportView.Periods.Cast<object>().ToArray(), 2);
            From = ReportView.Picker();
            To = ReportView.Picker();
            GroupBy = ReportView.Combo(new object[] { new Choice("day", "Day"), new Choice("week", "Week"), new Choice("month", "Month") }, 0);
            Staff = ReportView.Combo(new object[] { new Choice("", "All staff") }, 0);
            Method = ReportView.Combo(new object[] { new Choice("", "All methods") }
                .Concat(ReportView.Methods.Select(m => (object)new Choice(m, ReportView.MethodName(m)))).ToArray(), 0);
            Search = new TextBox { Anchor = AnchorStyles.Left | AnchorStyles.Right, Margin = new Padding(0, 2, 6, 0), Font = Theme.Body, BorderStyle = BorderStyle.FixedSingle };
            Manufacturer = ReportView.Combo(new object[] { new Choice("", "All") }, 0);
            Supplier = ReportView.Combo(new object[] { new Choice("", "All") }, 0);
            Rack = ReportView.Combo(new object[] { new Choice("", "All") }, 0);
            Show = ReportView.Combo(new object[] { new Choice("all", "All"), new Choice("selling", "Selling"), new Choice("not_selling", "Not selling") }, 0);
            Sort = ReportView.Combo(new object[] { new Choice("qty", "Units"), new Choice("net", "Net, Rs"), new Choice("name", "Name"), new Choice("profit", "Profit") }, 0);
            SaleType = ReportView.SaleTypes();
            Schedule3 = new CheckBox { Text = "Schedule III only", AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(0, 2, 0, 0), Font = Theme.Body };
            Measure = ReportView.Combo(new object[] { new Choice("qty", "Units"), new Choice("net", "Net, Rs") }, 0);
            Measure.Anchor = AnchorStyles.Right;
            Measure.Width = 90;
            ApplyPeriod();
            _filling = false;

            Period.SelectedIndexChanged += (s, e) => { if (_filling) return; ApplyPeriod(); Changed(); };
            foreach (var combo in new[] { GroupBy, Staff, Method, SaleType, Manufacturer, Supplier, Rack, Show, Sort })
                combo.SelectedIndexChanged += (s, e) => { if (!_filling) Changed(); };
            From.ValueChanged += (s, e) => CustomDate(From);
            To.ValueChanged += (s, e) => CustomDate(To);
            Schedule3.CheckedChanged += (s, e) => Changed();
            Search.KeyDown += (s, e) => { if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; Changed(); } };
            Measure.SelectedIndexChanged += (s, e) => Render();

            var refresh = Make.Button("Refresh", Reload, Theme.Accent);
            refresh.Dock = DockStyle.Fill;
            refresh.Margin = new Padding(4, 0, 0, 0);
            var filters = Filters(("Period", Period, 16), ("From", From, 15), ("To", To, 15), ("Group by", GroupBy, 11), ("Staff", Staff, 15), ("Payment", Method, 15),
                ("Sale type", SaleType, 13));
            filters.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 92));
            filters.Controls.Add(refresh, 7, 0);
            filters.SetRowSpan(refresh, 2);
            var more = Filters(("Search medicine", Search, 23), ("Manufacturer", Manufacturer, 19), ("Supplier", Supplier, 20),
                ("Rack", Rack, 11), ("Show", Show, 16), ("Sort by", Sort, 11));
            more.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 136));
            more.Controls.Add(Schedule3, 6, 1);

            var tiles = new TableLayoutPanel { Dock = DockStyle.Top, Height = 66, ColumnCount = 3, RowCount = 1 };
            tiles.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            Label Tile(string caption)
            {
                var value = new Label { Text = "-", Dock = DockStyle.Fill, Margin = new Padding(0), TextAlign = ContentAlignment.MiddleLeft, UseMnemonic = false };
                var inside = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2, BackColor = Theme.Card };
                inside.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
                inside.RowStyles.Add(new RowStyle(SizeType.Absolute, 17));
                inside.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
                inside.Controls.Add(new Label { Text = caption, Dock = DockStyle.Fill, ForeColor = Theme.Muted, Font = Theme.Small, Margin = new Padding(0) }, 0, 0);
                inside.Controls.Add(value, 0, 1);
                var card = new CardPanel { Dock = DockStyle.Fill, Margin = new Padding(0, 0, 8, 6), Padding = new Padding(8, 4, 8, 4) };
                card.Controls.Add(inside);
                tiles.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 33.33f));
                tiles.Controls.Add(card);
                Theme.Fit(value, ReportView.FigureFonts.Skip(2).ToArray());
                return value;
            }
            MedicinesSold = Tile("Medicines sold");
            UnitsSold = Tile("Units sold");
            NetSales = Tile("Net, Rs");

            AllMedicines = Make.Button("All medicines", () => Pick(0));
            ExportByPeriod = ReportExport.Button("Export by day", type => Run(() => Then(() => ExportPivot(type))), on => IncludeChart = on);
            var export = ReportExport.Button("Export", type => Run(() => Then(() => ExportTable(type))), on => IncludeChart = on);
            var head = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 5, RowCount = 1, Margin = new Padding(0) };
            head.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            head.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            for (int i = 0; i < 4; i++) head.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            head.Controls.Add(Note, 0, 0);
            var buttons = new Control[] { AllMedicines, Measure, export, ExportByPeriod };
            for (int i = 0; i < buttons.Length; i++)
            {
                buttons[i].Anchor = AnchorStyles.Right;
                head.Controls.Add(buttons[i], i + 1, 0);
            }
            AllMedicines.Visible = false;

            // name and main figures first; returns, code and generic name can be scrolled to in a small window
            Table = Make.Grid("Medicine:200", "Units:60:r", "Net, Rs:100:r", "Bills:52:r", "Avg/day:74:r",
                "In stock:80:r", "Last sold:96", "Profit, Rs:100:r", "Margin %:80:r", "Cost, Rs:100:r", "Returned:80:r", "Code:70", "Generic name:160");
            Theme.OnResize(Table, FitTable);
            Table.SelectedIndexChanged += (s, e) =>
            {
                if (!_filling && Table.SelectedItems.Count == 1) Pick((int)Table.SelectedItems[0].Tag);
            };

            var chartCard = Make.Fill(Chart);
            chartCard.Margin = new Padding(0, 0, 0, 8);
            chartCard.Padding = new Padding(4);
            var tableCard = Make.Fill(Table);
            tableCard.Padding = new Padding(4);
            tableCard.Margin = new Padding(0);
            var body = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3 };
            body.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            body.RowStyles.Add(new RowStyle(SizeType.Absolute, 46));
            body.RowStyles.Add(new RowStyle(SizeType.Absolute, 0));
            body.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            body.Controls.Add(head, 0, 0);
            body.Controls.Add(chartCard, 0, 1);
            body.Controls.Add(tableCard, 0, 2);
            body.SizeChanged += (s, e) =>
            {
                int room = body.Height - (int)body.RowStyles[0].Height;
                if (room > 0) body.RowStyles[1].Height = room * 47 / 100;
            };

            Controls.Add(body);
            Controls.Add(tiles);
            Controls.Add(more);
            Controls.Add(filters);
        }

        private static TableLayoutPanel Filters(params (string Caption, Control Input, float Width)[] cells)
        {
            var row = new TableLayoutPanel { Dock = DockStyle.Top, Height = 56, ColumnCount = cells.Length + 1, RowCount = 2, Padding = new Padding(0, 0, 0, 6) };
            row.RowStyles.Add(new RowStyle(SizeType.Absolute, 18));
            row.RowStyles.Add(new RowStyle(SizeType.Absolute, 32));
            for (int i = 0; i < cells.Length; i++)
            {
                row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, cells[i].Width));
                row.Controls.Add(new Label { Text = cells[i].Caption, Dock = DockStyle.Fill, ForeColor = Theme.Muted, Font = Theme.Small, Margin = new Padding(0), AutoEllipsis = true }, i, 0);
                row.Controls.Add(cells[i].Input, i, 1);
            }
            return row;
        }

        public override void Activated() => Reload();

        private void Reload()
        {
            ApplyPeriod();
            if (!Pending.IsCompleted) { _stale = true; return; }
            Run(() => Then(LoadData));
        }

        private void Changed()
        {
            if (!Pending.IsCompleted) { _stale = true; return; }
            Run(() => Then(LoadReport));
        }

        /// <summary>An action, then whatever was asked for on the screen while it ran.</summary>
        private async Task Then(Func<Task> action)
        {
            await action();
            while (_stale) await LoadReport();
        }

        // ── loading ──────────────────────────────────────────────────────────
        /// <summary>The filter lists and everything shown.</summary>
        internal async Task LoadData()
        {
            _shop = null;       // asked again, in case the settings changed
            await LoadChoices();
            await LoadReport();
        }

        private async Task LoadChoices()
        {
            if (!_staffLoaded)
            {
                var r = await Api.Get<JObject>("users");
                _filling = true;
                foreach (var u in r["users"].Select(t => t.ToObject<UserDto>()))
                    Staff.Items.Add(new Choice(u.Id.ToString(CultureInfo.InvariantCulture), u.DisplayName));
                _filling = false;
                _staffLoaded = true;
            }
            var lists = await Api.Get<MedicineFiltersDto>("reports/medicines/filters");
            Offer(Manufacturer, lists.Manufacturers.Select(m => new Choice(m, m)));
            Offer(Supplier, lists.Suppliers.Select(s => new Choice(s.Id.ToString(CultureInfo.InvariantCulture), s.Name)));
            Offer(Rack, lists.Racks.Select(r => new Choice(r, r)));
        }

        /// <summary>Replaces what follows "All", keeping the choice made.</summary>
        private void Offer(ComboBox combo, IEnumerable<Choice> choices)
        {
            string was = ((Choice)combo.SelectedItem).Value;
            bool filling = _filling;
            _filling = true;
            while (combo.Items.Count > 1) combo.Items.RemoveAt(1);
            foreach (var choice in choices)
            {
                combo.Items.Add(choice);
                if (choice.Value == was) combo.SelectedIndex = combo.Items.Count - 1;
            }
            if (combo.SelectedIndex < 0) combo.SelectedIndex = 0;
            // the list may be wider than its box, so long names can be read
            combo.DropDownWidth = Math.Min(400, combo.Items.Cast<object>()
                .Max(i => TextRenderer.MeasureText(i.ToString(), combo.Font).Width) + SystemInformation.VerticalScrollBarWidth + 4);
            _filling = filling;
        }

        private string Query()
        {
            ApplyPeriod();
            string Value(ComboBox combo) => Uri.EscapeDataString(((Choice)combo.SelectedItem).Value);
            return $"reports/medicines?from={ReportView.Iso(From.Value)}&to={ReportView.Iso(To.Value)}&group={Value(GroupBy)}" +
                   $"&user_id={Value(Staff)}&method={Value(Method)}&sale_type={Value(SaleType)}&q={Uri.EscapeDataString(Search.Text.Trim())}" +
                   $"&manufacturer={Value(Manufacturer)}&supplier_id={Value(Supplier)}&rack={Value(Rack)}" +
                   $"&schedule3={(Schedule3.Checked ? "1" : "")}&moving={Value(Show)}&sort={Value(Sort)}";
        }

        private async Task LoadReport()
        {
            _shop = _shop ?? await Api.Get<ShopDto>("shop");
            string query, filters;
            MedicineReportDto report, one;
            do
            {
                _stale = false;
                query = Query();
                filters = Words();
                report = await Api.Get<MedicineReportDto>(query);
                one = _picked == 0 ? null : await Api.Get<MedicineReportDto>(query + "&item_id=" + _picked);
            }
            while (_stale);         // a filter moved while we were asking

            _query = query;
            _filters = filters;
            _report = report;
            _one = one;
            if (_one != null && _one.Total == 0) { _one = null; _picked = 0; }     // the filters no longer include it
            var t = report.Totals;
            MedicinesSold.Text = t.MedicinesSold.ToString("#,##0", CultureInfo.InvariantCulture);
            UnitsSold.Text = t.Qty.ToString("#,##0", CultureInfo.InvariantCulture);
            NetSales.Text = Money.Format(t.NetCents);
            ExportByPeriod.Text = "Export by " + report.Group;
            Fill();
            Render();
        }

        private void Pick(int item)
        {
            if (item == _picked) return;
            _picked = item;
            if (item == 0)
            {
                _one = null;
                _filling = true;
                Table.SelectedItems.Clear();
                _filling = false;
                Render();
            }
            if (!Pending.IsCompleted) { _stale = true; return; }
            if (item != 0) Run(() => Then(LoadPicked));
        }

        private async Task LoadPicked()
        {
            var one = await Api.Get<MedicineReportDto>(_query + "&item_id=" + _picked);
            if (_stale || _picked == 0 || one.Total == 0) return;
            _one = one;
            Render();
        }

        // ── showing ──────────────────────────────────────────────────────────
        private void Fill()
        {
            _filling = true;
            Table.BeginUpdate();
            Table.Items.Clear();
            foreach (var r in _report.Items)
            {
                var row = Table.Add(r.ItemId, r.Name, r.Qty, Money.Format(r.NetCents), r.Bills,
                    r.AveragePerDay.ToString("0.##", CultureInfo.InvariantCulture), r.OnHandQty, r.LastSold ?? "never",
                    Money.Format(r.ProfitCents), ReportExport.Text(ReportView.Percent(r.MarginBps)), Money.Format(r.CostCents),
                    r.ReturnedQty, r.Code, r.GenericName);
                // a medicine that did not move has no margin and stays unmarked
                row.ForeColor = ReportView.MarginColour(r.MarginBps, r.ProfitCents, Table.ForeColor);
                if (r.ItemId == _picked) row.Selected = true;
            }
            Theme.ApplySort(Table);
            Table.EndUpdate();
            _filling = false;
            FitTable();
        }

        /// <summary>Every figure in full; the name is readable, and the columns up to Last sold stay in view if they can.</summary>
        private void FitTable()
        {
            Theme.FitColumns(Table);
            if (Table.Columns.Count == 0 || Table.Width <= 0) return;
            int name = Table.Items.Cast<ListViewItem>().Select(r => TextRenderer.MeasureText(r.Text, Theme.Body).Width + 18)
                .DefaultIfEmpty(0).Max();
            // columns 1 to 6 end with Last sold
            int beside = Table.Width - SystemInformation.VerticalScrollBarWidth - 4 - Table.Columns.Cast<ColumnHeader>().Skip(1).Take(6).Sum(c => c.Width);
            // a long name in a small window: the daily average (also in the export) makes room for it
            var average = Table.Columns[4];
            if (name > beside && average.Width > 0) { beside += average.Width; average.Width = 0; }
            Table.Columns[0].Width = Math.Max(Table.Columns[0].Width, Math.Min(name, Math.Max(150, Math.Min(320, beside))));
        }

        private void Render()
        {
            var shown = _one ?? _report;
            AllMedicines.Visible = _one != null;
            if (shown == null) return;
            bool net = ((Choice)Measure.SelectedItem).Value == "net";
            var points = shown.Series.Select(b => new ChartPoint(BucketName(b.Start, full: false), net ? b.NetCents : b.Qty,
                net ? "Rs " + Money.Format(b.NetCents) : b.Qty + " units",
                $"{BucketName(b.Start, full: true)}: {b.Qty} units, Rs {Money.Format(b.NetCents)}")).ToList();
            Chart.Draw(ReportChartKind.Column, points, _one != null ? "No sales of this medicine in this period" : "No sales in this period", null, units: !net);

            string what = net ? "Net, Rs" : "Units";
            Note.Text = _one != null ? $"{_one.Items[0].Name}\n{what} per {_report.Group}."
                : _report.Total > _report.Items.Count ? $"First {_report.Items.Count:#,##0} of {_report.Total:#,##0} listed; exports have all.\nNet is after discounts and refunds."
                : ((Choice)Show.SelectedItem).Value == "not_selling" ? "On sale, but nothing sold in these dates.\nFor the filters chosen."
                : "Click a medicine for its chart. Net is after discounts\nand refunds. Red: loss. Amber: margin under 10%.";
        }

        private string BucketName(string start, bool full)
        {
            var d = DateTime.ParseExact(start, "yyyy-MM-dd", CultureInfo.InvariantCulture);
            string As(string format) => d.ToString(format, CultureInfo.InvariantCulture);
            if (_report.Group == "month") return As(full ? "MMMM yyyy" : "MMM yy");
            if (_report.Group == "week") return full ? "Week from " + As("d MMM yyyy") : As("d MMM");
            return As(full ? "ddd d MMM yyyy" : "d MMM");
        }

        // ── export ───────────────────────────────────────────────────────────
        /// <summary>The table with every row the filters give, not only those on the screen.</summary>
        internal async Task ExportTable(string type = "xlsx")
        {
            if (_query == null) return;             // nothing loaded yet
            string path = ReportView.PickFile($"medicines-{_report.From}_{_report.To}.{type}");
            if (path == null) return;
            string query = _query;
            var doc = Document("MEDICINE SALES REPORT", "Medicine sales");
            doc.Columns = new[] { "Code", "Medicine", "Generic name", "Manufacturer", "Units", "Returned", "Net, Rs", "Cost, Rs", "Profit, Rs", "Margin %",
                                  "Bills", "Avg/day", "In stock", "Last sold" };
            doc.Right = doc.Columns.Select((c, i) => i >= 4 && i <= 12).ToArray();
            doc.KeyColumns = 2;
            var totals = _report.Totals;
            for (int offset = 0, total = 1; offset < total; offset += PageSize)
            {
                var page = await Api.Get<MedicineReportDto>($"{query}&limit={PageSize}&offset={offset}");
                total = page.Total;
                totals = page.Totals;
                foreach (var r in page.Items)
                    doc.Rows.Add(new object[] { r.Code, r.Name, r.GenericName, r.Manufacturer, r.Qty, r.ReturnedQty,
                        new Cents(r.NetCents), new Cents(r.CostCents), new Cents(r.ProfitCents), ReportView.Percent(r.MarginBps),
                        r.Bills, r.AveragePerDay, r.OnHandQty, r.LastSold ?? "never" });
            }
            if (doc.Rows.Count > 0)
                doc.Totals = new object[] { "Total", null, null, null, totals.Qty, totals.ReturnedQty, new Cents(totals.NetCents),
                    new Cents(totals.CostCents), new Cents(totals.ProfitCents), ReportView.Percent(totals.MarginBps), totals.Bills, null, null, null };
            if (ReportExport.Save(doc, path)) Say("Saved " + path);
        }

        /// <summary>Units of each medicine in each day, week or month.</summary>
        internal async Task ExportPivot(string type = "xlsx")
        {
            if (_query == null) return;
            var (from, to, group) = (_report.From, _report.To, _report.Group);
            string path = ReportView.PickFile($"medicines-by-{group}-{from}_{to}.{type}");
            if (path == null) return;
            string query = _query;
            var doc = Document($"MEDICINE UNITS BY {group.ToUpperInvariant()} REPORT", "Units by " + group);
            doc.KeyColumns = 2;
            for (int offset = 0, total = 1; offset < total; offset += PageSize)
            {
                var page = await Api.Get<MedicinePivotDto>($"{query}&format=pivot&limit={PageSize}&offset={offset}");
                total = page.Total;
                if (offset == 0)
                {
                    doc.Columns = new[] { "Code", "Medicine" }
                        .Concat(page.Columns.Select(c => group == "month" ? c.Substring(0, 7) : group == "week" ? "Week " + c : c))
                        .Concat(new[] { "Total" }).ToArray();
                    doc.Right = doc.Columns.Select((c, i) => i >= 2).ToArray();
                }
                foreach (var r in page.Rows)
                    doc.Rows.Add(new object[] { r.Code, r.Name }.Concat(r.Values.Cast<object>()).Concat(new object[] { r.Total }).ToArray());
            }
            if (doc.Rows.Count > 0)
                doc.Totals = doc.Columns.Select((c, i) => i == 0 ? "Total" : i == 1 ? null : (object)doc.Rows.Sum(r => (long)r[i])).ToArray();
            if (ReportExport.Save(doc, path)) Say("Saved " + path);
        }

        /// <summary>Title block for the figures now on the screen.</summary>
        private ReportDocument Document(string title, string sheet)
        {
            var doc = new ReportDocument
            {
                Title = title, Sheet = sheet, Shop = _shop, Filters = _filters,
                Period = ReportExport.Dates(_report.From, _report.To)
            };
            if (IncludeChart)
            {
                doc.Chart = Chart.Png();
                doc.ChartCaption = $"{(_one != null ? _one.Items[0].Name : "All listed medicines")}: {Measure.SelectedItem} per {_report.Group}";
            }
            return doc;
        }

        /// <summary>The filters in words, leaving out those that keep everything.</summary>
        private string Words()
        {
            var parts = new List<string> { $"Group by: {GroupBy.SelectedItem}", $"Staff: {Staff.SelectedItem}", $"Payment: {Method.SelectedItem}" };
            if (((Choice)SaleType.SelectedItem).Value != "") parts.Add("Sale type: " + SaleType.SelectedItem);
            if (Search.Text.Trim() != "") parts.Add("Search: " + Search.Text.Trim());
            foreach (var (name, combo) in new[] { ("Manufacturer", Manufacturer), ("Supplier", Supplier), ("Rack", Rack) })
                if (((Choice)combo.SelectedItem).Value != "") parts.Add($"{name}: {combo.SelectedItem}");
            if (Schedule3.Checked) parts.Add("Schedule III only");
            parts.Add("Show: " + Show.SelectedItem);
            parts.Add("Sort by: " + Sort.SelectedItem);
            return string.Join("  |  ", parts);
        }

        // ── period ───────────────────────────────────────────────────────────
        private void ApplyPeriod()
        {
            var dates = ReportView.PeriodDates(Period.SelectedIndex);
            if (dates == null) { From.Enabled = To.Enabled = true; return; }
            bool was = _filling;
            _filling = true;
            From.Value = dates.Value.From;
            To.Value = dates.Value.To;
            From.Enabled = To.Enabled = false;
            _filling = was;
        }

        private void CustomDate(DateTimePicker moved)
        {
            if (_filling) return;
            if (From.Value.Date > To.Value.Date)
            {
                _filling = true;
                if (moved == From) To.Value = From.Value; else From.Value = To.Value;
                _filling = false;
            }
            Changed();
        }
    }
}
