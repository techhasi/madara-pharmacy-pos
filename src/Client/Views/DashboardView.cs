using System;
using System.Drawing;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;
using Madara.Shared;

namespace Madara.Client.Views
{
    /// <summary>The owner's day at a glance. Everything on it opens the screen that deals with it.</summary>
    public class DashboardView : View
    {
        public override string Title => "Dashboard";

        internal readonly Label Sales, SalesNote, Bills, BillsNote, Stock, StockNote, Expiry, ExpiryNote;
        internal readonly BarChart Week, Methods, Top;
        internal readonly ListView Low, Expiring, Latest;
        internal readonly ListView Idle;
        internal readonly Label IdleNote, TargetMonth, TargetToday;
        private NonMovingSummary _idle;

        public DashboardView(Api api) : base(api)
        {
            // a tile is three fixed rows sized from its fonts, so the figure can never sit on the note under it
            // (measured as drawn too: the text renderer can need more than the font says it does)
            int LineHeight(Font font) => Math.Max(font.Height, TextRenderer.MeasureText("0,g", font).Height);
            int caption = LineHeight(Theme.Body) + 4, figure = LineHeight(Theme.Figure) + 6, under = LineHeight(Theme.Small) * 2 + 4;
            // the chart row holds a title and all eight payment methods; the last row is used only in a narrow window
            int[] heights = { 50, caption + figure + under + 28, 248, 210, 0, 420 };     // the last holds ten items without scrolling
            var page = new TableLayoutPanel { Dock = DockStyle.Top, Height = heights.Sum(), ColumnCount = 12, RowCount = 6 };
            for (int i = 0; i < 12; i++) page.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f / 12));
            foreach (var height in heights) page.RowStyles.Add(new RowStyle(SizeType.Absolute, height));

            var quick = Make.Row(DockStyle.Fill,
                Make.Button("Take payment", () => Go("Cashier"), Theme.Accent),
                Make.Button("Receive goods", () => Go("Goods received")),
                Make.Button("Find an item", () => Go("Items")),
                Make.Button("Day report", () => Go("Reports")),
                Make.Button("Refresh", () => Run(LoadData)));
            quick.Padding = new Padding(0);
            quick.WrapContents = false;
            page.Controls.Add(quick, 0, 0);
            page.SetColumnSpan(quick, 12);

