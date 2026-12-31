using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using Madara.Client;
using Madara.Client.Views;
using Xunit;

namespace Madara.Tests
{
    public sealed partial class UiTests
    {
        [Fact]
        public void A_count_is_started_counted_reviewed_and_posted_on_its_screen() => Sta(async () =>
        {
            var x = _t.Stock(qty: 10, barcode: "4790001");
            _t.Stock(qty: 4);
            var view = new StockCountView(await SignIn("owner", "O1"));
            var f = Host(view);
            await view.LoadData();
            Assert.Contains("No stock count yet", view.Empty.Text);
            Shot(f, "count-1-empty");

            Answer(("name", "December count"), ("scope", "Everything"));
            await view.NewCount();
            Assert.Equal(2, view.Batches.Items.Count);
            Assert.DoesNotContain(view.Batches.Columns.Cast<ColumnHeader>(), c => c.Text == "Expected");
            Assert.False(view.PostButton.Enabled);      // nothing is posted before it is looked at

            view.Search.Text = "4790001";
            await view.Find();
            Assert.Single(view.Batches.Items);
            view.Counted.Text = "8";
            await view.Save();
            Assert.Equal("8", view.Batches.Items.Cast<ListViewItem>().Single(i => i.SubItems[1].Text == "IT1").SubItems[5].Text);
            Shot(f, "count-2-counting");

            Answer(("note", "Zinc syrup Z9"), ("qty", "3"));
            await view.AddNote();
            await view.ToggleReview();
            var row = view.Differences.Items.Cast<ListViewItem>().Single(i => i.Text == "Medicine 1");
            Assert.Equal("10", row.SubItems[3].Text);
            Assert.Equal("-2", row.SubItems[5].Text);
            Assert.Contains("1 not counted", view.Summary.Text);
            Shot(f, "count-3-review");

            await view.Post();
            Assert.Empty(_errors);
            Assert.Equal(8, _t.Remaining(x));
            Assert.Contains(_infos, m => m.Contains("not in the system"));
            var posted = view.Differences.Items.Cast<ListViewItem>().Single(i => i.Text == "Medicine 1");
            Assert.Equal("Posted", posted.SubItems[7].Text);
            Assert.False(view.PostButton.Visible);
            f.ClientSize = new Size(784, 525);
            Shot(f, "count-4-posted-small");
        });

        [Fact]
        public void A_counter_without_stock_rights_counts_but_cannot_review_or_post() => Sta(async () =>
        {
            var x = _t.Stock(qty: 10);
            var api = await SignIn("preparer", "P1");
            var view = new StockCountView(api);
            var f = Host(view);
            await view.LoadData();
            Answer(("name", "Shelf count"), ("scope", "Everything"));
            await view.NewCount();
            Assert.False(view.ReviewButton.Visible);
            Assert.False(view.PostButton.Visible);
            Assert.False(view.CancelButton.Visible);
            view.Batches.Items[0].Selected = true;
            view.Counted.Text = "abc";
            await view.Save();
            Assert.Equal("Enter the counted quantity.", _errors.Single());
            _errors.Clear();
            view.Batches.Items[0].Selected = true;
            view.Counted.Text = "7";
            await view.Save();
            Assert.Empty(_errors);
            Assert.Equal(7, _t.Count("SELECT counted_qty FROM stock_count_lines"));
            Assert.Equal(10, _t.Remaining(x));
            Assert.Contains(MainForm.ViewsFor(api), v => v.Title == "Stock count");
            HasKey(view, "New count", "Ctrl+N");
            HasKey(view, "Save count", "Enter");
            HasKey(view, "Not in the system", "F7");
            Shot(f, "count-5-preparer");
        });

        [Fact]
        public void Batches_held_by_a_slip_are_listed_after_posting() => Sta(async () =>
        {
            var x = _t.Stock(qty: 10);
            _t.Login("assistant", "S1").Ok("slips", new { lines = new[] { TestService.Line(x, 2) } });
            var view = new StockCountView(await SignIn("owner", "O1"));
            var f = Host(view);
            await view.LoadData();
            Answer(("name", "Count"), ("scope", "Everything"));
            await view.NewCount();
            view.Batches.Items[0].Selected = true;
            view.Counted.Text = "9";
            await view.Save();
            await view.ToggleReview();
            Assert.Equal("Held by a slip", view.Differences.Items[0].SubItems[7].Text);
            Shot(f, "count-6-held");
            await view.Post();
            Assert.Empty(_errors);
            Assert.Contains(_infos, m => m.Contains("held by unpaid slips"));
            Assert.Equal(10, _t.Remaining(x));
        });
    }
}
