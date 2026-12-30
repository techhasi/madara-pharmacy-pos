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

        public DashboardView(Api api) : base(api)
        {
            var page = new TableLayoutPanel { Dock = DockStyle.Top, Height = 554, ColumnCount = 12, RowCount = 4 };
            for (int i = 0; i < 12; i++) page.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f / 12));
            foreach (var height in new[] { 50, 104, 190, 210 }) page.RowStyles.Add(new RowStyle(SizeType.Absolute, height));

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

            (Label Value, Label Note) Tile(int column, string caption, Action open)
            {
                var value = new Label { Text = "-", Dock = DockStyle.Fill, Font = Theme.Figure, TextAlign = ContentAlignment.MiddleLeft, AutoEllipsis = true };
                var note = new Label { Dock = DockStyle.Bottom, Height = 20, Font = Theme.Small, ForeColor = Theme.Muted, AutoEllipsis = true };
                var title = new Label { Text = caption, Dock = DockStyle.Top, Height = 20, ForeColor = Theme.Muted };
                var card = new CardPanel { Dock = DockStyle.Fill, Margin = new Padding(0, 0, 10, 10), Cursor = Cursors.Hand };
                card.Controls.Add(value);
                card.Controls.Add(title);
                card.Controls.Add(note);
                foreach (Control c in new Control[] { card, value, note, title }) c.Click += (s, e) => open();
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
            Low.ItemActivate += (s, e) => Go("Items", "low");
            Expiring.ItemActivate += (s, e) => Go("Expiring");
            Latest.ItemActivate += (s, e) => Go("Bills");

            var scroll = new Panel { Dock = DockStyle.Fill, AutoScroll = true };
            scroll.Controls.Add(page);
            Controls.Add(scroll);
        }

        public override void Activated() => Run(LoadData);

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
            foreach (var x in d.Expiry) Expiring.Add(x, x.Name, x.ExpiryDate, x.Qty).ForeColor = Fmt.ExpiryColor(x.ExpiryDate);
            Latest.Items.Clear();
            foreach (var b in latest.Bills.Take(8)) Latest.Add(b, b.BillNo, Money.Format(b.NetCents), b.Status);

            if (d.BackupState == "failed") Say("The last backup failed. Open Reports.");
        }
    }
}
