using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Forms;
using Madara.Shared;
using Newtonsoft.Json.Linq;

namespace Madara.Client.Views
{
    /// <summary>
    /// Sales and stock reports with filters and charts, plus the daily summary, backup and
    /// bill cancellation (US-06, US-14). See docs/specs/reports.md.
    /// </summary>
    public class ReportView : View
    {
        public override string Title => "Reports";

        internal static readonly string[] Periods = { "Today", "Yesterday", "Last 7 days", "This month", "Last month", "Custom" };
        internal static readonly string[] Methods = { "cash", "card", "lankaQR", "transfer", "wallet", "voucher", "cheque", "credit" };

        /// <summary>Asks where to save an export; null when cancelled. Tests answer it.</summary>
        internal static Func<string, string> PickFile = name =>
        {
            string type = Path.GetExtension(name).TrimStart('.');
            using (var dialog = new SaveFileDialog
            {
                FileName = name, Filter = "Excel workbook (*.xlsx)|*.xlsx|PDF (*.pdf)|*.pdf|CSV files (*.csv)|*.csv",
                FilterIndex = type == "pdf" ? 2 : type == "csv" ? 3 : 1, DefaultExt = type
            })
                return dialog.ShowDialog() == DialogResult.OK ? dialog.FileName : null;
        };

        /// <summary>Draw the chart on the first page of a PDF.</summary>
        internal bool IncludeChart;
        private ShopDto _shop;
        // the rows behind each table, with numbers still as numbers
        private readonly Dictionary<string, List<object[]>> _rows = new Dictionary<string, List<object[]>>();
        private string _salesFilters;
        private JObject _daily;

        // filters
        internal readonly ComboBox Period, GroupBy, Staff, Method, SaleType, ChartType;
        /// <summary>Which ranking (Top items) or which breakdown (Profit) is shown.</summary>
        internal readonly ComboBox Variant;
        internal readonly DateTimePicker From, To;
        // figures
        internal readonly Label NetSales, BillCount, AverageBill, Discounts, Returns, GrossProfit, Margin;
        internal readonly FilterBar Tabs;
        internal readonly ReportChart Chart = new ReportChart { Dock = DockStyle.Fill };
        private readonly Label _note = new Label { Dock = DockStyle.Fill, ForeColor = Theme.Muted, Font = Theme.Small, TextAlign = ContentAlignment.MiddleLeft, AutoEllipsis = true };
        private readonly Label _chartLabel;
        private readonly Dictionary<string, ListView> _tables = new Dictionary<string, ListView>();
        private readonly Control _reportPage, _dayPage;
        // daily summary and cancellation
        internal readonly TextBox Date, BillNo, Summary;

        private SalesReportDto _sales;
        private StockReportDto _stock;
        private PurchaseReportDto _purchases;
        private ProfitLossDto _profitLoss;
        private ExceptionReportDto _exceptions;
        /// <summary>The kinds the exception report can be narrowed to.</summary>
        internal static readonly Choice[] ExceptionTypes =
        {
            new Choice("", "All types"), new Choice("cancelled_bill", "Cancelled bills"), new Choice("discount_override", "Owner overrides"),
            new Choice("below_cost", "Below cost"), new Choice("off_mrp", "Off printed retail"), new Choice("price_change", "Price changes"),
            new Choice("stock_adjustment", "Stock adjustments"), new Choice("return_without_bill", "Returns, no bill"),
            new Choice("cash_refund", "Cash refunds"), new Choice("void_sale", "Voided sales"), new Choice("reprint", "Reprints"),
            new Choice("denied", "Refused actions"), new Choice("lockout", "Lock-outs"), new Choice("cash_difference", "Cash differences")
        };
        private readonly Dictionary<string, ReportChartKind> _kinds = new Dictionary<string, ReportChartKind>
            { { "", ReportChartKind.Column }, { "method", ReportChartKind.Bar }, { "profit", ReportChartKind.Column } };
        private readonly Dictionary<string, int> _variants = new Dictionary<string, int> { { "items", 0 }, { "profit", 0 }, { "exceptions", 0 } };
        private bool _filling, _stale, _staffLoaded;
        // the dates of the figures on the screen, which the filters may have moved past
        private string _salesRange, _stockDay;
        private readonly Action _sizeChart;
        private readonly Control _chartCard;
        private static bool NoChart(string tab) => tab == "pl" || tab == "exceptions";

        internal sealed class Choice
        {
            public readonly string Value, Text;
            public Choice(string value, string text) { Value = value; Text = text; }
            public override string ToString() => Text;
        }

