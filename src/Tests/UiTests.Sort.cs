using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using System.Windows.Forms;
using Madara.Client;
using Madara.Client.Views;
using Xunit;

namespace Madara.Tests
{
    [Collection(UiTests.Screens)]
    public class GridSortTests
    {
        [Fact]
        public void A_header_click_goes_up_then_down_then_back()
        {
            var up = GridSort.Next(-1, 0, 3);
            Assert.Equal((3, 1), up);
            var down = GridSort.Next(up.Column, up.Direction, 3);
            Assert.Equal((3, -1), down);
            Assert.Equal((-1, 0), GridSort.Next(down.Column, down.Direction, 3));
            Assert.Equal((1, 1), GridSort.Next(3, -1, 1));     // another column starts upwards
        }

        private static string[] Sorted(int direction, params string[] cells)
            => GridSort.Order(cells, direction).Select(i => cells[i]).ToArray();

        [Fact]
        public void Figures_dates_and_bands_sort_by_value_with_blanks_last()
        {
            Assert.Equal(new[] { "5", "9", "37" }, Sorted(1, "5", "37", "9"));
            Assert.Equal(new[] { "-2", "+1", "10" }, Sorted(1, "10", "-2", "+1"));
            Assert.Equal(new[] { "999.99", "1,000.00", "12,000.50", "" }, Sorted(1, "1,000.00", "", "12,000.50", "999.99"));
            Assert.Equal(new[] { "12,000.50", "999.99", "", "-" }, Sorted(-1, "", "999.99", "-", "12,000.50"));
            Assert.Equal(new[] { "2026-12-01", "2027-01-15", "never" }, Sorted(1, "never", "2027-01-15", "2026-12-01"));
            Assert.Equal(new[] { "Already expired", "December 2026", "January 2027" }, Sorted(1, "January 2027", "Already expired", "December 2026"));
            Assert.Equal(new[] { "31-60 days", "91-180 days" }, Sorted(1, "91-180 days", "31-60 days"));
            Assert.Equal(new[] { "T1-9", "T1-10", "t2-1" }, Sorted(1, "t2-1", "T1-10", "T1-9"));
        }
    }

    public sealed partial class UiTests
    {
        private static void ClickHeader(ListView list, int column)
            => typeof(ListView).GetMethod("OnColumnClick", BindingFlags.Instance | BindingFlags.NonPublic)
                .Invoke(list, new object[] { new ColumnClickEventArgs(column) });

        private static string[] Column(ListView list, int column)
            => list.Items.Cast<ListViewItem>().Select(r => r.SubItems[column].Text).ToArray();

        [Fact]
        public void Expiry_list_sorts_by_days_and_back_and_keeps_the_sort_on_reload() => Sta(async () =>
        {
            // loaded nearest first by date; 5, 37 and 9 are out of order as text
            foreach (int days in new[] { 37, 5, 150, 9 }) _t.Stock(expiryDays: days);
            var view = new ExpiryView(await SignIn("owner", "O1"));
            var f = Host(view);
            await view.LoadData();
            var list = view.Batches;
            var loaded = Column(list, 3);
            Assert.Equal(new[] { "5", "9", "37", "150" }, loaded);

            ClickHeader(list, 0);       // by another column first, so ascending days is a real change
            ClickHeader(list, 3);
            Assert.Equal(new[] { "5", "9", "37", "150" }, Column(list, 3));
            ClickHeader(list, 3);
            Assert.Equal(new[] { "150", "37", "9", "5" }, Column(list, 3));
            Shot(f, "grid-expiring-sorted");
            list.Items[1].Selected = true;
            await view.LoadData();      // a refresh keeps the chosen order
            Assert.Equal(new[] { "150", "37", "9", "5" }, Column(list, 3));
            ClickHeader(list, 3);
            Assert.Equal(loaded, Column(list, 3));
            Assert.Equal(Theme.TintRed, list.Items[0].BackColor);
        });

        [Fact]
        public void Grid_screens_for_the_record() => Sta(async () =>
        {
            foreach (int days in new[] { -2, 3, 20, 45, 80, 150, 300 }) _t.Stock(expiryDays: days);
            var api = await SignIn("owner", "O1");
            var expiry = new ExpiryView(api);
            var f = Host(expiry);
            await expiry.LoadData();
            Shot(f, "grid-expiring");
            var items = new ItemsView(api);
            var f2 = Host(items);
            await items.LoadData();
            Shot(f2, "grid-items");
        });
    }
}