            (Label Value, Label Note) Tile(int column, string name, Action open)
            {
                Label Part(Font font, Color colour, ContentAlignment align) => new Label
                { Dock = DockStyle.Fill, Margin = new Padding(0), Font = font, ForeColor = colour, TextAlign = align, AutoEllipsis = true };
                var title = Part(Theme.Body, Theme.Muted, ContentAlignment.MiddleLeft);
                title.Text = name;
                var value = Part(Theme.Figure, Theme.Ink, ContentAlignment.MiddleLeft);
                value.Text = "-";
                value.AutoEllipsis = false;
                var note = Part(Theme.Small, Theme.Muted, ContentAlignment.TopLeft);
                var rows = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3, Margin = new Padding(0) };
                rows.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
                foreach (int height in new[] { caption, figure, under }) rows.RowStyles.Add(new RowStyle(SizeType.Absolute, height));
                rows.Controls.Add(title, 0, 0);
                rows.Controls.Add(value, 0, 1);
                rows.Controls.Add(note, 0, 2);
                // a large sum in a narrow tile steps down in size instead of being cut off
                Theme.Fit(value, Theme.Figure, Theme.Px("Segoe UI Semibold", 20f), Theme.Px("Segoe UI Semibold", 16f), Theme.Heading);
                var card = new CardPanel { Dock = DockStyle.Fill, Margin = new Padding(0, 0, 10, 10), Padding = new Padding(12, 8, 8, 8), Cursor = Cursors.Hand };
                card.Controls.Add(rows);
                foreach (Control c in new Control[] { card, rows, title, value, note }) c.Click += (s, e) => open();
                page.Controls.Add(card, column, 1);
                page.SetColumnSpan(card, 3);
                return (value, note);
            }
            (Sales, SalesNote) = Tile(0, "Sales today, Rs", () => Go("Reports"));
            (Bills, BillsNote) = Tile(3, "Bills today", () => Go("Bills"));
            (Stock, StockNote) = Tile(6, "Low stock items", () => Go("Items", "low"));
            (Expiry, ExpiryNote) = Tile(9, "Expired items on shelf", () => Go("Items", "expired"));

            T Card<T>(int column, int row, int span, string title, T content) where T : Control
            {
                var card = new CardPanel { Dock = DockStyle.Fill, Margin = new Padding(0, 0, 10, 10) };
                content.Dock = DockStyle.Fill;
                card.Controls.Add(content);
                card.Controls.Add(new Label { Text = title, Dock = DockStyle.Top, Height = 26, Font = Theme.Strong });
                page.Controls.Add(card, column, row);
                page.SetColumnSpan(card, span);
                return content;
            }
            Week = Card(0, 2, 6, "Sales, last 7 days (Rs)", new BarChart { Empty = "No sales in the last 7 days" });
            Methods = Card(6, 2, 3, "Paid today by", new BarChart { Horizontal = true, Empty = "No payments today" });
            Top = Card(9, 2, 3, "Top sellers, 30 days", new BarChart { Horizontal = true, Empty = "No sales yet" });
            Low = Card(0, 3, 4, "Running low", Make.Grid("Item:150", "Left:50:r", "Minimum:80:r"));
            Expiring = Card(4, 3, 4, "Expired and expiring", Make.Grid("Item:120", "Expiry:108", "Qty:52:r"));
            Latest = Card(8, 3, 4, "Latest bills today", Make.Grid("Bill:90", "Rs:75:r", "Status:80"));
            // the second row of lists: what is not selling, and the month against its target
            var idle = new Panel { Padding = new Padding(0) };
            Idle = Make.Grid("Item:220", "Stock:60:r", "Cost Rs:90:r", "Last sold:100");
            IdleNote = new Label { Dock = DockStyle.Bottom, Height = 36, ForeColor = Theme.Muted };
            var all = new LinkLabel { Text = "Show the full list", Dock = DockStyle.Right, AutoSize = true, LinkColor = Theme.AccentDark };
            all.LinkClicked += (s, e) => Run(ShowNonMoving);
            var foot = new Panel { Dock = DockStyle.Bottom, Height = 36 };
            IdleNote.Dock = DockStyle.Fill;
            foot.Controls.Add(IdleNote);
            foot.Controls.Add(all);
            idle.Controls.Add(Idle);
            idle.Controls.Add(foot);
            Idle.Dock = DockStyle.Fill;
            Card(0, 5, 7, "Non-moving items", idle);
            Idle.ItemActivate += (s, e) => Run(ShowNonMoving);

            var targets = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, WrapContents = false };
            Label Line() => new Label { AutoSize = true, Margin = new Padding(0, 8, 0, 0) };
            TargetMonth = Line();
            TargetToday = Line();
            targets.Controls.Add(TargetMonth);
            targets.Controls.Add(TargetToday);
            targets.SizeChanged += (s, e) => TargetMonth.MaximumSize = TargetToday.MaximumSize = new Size(Math.Max(100, targets.Width - 4), 0);
            Card(7, 5, 5, "Sales target (less returns)", targets);
            targets.Click += (s, e) => Go("Targets");
            TargetMonth.Click += (s, e) => Go("Targets");
            TargetToday.Click += (s, e) => Go("Targets");
            ColumnFit.Keep(Idle, 0, 200, "Last sold", "Stock");

            Low.ItemActivate += (s, e) => Go("Items", "low");
            Expiring.ItemActivate += (s, e) => Go("Expiring");
            Latest.ItemActivate += (s, e) => Go("Bills");

            ColumnFit.Keep(Low, 0, 180, "Minimum");
            ColumnFit.Keep(Expiring, 0, 180);
            ColumnFit.Keep(Latest, 0, 90, "Status");
            Theme.StockList(Low);
            Theme.StockList(Expiring);

            var scroll = new Panel { Dock = DockStyle.Fill, AutoScroll = true };
            // a third of a narrow window cannot hold a bill number, amount and status: the lists get more room each
            bool narrow = false;
            void At(Control content, int column, int row, int span)
            {
                page.SetCellPosition(content.Parent, new TableLayoutPanelCellPosition(column, row));
                page.SetColumnSpan(content.Parent, span);
            }
            scroll.SizeChanged += (s, e) =>
            {
                if (narrow == scroll.Width < 1200) return;
                narrow = !narrow;
                page.SuspendLayout();
                if (narrow) { At(Latest, 0, 3, 6); At(Low, 6, 3, 6); At(Expiring, 0, 4, 12); }
                else { At(Low, 0, 3, 4); At(Expiring, 4, 3, 4); At(Latest, 8, 3, 4); }
                page.RowStyles[4].Height = narrow ? heights[3] : 0;
                page.Height = heights.Sum() + (narrow ? heights[3] : 0);
                page.ResumeLayout();
            };
            scroll.Controls.Add(page);
            Controls.Add(scroll);
        }

        public override void Activated() => Run(LoadData);

        internal async Task ShowNonMoving()
        {
            _idle = await Api.Get<NonMovingSummary>("reports/non-moving");
            using (var form = new NonMovingForm(_idle)) NonMovingForm.Open(form);
        }

        internal async Task LoadData()
        {
            var d = await Api.Get<DashboardDto>("reports/dashboard");
            var latest = await Api.Get<BillListResponse>("bills");

            Sales.Text = Money.Format(d.NetTodayCents);
            SalesNote.Text = $"Yesterday {Money.Format(d.NetYesterdayCents)}" + (d.ReturnsTodayCents > 0 ? $"  -  returns {Money.Format(d.ReturnsTodayCents)}" : "");
            Bills.Text = d.BillsToday.ToString();
            BillsNote.Text = $"{d.ToDispense} to dispense  -  {d.OpenSlips} unpaid slips";
            Stock.Text = d.LowCount.ToString();
            StockNote.Text = $"{d.OutCount} out of stock";
            Expiry.Text = d.ExpiredCount.ToString();
            ExpiryNote.Text = $"{d.ExpiringCount} more expiring soon";
            Expiry.ForeColor = d.ExpiredCount > 0 ? Theme.Danger : Theme.Ink;

            Week.Points = d.Week.Select(day =>
            {
                var date = DateTime.ParseExact(day.Date, "yyyy-MM-dd", CultureInfo.InvariantCulture);
                return new ChartPoint(date.ToString("ddd d", CultureInfo.InvariantCulture), day.NetCents,
                    Money.Format(day.NetCents), $"{day.Date}: Rs {Money.Format(day.NetCents)}, {day.Bills} bill(s)");
            }).ToList();
            Methods.Points = d.Methods.Select(m => new ChartPoint(m.Name, m.Value, Money.Format(m.Value))).ToList();
            Top.Points = d.TopItems.Select(i => new ChartPoint(i.Name, i.Value, i.Value.ToString(), $"{i.Name}: {i.Value} unit(s) sold")).ToList();

            Low.Items.Clear();
            foreach (var a in d.StockAlerts) Low.Add(a, a.Name, a.OnHand, a.MinStock);
            Expiring.Items.Clear();
            foreach (var x in d.Expiry) Expiring.Add(x, x.Name, x.ExpiryDate, x.Qty).BackColor = Fmt.ExpiryTint(x.ExpiryDate);
            Latest.Items.Clear();
            foreach (var b in latest.Bills.Take(8)) Latest.Add(b, b.BillNo, Money.Format(b.NetCents), b.Status);
            foreach (var list in new[] { Low, Expiring, Latest }) { Theme.ApplySort(list); ColumnFit.Fit(list); }

            Idle.Items.Clear();
            foreach (var i in d.NonMoving.Items) Idle.Add(i, i.Name, i.Qty, Money.Format(i.ValueCents), i.LastSold ?? "never");
            Theme.ApplySort(Idle);
            ColumnFit.Fit(Idle);
            IdleNote.Text = d.NonMoving.Count == 0 ? $"Every item in stock has sold in the last {d.NonMoving.Days} days."
                : $"{d.NonMoving.Count} item(s) not sold in {d.NonMoving.Days} days, Rs {Money.Format(d.NonMoving.ValueCents)} at cost";
            var t = d.Targets;
            string Against(long net, long target) => target == 0 ? $"Rs {Money.Format(net)} (no target set)"
                : $"Rs {Money.Format(net)} of Rs {Money.Format(target)} ({TargetsView.Percent(net, target)})";
            TargetMonth.Text = "This month: " + Against(t.MonthNetCents, t.MonthTargetCents);
            TargetToday.Text = "Today: " + Against(t.TodayNetCents, t.TodayTargetCents);

            if (d.BackupStale) Say("No backup for 2 days or more. Open Reports and press Back up now.");
            else if (d.BackupState == "failed") Say("The last backup failed. Open Reports.");
        }
    }
}