        public ReportView(Api api) : base(api)
        {
            _filling = true;
            Period = Combo(Periods.Cast<object>().ToArray(), 2);
            From = Picker();
            To = Picker();
            GroupBy = Combo(new object[] { new Choice("day", "Day"), new Choice("week", "Week"), new Choice("month", "Month") }, 0);
            Staff = Combo(new object[] { new Choice("", "All staff") }, 0);
            Method = Combo(new object[] { new Choice("", "All methods") }.Concat(Methods.Select(m => (object)new Choice(m, MethodName(m)))).ToArray(), 0);
            SaleType = SaleTypes();
            ApplyPeriod();
            _filling = false;

            Period.SelectedIndexChanged += (s, e) => { if (_filling) return; ApplyPeriod(); Changed(); };
            foreach (var combo in new[] { GroupBy, Staff, Method, SaleType }) combo.SelectedIndexChanged += (s, e) => { if (!_filling) Changed(); };
            From.ValueChanged += (s, e) => CustomDate(From);
            To.ValueChanged += (s, e) => CustomDate(To);

            var filters = new TableLayoutPanel { Dock = DockStyle.Top, Height = 56, ColumnCount = 8, RowCount = 2, Padding = new Padding(0, 0, 0, 6) };
            filters.RowStyles.Add(new RowStyle(SizeType.Absolute, 18));
            filters.RowStyles.Add(new RowStyle(SizeType.Absolute, 32));
            var cells = new (string Caption, Control Input, float Width)[]
            {
                ("Period", Period, 16), ("From", From, 15), ("To", To, 15), ("Group by", GroupBy, 11), ("Staff", Staff, 15), ("Payment", Method, 15),
                ("Sale type", SaleType, 13)
            };
            for (int i = 0; i < cells.Length; i++)
            {
                filters.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, cells[i].Width));
                filters.Controls.Add(new Label { Text = cells[i].Caption, Dock = DockStyle.Fill, ForeColor = Theme.Muted, Font = Theme.Small, Margin = new Padding(0) }, i, 0);
                filters.Controls.Add(cells[i].Input, i, 1);
            }
            filters.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 92));
            var refresh = Make.Button("Refresh", Reload, Theme.Accent);
            refresh.Dock = DockStyle.Fill;
            refresh.Margin = new Padding(4, 0, 0, 0);
            filters.Controls.Add(refresh, 7, 0);
            filters.SetRowSpan(refresh, 2);

            var tiles = new TableLayoutPanel { Dock = DockStyle.Top, Height = 78, ColumnCount = 7, RowCount = 1 };
            tiles.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            // money needs more room than a count or a percentage
            Label Tile(string caption, float width)
            {
                var value = new Label { Text = "-", Dock = DockStyle.Fill, Margin = new Padding(0), TextAlign = ContentAlignment.MiddleLeft, AutoEllipsis = true, UseMnemonic = false, Font = FigureFonts[0] };
                var inside = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2, BackColor = Theme.Card };
                inside.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
                inside.RowStyles.Add(new RowStyle(SizeType.Absolute, 18));
                inside.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
                inside.Controls.Add(new Label { Text = caption, Dock = DockStyle.Fill, ForeColor = Theme.Muted, Font = Theme.Small, Margin = new Padding(0), AutoEllipsis = true }, 0, 0);
                inside.Controls.Add(value, 0, 1);
                var card = new CardPanel { Dock = DockStyle.Fill, Margin = new Padding(0, 0, 6, 6), Padding = new Padding(6) };
                card.Controls.Add(inside);
                tiles.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, width));
                tiles.Controls.Add(card);
                value.SizeChanged += (s, e) => FitFigures();
                return value;
            }
            NetSales = Tile("Net sales, Rs", 17);
            BillCount = Tile("Bills", 10);
            AverageBill = Tile("Average bill, Rs", 15);
            Discounts = Tile("Discounts, Rs", 15);
            Returns = Tile("Returns, Rs", 15);
            GrossProfit = Tile("Gross profit, Rs", 17);
            Margin = Tile("Margin %", 11);

            Tabs = new FilterBar(TabClicked, ("", "Sales over time"), ("method", "By payment"), ("staff", "By staff"),
                ("items", "Top items"), ("profit", "Profit"), ("pl", "P & L"), ("exceptions", "Exceptions"), ("stock", "Stock"), ("purchases", "Purchases"), ("day", "Daily summary"));
            // the tabs have to fit the smallest window
            foreach (Button tab in Tabs.Controls)
            {
                tab.AutoSizeMode = AutoSizeMode.GrowAndShrink;
                tab.Padding = new Padding(4, 2, 4, 2);
            }

            // where ten full names do not fit one line, a second row would take the chart's room
            var buttons = Tabs.Controls.Cast<Button>().ToArray();
            var full = buttons.Select(b => b.Text).ToArray();
            string[] brief = { "Sales", "Payment", "Staff", "Items", "Profit", "P & L", "Exceptions", "Stock", "Purchases", "Daily" };
            SizeChanged += (s, e) =>
            {
                for (int i = 0; i < buttons.Length; i++) buttons[i].Text = full[i];
                if (buttons.Sum(b => b.GetPreferredSize(Size.Empty).Width + b.Margin.Horizontal) <= Width - Padding.Horizontal) return;
                for (int i = 0; i < buttons.Length; i++) buttons[i].Text = brief[i];
            };

            // chart over table; the table is the readable view of the same numbers
            ChartType = Make.Combo(110);
            ChartType.Anchor = AnchorStyles.Right;
            ChartType.SelectedIndexChanged += (s, e) =>
            {
                if (_filling || !(ChartType.SelectedItem is ReportChartKind kind)) return;
                _kinds[Tabs.Current] = kind;
                Render();
            };
            _chartLabel = new Label { Text = "Chart", AutoSize = true, ForeColor = Theme.Muted, Anchor = AnchorStyles.Right };
            Variant = Make.Combo(120);
            Variant.Anchor = AnchorStyles.Right;
            Variant.SelectedIndexChanged += (s, e) =>
            {
                if (_filling || Variant.SelectedIndex < 0) return;
                _variants[Tabs.Current] = Variant.SelectedIndex;
                Prepare();
                Fill();
            };
            var export = ReportExport.Button("Export", type => Export(type), on => IncludeChart = on);
            export.Anchor = AnchorStyles.Right;

            var head = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 5, RowCount = 1, Margin = new Padding(0) };
            head.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            head.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            for (int i = 0; i < 4; i++) head.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            head.Controls.Add(_note, 0, 0);
            head.Controls.Add(Variant, 1, 0);
            head.Controls.Add(_chartLabel, 2, 0);
            head.Controls.Add(ChartType, 3, 0);
            head.Controls.Add(export, 4, 0);

            var tableHost = new Panel { Dock = DockStyle.Fill };
            void Table(string tab, params string[] columns)
            {
                var card = Make.Fill(_tables[tab] = Make.Grid(columns));
                card.Padding = new Padding(4);
                var grid = _tables[tab];
                // a long supplier name gives way, so that the invoice date and the money are not cut or pushed off
                if (tab == "purchases") ColumnFit.Keep(grid, 2, 150, "Invoice no", "Discount, Rs", "VAT, Rs", "Gross, Rs");
                else Theme.KeepColumnsFitted(grid);
                card.Visible = tab == "";
                tableHost.Controls.Add(card);
            }
            Table("", "Period:260", "Bills:90:r", "Net sales, Rs:160:r");
            Table("method", "Payment method:260", "Bills:90:r", "Amount, Rs:160:r");
            Table("staff", "Staff:120", "Bills:58:r", "Gross, Rs:102:r", "Discount, Rs:108:r", "Net, Rs:102:r", "Average, Rs:100:r", "Returns, Rs:100:r");
            Table("items", "Item:240", "Quantity:80:r", "Net, Rs:120:r", "Cost, Rs:120:r", "Profit, Rs:120:r", "Margin %:90:r");
            Table("profit", "Period:200", "Sales, Rs:130:r", "Cost, Rs:130:r", "Profit, Rs:130:r", "Margin %:90:r");
            Table("profit-staff", "Staff:200", "Sales, Rs:130:r", "Cost, Rs:130:r", "Profit, Rs:130:r", "Margin %:90:r");
            Table("pl", "Profit and loss:420", "Rs:170:r");
            Table("exceptions", "What:190", "Time:120", "Staff:90", "Reference:100", "Details:340", "Rs:100:r");
            Table("stock", "Expiry month:220", "Batches:90:r", "Units:90:r", "Value at cost, Rs:170:r");
            Table("purchases", "Invoice date:100", "GRN:60:r", "Supplier:200", "Invoice no:110", "Gross, Rs:110:r", "Discount, Rs:110:r", "VAT, Rs:90:r", "Net, Rs:110:r");

            var chartCard = Make.Fill(Chart);
            chartCard.Margin = new Padding(0, 0, 0, 8);
            chartCard.Padding = new Padding(4);
            var report = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3 };
            report.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            report.RowStyles.Add(new RowStyle(SizeType.Absolute, 44));
            report.RowStyles.Add(new RowStyle(SizeType.Absolute, 0));     // the chart, sized below
            report.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            tableHost.Margin = new Padding(0);
            report.Controls.Add(head, 0, 0);
            report.Controls.Add(chartCard, 0, 1);
            report.Controls.Add(tableHost, 0, 2);
            _chartCard = chartCard;
            _reportPage = report;
            // the chart has a little over half; in a small window the ten item names take what they need from the table
            _sizeChart = () =>
            {
                int room = report.Height - (int)report.RowStyles[0].Height;
                if (room <= 0) return;
                if (NoChart(Tabs.Current)) { report.RowStyles[1].Height = 0; return; }
                int height = room * 57 / 100;
                if (Tabs.Current == "items")
                    height = Math.Max(height, Math.Min(room - 56, 10 * Theme.Small.Height + 44 + chartCard.Padding.Vertical + chartCard.Margin.Vertical));
                // else the table under it keeps its header and three rows on a low screen
                else height = Math.Min(height, Math.Max(100, room - 136));
                report.RowStyles[1].Height = height;
            };
            report.SizeChanged += (s, e) => _sizeChart();

            Date = Make.Box(90, () => Run(() => Then(LoadDay)));
            Date.Text = Iso(DateTime.Today);
            BillNo = Make.Box(120, () => Run(() => Then(CancelBill)));
            Summary = new TextBox { Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, BorderStyle = BorderStyle.None, BackColor = Theme.Card, Font = Theme.Px("Consolas", 11f) };
            var day = new Panel { Dock = DockStyle.Fill, Visible = false };
            day.Controls.Add(Make.Fill(Summary));
            day.Controls.Add(Make.Row(DockStyle.Top, Make.Label("Day"), Date, Theme.KeyHint(Make.Button("Show", () => Run(() => Then(LoadDay))), "Enter"),
                Make.Button("Back up now", () => Run(() => Then(BackUp))), ReportExport.Button("Export", type => Export(type), null)));
            day.Controls.Add(Make.Row(DockStyle.Bottom, Make.Label("Cancel bill (within 24 h)"), BillNo,
                Theme.KeyHint(Make.Button("Cancel bill", () => Run(() => Then(CancelBill)), Color.Firebrick), "Enter")));
            _dayPage = day;

            var pages = new Panel { Dock = DockStyle.Fill };
            pages.Controls.Add(report);
            pages.Controls.Add(day);
            Controls.Add(pages);
            Controls.Add(Tabs);
            Controls.Add(tiles);
            Controls.Add(filters);
            Prepare();
        }

        public override void Activated() => Reload();

        /// <summary>Asks again; a preset period moves on with the date. While busy it happens afterwards.</summary>
        private void Reload()
        {
            ApplyPeriod();
            if (!Pending.IsCompleted) { _stale = true; return; }
            Run(() => Then(LoadData));
        }

        /// <summary>An action, then whatever was asked for on the screen while it ran.</summary>
        private async Task Then(Func<Task> action)
        {
            await action();
            while (_stale) await LoadSales();
            if (Tabs.Current == "stock" && _stock == null) await LoadStock();
            if (Tabs.Current == "purchases" && _purchases == null) await LoadPurchases();
            if (Missing) await LoadOwnerReport();
        }

        private bool Missing => (Tabs.Current == "pl" && _profitLoss == null) || (Tabs.Current == "exceptions" && _exceptions == null);

        private void TabClicked()
        {
            Prepare();
            Render();
            // a running action loads the stock when it finishes
            if (Tabs.Current == "stock" && _stock == null && Pending.IsCompleted) Run(() => Then(LoadStock));
            if (Tabs.Current == "purchases" && _purchases == null && Pending.IsCompleted) Run(() => Then(LoadPurchases));
            if (Missing && Pending.IsCompleted) Run(() => Then(LoadOwnerReport));
        }

        internal ListView Table => _tables.TryGetValue(TableKey, out var table) ? table : null;

        private string TableKey => Tabs.Current == "profit" && _variants["profit"] == 1 ? "profit-staff" : Tabs.Current;

        // ── loading ──────────────────────────────────────────────────────────
        /// <summary>Everything on the screen, for the filters now chosen.</summary>
        internal async Task LoadData()
        {
            _shop = null;       // asked again, in case the settings changed
            await LoadStaff();
            await LoadSales();
            _stock = null;
            if (Tabs.Current == "stock") await LoadStock();
            if (Tabs.Current == "purchases") await LoadPurchases();
            if (_stale) await LoadSales();
            if (Missing) await LoadOwnerReport();
            await LoadDay();
        }


        private async Task LoadStaff()
        {
            _shop = _shop ?? await Api.Get<ShopDto>("shop");
            if (_staffLoaded) return;
            var r = await Api.Get<JObject>("users");
            _filling = true;
            foreach (var u in r["users"].Select(t => t.ToObject<UserDto>()))
                Staff.Items.Add(new Choice(u.Id.ToString(CultureInfo.InvariantCulture), u.DisplayName));
            _filling = false;
            _staffLoaded = true;
        }

        private async Task LoadSales()
        {
            SalesReportDto sales;
            string range, filters;
            do
            {
                _stale = false;
                ApplyPeriod();
                string from = Iso(From.Value), to = Iso(To.Value);
                range = $"{from}_{to}";
                filters = $"Group by: {GroupBy.SelectedItem}  |  Staff: {Staff.SelectedItem}  |  Payment: {Method.SelectedItem}  |  Sale type: {SaleType.SelectedItem}";
                string path = $"reports/sales?from={from}&to={to}&group={((Choice)GroupBy.SelectedItem).Value}" +
                              $"&user_id={((Choice)Staff.SelectedItem).Value}&method={((Choice)Method.SelectedItem).Value}" +
                              $"&sale_type={((Choice)SaleType.SelectedItem).Value}";
                sales = await Api.Get<SalesReportDto>(path);
            }
            while (_stale);         // a filter moved while we were asking

            _sales = sales;
            _purchases = null;      // of the old dates
            _profitLoss = null;
            _exceptions = null;
            _salesRange = range;
            _salesFilters = filters;
            var t = _sales.Totals;
            NetSales.Text = Money.Format(t.NetCents);
            BillCount.Text = t.Bills.ToString("#,##0", CultureInfo.InvariantCulture);
            AverageBill.Text = Money.Format(t.AverageCents);
            Discounts.Text = Money.Format(t.DiscountCents);
            Returns.Text = Money.Format(t.ReturnsCents);
            GrossProfit.Text = Money.Format(t.Profit.ProfitCents);
            Margin.Text = t.Profit.MarginBps == null ? "-" : Text(Percent(t.Profit.MarginBps)) + "%";
            GrossProfit.ForeColor = Margin.ForeColor = MarginColour(t.Profit.MarginBps, t.Profit.ProfitCents, Theme.Ink);
            FitFigures();
            Fill();
        }

        private async Task LoadStock()
        {
            _stock = await Api.Get<StockReportDto>("reports/stock");
            _stockDay = Iso(DateTime.Today);
            Fill();
        }

        /// <summary>Goods received by invoice date; only the dates filter it.</summary>
        private async Task LoadPurchases()
        {
            _purchases = await Api.Get<PurchaseReportDto>($"reports/purchases?from={Iso(From.Value)}&to={Iso(To.Value)}");
            Fill();
        }

        /// <summary>Profit and loss or exceptions, whichever is on the screen.</summary>
        private async Task LoadOwnerReport()
        {
            string range = $"from={Iso(From.Value)}&to={Iso(To.Value)}";
            if (Tabs.Current == "pl") _profitLoss = await Api.Get<ProfitLossDto>("reports/profit-loss?" + range);
            else _exceptions = await Api.Get<ExceptionReportDto>($"reports/exceptions?{range}&user_id={((Choice)Staff.SelectedItem).Value}");
            Fill();
        }

        internal async Task LoadDay()
        {
            _shop = _shop ?? await Api.Get<ShopDto>("shop");
            var r = await Api.Get<JObject>("reports/daily-summary?date=" + Uri.EscapeDataString(Date.Text.Trim()));
            _daily = r;
            string Rs(string key) => "Rs " + Money.Format((long)r[key]);
            var text = new StringBuilder()
                .AppendLine($"Sales for {r["date"]}").AppendLine()
                .AppendLine($"Bills     {r["bills_count"]}")
                .AppendLine($"Gross     {Rs("gross_cents")}")
                .AppendLine($"Discount  {Rs("discount_cents")}")
                .AppendLine($"Net       {Rs("net_cents")}")
                .AppendLine($"Returns   {Rs("returns_cents")}").AppendLine();
            foreach (var m in r["by_payment_method"])
                text.AppendLine($"{m["method"],-9} Rs {Money.Format((long)m["amount_cents"])}");
            var backup = r["backup_status"];
            text.AppendLine().AppendLine($"Last backup: {backup?["state"] ?? "never"} {Fmt.LocalTime((string)backup?["last_run"])}");
            if (backup?["error"] != null) text.AppendLine("Backup error: " + backup["error"]);
            if (!string.IsNullOrEmpty((string)backup?["warning"])) text.AppendLine("Backup warning: " + backup["warning"]);
            Summary.Text = text.ToString().Replace("\r\n", "\n").Replace("\n", "\r\n");
        }

        private void Changed()
        {
            if (!Pending.IsCompleted) { _stale = true; return; }
            Run(() => Then(async () => { await LoadStaff(); await LoadSales(); }));
        }

        /// <summary>The dates of a preset in <see cref="Periods"/>; null for Custom.</summary>
        internal static (DateTime From, DateTime To)? PeriodDates(int period)
        {
            var today = DateTime.Today;
            var month = new DateTime(today.Year, today.Month, 1);
            switch (period)
            {
                case 0: return (today, today);
                case 1: return (today.AddDays(-1), today.AddDays(-1));
                case 2: return (today.AddDays(-6), today);
                case 3: return (month, today);
                case 4: return (month.AddMonths(-1), month.AddDays(-1));
                default: return null;
            }
        }

        private void ApplyPeriod()
        {
            var dates = PeriodDates(Period.SelectedIndex);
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

        // ── showing ──────────────────────────────────────────────────────────
        internal async Task ShowTab()
        {
            Prepare();
            if (Tabs.Current == "stock" && _stock == null) await LoadStock();
            else if (Tabs.Current == "purchases" && _purchases == null) await LoadPurchases();
            else if (Missing) await LoadOwnerReport();
            else Render();
            if (_stale) await LoadSales();
        }

        /// <summary>Which page, table and chart types belong to the chosen tab.</summary>
        private void Prepare()
        {
            string tab = Tabs.Current;
            _dayPage.Visible = tab == "day";
            _reportPage.Visible = tab != "day";
            string key = TableKey;
            foreach (var pair in _tables) pair.Value.Parent.Visible = pair.Key == key;
            _sizeChart();
            if (_tables.TryGetValue(key, out var shown)) Fit(key, shown);

            var kinds = tab == "" ? new[] { ReportChartKind.Column, ReportChartKind.Line, ReportChartKind.Area }
                : tab == "method" ? new[] { ReportChartKind.Bar, ReportChartKind.Doughnut }
                : key == "profit" ? new[] { ReportChartKind.Column, ReportChartKind.Line } : new ReportChartKind[0];
            var variants = tab == "items" ? new[] { "Top by value", "Top by profit" }
                : tab == "profit" ? new[] { "Over time", "By staff" }
                : tab == "exceptions" ? ExceptionTypes.Select(c => c.Text).ToArray() : new string[0];
            _filling = true;
            _chartCard.Visible = !NoChart(tab);
            Variant.Width = tab == "exceptions" ? 170 : 120;
            Variant.Items.Clear();
            Variant.Items.AddRange(variants);
            if (variants.Length > 0) Variant.SelectedIndex = _variants[tab];
            Variant.Visible = variants.Length > 0;
            ChartType.Items.Clear();
            foreach (var kind in kinds) ChartType.Items.Add(kind);
            if (kinds.Length > 0) ChartType.SelectedItem = _kinds[tab];
            ChartType.Visible = _chartLabel.Visible = kinds.Length > 0;
            _filling = false;
        }

        private void Fill()
        {
            if (_sales != null)
            {
                FillTable("", _sales.Series.Select(b => new object[] { BucketName(b.Start, full: true), b.Bills, new Cents(b.NetCents) }));
                // under Card, the same money again by card company; the total counts it once
                FillTable("method", _sales.Methods.SelectMany(m => new[] { new object[] { MethodName(m.Method), m.Bills, new Cents(m.AmountCents) } }
                    .Concat(_sales.Cards.Where(_ => m.Method == "card")
                        .Select(c => new object[] { $"Card - {c.Company} (part of Card)", c.Bills, new Cents(c.AmountCents) }))));
                FillTable("staff", _sales.Staff.Select(s => new object[]
                {
                    s.Name, s.Bills, new Cents(s.GrossCents), new Cents(s.DiscountCents), new Cents(s.NetCents),
                    new Cents(s.AverageCents), new Cents(s.ReturnsCents)
                }));
                var top = TopShown();
                FillTable("items", top.Select(i => Row(new object[] { i.Name, i.Qty }, i.Profit)), top.Select(i => i.Profit).ToList());
                FillTable("profit", _sales.Series.Select(b => Row(new object[] { BucketName(b.Start, full: true) }, b.Profit)),
                    _sales.Series.Select(b => b.Profit).ToList());
                FillTable("profit-staff", _sales.Staff.Select(s => Row(new object[] { s.Name }, s.Profit)), _sales.Staff.Select(s => s.Profit).ToList());
            }
            if (_stock != null)
                FillTable("stock", _stock.Expiry.Select(m => new object[] { MonthName(m.Month), m.Batches, m.Qty, new Cents(m.CostCents) }));
            if (_purchases != null)
                FillTable("purchases", _purchases.Rows.Select(r => new object[]
                {
                    r.InvoiceDate, r.GrnId, r.Supplier, r.InvoiceNo, new Cents(r.GrossCents), new Cents(r.DiscountCents),
                    new Cents(r.VatCents), new Cents(r.NetCents)
                }));
            if (_profitLoss != null) FillProfitLoss();
            if (_exceptions != null) FillExceptions();
            Render();
        }

        private void FillProfitLoss()
        {
            var p = _profitLoss;
            var rows = new List<(string Line, long? Cents, bool Strong)>
            {
                ("Total sales", p.TotalSalesCents, false), ("Less: returns", p.ReturnsCents, false), ("Net sales", p.NetSalesCents, true),
                ("Cost of sales", p.CostCents, false), ("Less: cost of returns put back in stock", p.ReturnedCostCents, false),
                ("Gross profit", p.GrossProfitCents, true), ("Expenses", null, true)
            };
            rows.AddRange(p.Expenses.Select(e => ("      " + e.Reason, (long?)e.AmountCents, false)));
            rows.Add(("Total expenses", p.ExpensesCents, false));
            rows.Add((p.NetProfitCents < 0 ? "Net loss" : "Net profit", p.NetProfitCents, true));
            FillTable("pl", rows.Select(r => new object[] { r.Line, r.Cents == null ? null : (object)new Cents(r.Cents.Value) }));
            // found by name: the list may be sorted
            foreach (ListViewItem item in _tables["pl"].Items)
                if (rows.Any(r => r.Strong && r.Line == item.Text)) item.Font = Theme.Strong;
        }

        private void FillExceptions()
        {
            string type = ExceptionTypes[_variants["exceptions"]].Value;
            FillTable("exceptions", _exceptions.Rows.Where(r => type == "" || r.Type == type).Select(r => new object[]
            {
                r.Label, Fmt.Time(r.At), r.User, r.Reference, r.Details, r.AmountCents == null ? null : (object)new Cents(r.AmountCents.Value)
            }));
        }

        private List<ReportItem> TopShown() => _variants["items"] == 1 ? _sales.TopProfitItems : _sales.TopItems;

        /// <summary>The leading cells, then net or sales, cost, profit and margin.</summary>
        private static object[] Row(object[] first, ProfitFigures p)
            => first.Concat(new object[] { new Cents(p.SalesCents), new Cents(p.CostCents), new Cents(p.ProfitCents), Percent(p.MarginBps) }).ToArray();

        /// <summary>Basis points as a percentage, still an exact number; null when there is none.</summary>
        internal static object Percent(int? bps) => bps == null ? null : (object)(bps.Value / 100m);

        private static string Text(object value) => ReportExport.Text(value);

        /// <summary>Margins below this are marked (OQ-55).</summary>
        internal const int LowMarginBps = 1000;
        internal static readonly Color LowColour = Color.FromArgb(176, 98, 0), LossColour = Color.Firebrick;

        internal static Color MarginColour(int? bps, long profit, Color normal)
            => profit < 0 ? LossColour : bps < LowMarginBps ? LowColour : normal;

        private static void Fit(string tab, ListView table)
        {
            if (tab == "purchases") ColumnFit.Fit(table);
            else Theme.FitColumns(table);
        }

        private void FillTable(string tab, IEnumerable<object[]> rows, List<ProfitFigures> marks = null)
        {
            var table = _tables[tab];
            table.BeginUpdate();
            table.Items.Clear();
            foreach (var row in _rows[tab] = rows.ToList()) table.Add(null, row.Select(v => (object)ReportExport.Text(v)).ToArray());
            for (int i = 0; marks != null && i < marks.Count; i++)
                table.Items[i].ForeColor = MarginColour(marks[i].MarginBps, marks[i].ProfitCents, table.ForeColor);
            Theme.ApplySort(table);       // after the marks, which go by the loaded position
            table.EndUpdate();
            Fit(tab, table);
        }

        private void Render()
        {
            string tab = Tabs.Current;
            if (tab == "day") return;
            if (tab == "pl")
            {
                var p = _profitLoss;
                _note.Text = p == null ? "Loading profit and loss..."
                    : p.TotalSalesCents == 0 && p.ReturnsCents == 0 && p.ExpensesCents == 0 ? "No sales or expenses in this period."
                    : "Only the dates apply. Sales leave out cancelled bills.\nExpenses are the drawer's expense and petty cash entries.";
                return;
            }
            if (tab == "exceptions")
            {
                _note.Text = _exceptions == null ? "Loading exceptions..." : _tables["exceptions"].Items.Count == 0 ? "Nothing to report for this period."
                    : $"{_tables["exceptions"].Items.Count} to look at, newest first.\nDates, staff and type apply.";
                return;
            }
            if (tab == "stock") { RenderStock(); return; }
            if (tab == "purchases") { RenderPurchases(); return; }
            _note.Text = tab == "items" ? "Top 10. Net is after discounts and refunds; cancelled bills are left out.\nRed: loss. Amber: margin under 10%."
                : tab == "profit" ? "Sales here leave out cancelled bills and take off refunds.\nRed: loss. Amber: margin under 10%."
                : tab == "staff" ? "By the cashier of each bill. Includes cancelled bills; refunds are under Returns."
                : tab == "method" && ((Choice)Method.SelectedItem).Value != "" ? "Amount taken by this method. The tiles count whole bills that used it."
                : "Net sales include cancelled bills; refunds are under Returns.\nProfit leaves cancelled bills out.";
            if (_sales == null) return;
            const string none = "No sales in this period";

            if (tab == "")
                Chart.Draw(_kinds[tab], _sales.Series.Select(b => Point(BucketName(b.Start, full: false), b.NetCents,
                    $"{BucketName(b.Start, full: true)}: Rs {Money.Format(b.NetCents)} ({b.Bills} bills)")).ToList(), none);
            else if (tab == "method") RenderMethods(none);
            else if (tab == "profit" && TableKey == "profit")
                Chart.Draw(_kinds["profit"], _sales.Series.Select(b => Point(BucketName(b.Start, full: false), b.Profit.ProfitCents,
                    $"{BucketName(b.Start, full: true)}: profit Rs {Money.Format(b.Profit.ProfitCents)} on Rs {Money.Format(b.Profit.SalesCents)}")).ToList(), none);
            else if (tab == "profit")
                Chart.Draw(ReportChartKind.Bar, _sales.Staff.Take(7).Select(s => Point(s.Name, s.Profit.ProfitCents)).ToList(), none);
            else if (tab == "staff")
            {
                var points = _sales.Staff.Take(6).Select(s => Point(s.Name, s.NetCents)).ToList();
                if (_sales.Staff.Count > 6) points.Add(Point("Other", _sales.Staff.Skip(6).Sum(s => s.NetCents)));
                Chart.Draw(ReportChartKind.Bar, points, none);
            }
            else Chart.Draw(ReportChartKind.Bar, TopShown().Select(i => Point(i.Name, _variants["items"] == 1 ? i.Profit.ProfitCents : i.Profit.SalesCents,
                    $"{i.Name}: {i.Qty} sold, net Rs {Money.Format(i.Profit.SalesCents)}, profit Rs {Money.Format(i.Profit.ProfitCents)}")).ToList(), none);
        }

        private void RenderMethods(string none)
        {
            var kind = _kinds["method"];
            if (kind != ReportChartKind.Doughnut)
            {
                Chart.Draw(kind, _sales.Methods.Select(m => Point(MethodName(m.Method), m.AmountCents)).ToList(), none);
                return;
            }
            // a method keeps its colour whatever the filters; the rarer ones share "Other"
            var points = new List<ChartPoint>();
            var colours = new List<Color>();
            long other = 0;
            for (int i = 0; i < Methods.Length; i++)
            {
                var m = _sales.Methods.FirstOrDefault(x => x.Method == Methods[i]);
                if (m == null || m.AmountCents <= 0) continue;
                if (i >= ReportChart.Palette.Length) { other += m.AmountCents; continue; }
                points.Add(Point(MethodName(m.Method), m.AmountCents));
                colours.Add(ReportChart.Palette[i]);
            }
            if (other > 0) { points.Add(Point("Other", other)); colours.Add(ReportChart.OtherColour); }
            Chart.Draw(kind, points, none, colours);
        }

        private void RenderStock()
        {
            if (_stock == null)
            {
                _note.Text = "Loading stock...";
                Chart.Draw(ReportChartKind.Column, new List<ChartPoint>(), "Loading...");
                return;
            }
            var s = _stock;
            _note.Text = $"Stock now; filters do not apply. At cost Rs {Money.Format(s.CostCents)}, at selling price Rs {Money.Format(s.RetailCents)}, " +
                         $"expired Rs {Money.Format(s.ExpiredCostCents)}.\nUnits {s.PaidQty} paid, {s.FreeQty} free. Damaged, kept apart: {s.DamagedQty} units, Rs {Money.Format(s.DamagedCostCents)} at cost. " +
                         $"Low {s.LowCount}, out {s.OutCount}, expiring {s.ExpiringCount}, expired {s.ExpiredCount} items.";
            Chart.Draw(ReportChartKind.Column, s.Expiry.Select(m => Point(m.Month == "" ? "Expired" : ShortMonth(m.Month), m.CostCents,
                $"{MonthName(m.Month)}: Rs {Money.Format(m.CostCents)} at cost ({m.Batches} batches)")).ToList(), "No stock expiring in the next 12 months");
        }

        private void RenderPurchases()
        {
            var p = _purchases;
            _note.Text = p == null ? "Loading purchases..."
                : $"Goods received, by invoice date; only the dates apply.\nVAT in the period Rs {Money.Format(p.VatCents)}, net Rs {Money.Format(p.NetCents)}.";
            Chart.Draw(ReportChartKind.Bar, p == null ? new List<ChartPoint>() : p.Rows.GroupBy(r => r.Supplier)
                .Select(g => new { g.Key, Net = g.Sum(r => r.NetCents) }).OrderByDescending(x => x.Net).Take(7)
                .Select(x => Point(x.Key, x.Net)).ToList(), "No goods received in this period");
        }

        private static ChartPoint Point(string label, long cents, string tip = null)
            => new ChartPoint(label, cents, "Rs " + Money.Format(cents), tip);

        /// <summary>All headline figures use the largest size at which the longest one still fits its tile.</summary>
        private void FitFigures()
        {
            var figures = new[] { NetSales, BillCount, AverageBill, Discounts, Returns, GrossProfit, Margin };
            if (figures.Any(f => f == null || f.Width <= 0)) return;       // still being built
            var font = FigureFonts.FirstOrDefault(f => figures.All(x => Fits(TextRenderer.MeasureText(x.Text, f), x.ClientSize)))
                       ?? FigureFonts[FigureFonts.Length - 1];
            foreach (var figure in figures) figure.Font = font;
        }

        // a figure must fit its tile both ways: a short tile on a small screen cuts the bottom of the digits off
        private static bool Fits(Size needed, Size room) => needed.Width <= room.Width && needed.Height <= room.Height;

        // ── export ───────────────────────────────────────────────────────────
        /// <summary>The tab on the screen, with the filters its figures were loaded for.</summary>
        internal void Export(string type = "xlsx")
        {
            string tab = Tabs.Current;
            string name = tab == "" ? "sales" : tab == "day" ? "daily-summary" : TableKey;
            if (tab == "purchases" && _purchases == null) return;
            if ((tab == "pl" && _profitLoss == null) || (tab == "exceptions" && _exceptions == null)) return;
            if (tab == "pl") name = "profit-loss";
            string range = tab == "stock" ? _stockDay : tab == "purchases" ? $"{_purchases.From}_{_purchases.To}" : tab == "day" ? (string)_daily?["date"] : _salesRange;
            if (range == null || _shop == null) return;              // nothing loaded yet
            string path = PickFile($"{name}-{range}.{type}");
            if (path == null) return;
            if (ReportExport.Save(Document(TableKey), path)) Say("Saved " + path);
        }

        private ReportDocument Document(string tab)
        {
            string title = tab == "method" ? "PAYMENT METHOD REPORT" : tab == "staff" ? "STAFF SALES REPORT" : tab == "items" ? "TOP ITEMS REPORT"
                : tab == "profit" ? "PROFIT REPORT" : tab == "profit-staff" ? "STAFF PROFIT REPORT"
                : tab == "stock" ? "STOCK EXPIRY REPORT" : tab == "purchases" ? "PURCHASE REPORT" : tab == "day" ? "DAILY SUMMARY REPORT"
                : tab == "pl" ? "PROFIT AND LOSS STATEMENT" : tab == "exceptions" ? "EXCEPTION REPORT" : "SALES REPORT";
            var doc = new ReportDocument
            {
                Title = title, Sheet = CultureInfo.InvariantCulture.TextInfo.ToTitleCase(title.ToLowerInvariant()), Shop = _shop
            };
            if (tab == "day")
            {
                string date = (string)_daily["date"];
                doc.Period = ReportExport.Dates(date, date);
                doc.Filters = "All bills of the day; the filters do not apply";
                doc.Columns = new[] { "Figure", "Value" };
                doc.Right = new[] { false, true };
                Cents Rs(JToken of, string key) => new Cents((long)of[key]);
                doc.Rows.Add(new object[] { "Bills", (int)_daily["bills_count"] });
                doc.Rows.Add(new object[] { "Gross, Rs", Rs(_daily, "gross_cents") });
                doc.Rows.Add(new object[] { "Discount, Rs", Rs(_daily, "discount_cents") });
                doc.Rows.Add(new object[] { "Net, Rs", Rs(_daily, "net_cents") });
                doc.Rows.Add(new object[] { "Returns, Rs", Rs(_daily, "returns_cents") });
                foreach (var m in _daily["by_payment_method"])
                    doc.Rows.Add(new object[] { $"Paid by {MethodName((string)m["method"])}, Rs", Rs(m, "amount_cents") });
                return doc;
            }

            var columns = _tables[tab].Columns.Cast<ColumnHeader>().ToArray();
            doc.Columns = columns.Select(c => c.Text).ToArray();
            doc.Right = columns.Select(c => c.TextAlign == HorizontalAlignment.Right).ToArray();
            doc.Rows = _rows.TryGetValue(tab, out var rows) ? rows : new List<object[]>();
            if (tab == "stock")
            {
                doc.Period = "AS AT " + ReportExport.Day(_stockDay);
                doc.Filters = "Stock now; the filters do not apply";
                doc.Summary.AddRange(new (string, object)[]
                {
                    ("Sellable stock at cost, Rs", new Cents(_stock.CostCents)), ("Sellable stock at selling price, Rs", new Cents(_stock.RetailCents)),
                    ("Expired stock at cost, Rs", new Cents(_stock.ExpiredCostCents)), ("Paid units in stock", _stock.PaidQty),
                    ("Free units in stock", _stock.FreeQty), ("Damaged units", _stock.DamagedQty),
                    ("Damaged stock at cost, Rs", new Cents(_stock.DamagedCostCents))
                });
            }
            else if (tab == "purchases")
            {
                doc.Period = ReportExport.Dates(_purchases.From, _purchases.To);
                doc.Filters = "Goods received by invoice date; the other filters do not apply";
                doc.Summary.Add(("VAT in the period, Rs", new Cents(_purchases.VatCents)));
            }
            else if (tab == "pl")
            {
                doc.Period = ReportExport.Dates(_profitLoss.From, _profitLoss.To);
                doc.Filters = "All sales of these dates; the other filters do not apply";
            }
            else if (tab == "exceptions")
            {
                doc.Period = ReportExport.Dates(_exceptions.From, _exceptions.To);
                doc.Filters = $"Staff: {Staff.SelectedItem}  |  Type: {ExceptionTypes[_variants["exceptions"]]}";
            }
            else
            {
                doc.Period = ReportExport.Dates(_sales.From, _sales.To);
                doc.Filters = _salesFilters;
                var f = _sales.Totals;
                doc.Summary.AddRange(new (string, object)[]
                {
                    ("Net sales, Rs", new Cents(f.NetCents)), ("Bills", f.Bills), ("Average bill, Rs", new Cents(f.AverageCents)),
                    ("Discounts, Rs", new Cents(f.DiscountCents)), ("Returns, Rs", new Cents(f.ReturnsCents)),
                    ("Sales for profit, Rs", new Cents(f.Profit.SalesCents)), ("Cost, Rs", new Cents(f.Profit.CostCents)),
                    ("Gross profit, Rs", new Cents(f.Profit.ProfitCents)), ("Margin %", Percent(f.Profit.MarginBps))
                });
            }
            doc.Totals = Totals(tab, doc.Rows);
            // the statement and the exception list have no chart; the one hidden behind them is of another tab
            if (IncludeChart && !NoChart(tab)) { doc.Chart = Chart.Png(); doc.ChartCaption = "Chart"; }
            return doc;
        }

        private object[] Totals(string tab, List<object[]> rows)
        {
            if (rows.Count == 0) return null;
            Cents Sum(int column) => new Cents(rows.Sum(r => ((Cents)r[column]).Value));
            var t = _sales?.Totals;
            switch (tab)
            {
                case "pl": case "exceptions": return null;      // a statement and a list have no totals row
                case "": return new object[] { "Total", t.Bills, new Cents(t.NetCents) };
                case "purchases": return new object[] { "Total", null, null, null, Sum(4), Sum(5), Sum(6), Sum(7) };
                // a split payment is one bill under two methods, so the bills do not add up
                case "method": return new object[] { "Total", null, new Cents(_sales.Methods.Sum(m => m.AmountCents)) };
                case "staff":
                    return new object[] { "Total", t.Bills, new Cents(t.GrossCents), new Cents(t.DiscountCents), new Cents(t.NetCents),
                                          new Cents(t.AverageCents), new Cents(t.ReturnsCents) };
                case "items":
                {
                    Cents net = Sum(2), cost = Sum(3), profit = Sum(4);
                    return new object[] { "Total of those listed", rows.Sum(r => (long)r[1]), net, cost, profit,
                                          Percent(Bps(net.Value, profit.Value)) };
                }
                case "profit": case "profit-staff": return Row(new object[] { "Total" }, t.Profit);
                default: return new object[] { "Total of those listed", rows.Sum(r => (int)r[1]), rows.Sum(r => (long)r[2]), Sum(3) };
            }
        }

        /// <summary>The margin of a total of listed rows, rounded as the service does.</summary>
        private static int? Bps(long sales, long profit)
            => sales <= 0 ? (int?)null : (int)Math.Round((decimal)profit * 10000 / sales, 0, MidpointRounding.AwayFromZero);

        // ── backup and cancellation ──────────────────────────────────────────
        internal async Task BackUp()
        {
            Say("Backing up...");
            var r = await Api.Post<JObject>("backup/run", new { });
            string warning = (string)r["warning"];
            if ((string)r["state"] == "ok") Ui.Info(((bool?)r["uploaded"] == true ? "Backup saved and uploaded." : "Backup saved on the main PC (no upload configured).")
                                                    + (string.IsNullOrEmpty(warning) ? "" : "\n\nWarning: " + warning));
            else Ui.Error("Backup failed: " + r["error"]);
            await LoadDay();
        }

        internal async Task CancelBill()
        {
            if (BillNo.Text.Trim() == "") return;
            var bill = await BillActions.ByInvoice(Api, BillNo.Text);
            if (!await BillActions.Cancel(Api, bill)) return;
            BillNo.Clear();
            _stock = null;
            await LoadData();
        }

        // ── helpers ──────────────────────────────────────────────────────────
        internal static ComboBox Combo(object[] items, int selected)
        {
            var combo = Make.Combo(100);
            combo.Font = Theme.Body;
            combo.Anchor = AnchorStyles.Left | AnchorStyles.Right;
            combo.Margin = new Padding(0, 2, 6, 0);
            combo.Items.AddRange(items);
            combo.SelectedIndex = selected;
            return combo;
        }

        internal static ComboBox SaleTypes()
            => Combo(new object[] { new Choice("", "All"), new Choice("retail", "Retail"), new Choice("wholesale", "Wholesale") }, 0);

        internal static DateTimePicker Picker() => new DateTimePicker
        {
            Format = DateTimePickerFormat.Custom, CustomFormat = "yyyy-MM-dd", Font = Theme.Body,
            Anchor = AnchorStyles.Left | AnchorStyles.Right, Margin = new Padding(0, 2, 6, 0)
        };

        internal static string Iso(DateTime d) => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

        private string BucketName(string start, bool full)
        {
            var d = DateTime.ParseExact(start, "yyyy-MM-dd", CultureInfo.InvariantCulture);
            string As(string format) => d.ToString(format, CultureInfo.InvariantCulture);
            if (_sales.Group == "month") return As(full ? "MMMM yyyy" : "MMM yy");
            if (_sales.Group == "week") return full ? "Week from " + As("d MMM yyyy") : As("d MMM");
            return As(full ? "ddd d MMM yyyy" : "d MMM");
        }

        private static DateTime Month(string month) => DateTime.ParseExact(month, "yyyy-MM", CultureInfo.InvariantCulture);
        private static string MonthName(string month) => month == "" ? "Already expired" : Month(month).ToString("MMMM yyyy", CultureInfo.InvariantCulture);
        private static string ShortMonth(string month) => Month(month).ToString("MMM \\'yy", CultureInfo.InvariantCulture);

        internal static string MethodName(string method)
            => method == "lankaQR" ? "LankaQR" : method == "credit" ? "Pay later" : char.ToUpperInvariant(method[0]) + method.Substring(1);

        internal static readonly Font[] FigureFonts = new[] { 18f, 16f, 15f, 14f, 13f, 12f, 11f, 10f }.Select(s => Theme.Px("Segoe UI Semibold", s)).ToArray();
    }
}
