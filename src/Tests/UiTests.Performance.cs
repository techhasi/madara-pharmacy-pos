using System.Diagnostics;
using System.Linq;
using System.Windows.Forms;
using Madara.Client;
using Madara.Client.Views;
using Xunit;

namespace Madara.Tests
{
    public sealed partial class UiTests
    {
        // QP-7: 8,000 batches took 9 s to appear when added to the grid one repaint at a time, about 2 s in one
        [Fact]
        public void Expiry_screen_shows_8000_batches_within_6s() => Sta(async () =>
        {
            _t.Sql(@"INSERT INTO items(code,name,unit_name,pack_size) VALUES('E1','Expiring item','tablet',10);
                     WITH RECURSIVE n(i) AS (SELECT 1 UNION ALL SELECT i+1 FROM n WHERE i<8000)
                     INSERT INTO batches(item_id,batch_no,expiry_date,received_qty,remaining_qty,cost_cents)
                     SELECT (SELECT id FROM items WHERE code='E1'), 'X'||i, date('now','localtime',(i%300-20)||' days'), 5, 5, 100 FROM n;");
            var view = new ExpiryView(await SignIn("owner", "O1"));
            using (var form = Host(view))
            {
                view.Days.Text = "365";
                // the median of three, so that one slow moment on a busy PC does not fail it
                var times = new long[3];
                for (int i = 0; i < times.Length; i++)
                {
                    var watch = Stopwatch.StartNew();
                    await view.LoadData();
                    Application.DoEvents();
                    times[i] = watch.ElapsedMilliseconds;
                    Assert.Equal(8000, view.Batches.Items.Count);
                }
                Assert.InRange(times.OrderBy(t => t).ElementAt(1), 0, 6000);
                // the soonest expiry is still first and the expired rows still marked
                var days = view.Batches.Items.Cast<ListViewItem>().Select(r => int.Parse(r.SubItems[3].Text)).ToList();
                Assert.Equal(days.OrderBy(d => d), days);
                Assert.True(days.First() < 0);
            }
            Assert.Empty(_errors);
        });

        // QP-11: 9,000 rows took 4 s on the test PC (added one by one, every cell measured, every tooltip set); now 0.6 s
        [Fact]
        public void Reorder_screen_shows_9000_items_within_3s() => Sta(async () =>
        {
            _t.Sql(@"WITH RECURSIVE n(i) AS (SELECT 1 UNION ALL SELECT i+1 FROM n WHERE i<9000)
                     INSERT INTO items(code,name,unit_name,pack_size,min_stock)
                     SELECT printf('R%05d',i), printf('Reorder medicine with a long name %05d',i), 'tablet', 10, 20 FROM n;");
            var view = new ReorderView(await SignIn("owner", "O1"));
            using (var form = Host(view))
            {
                form.ClientSize = new System.Drawing.Size(784, 525);
                var times = new long[3];
                for (int i = 0; i < times.Length; i++)
                {
                    var watch = Stopwatch.StartNew();
                    await view.LoadData();
                    Application.DoEvents();
                    times[i] = watch.ElapsedMilliseconds;
                    Assert.Equal(9000, view.List.Items.Count);
                }
                Assert.InRange(times.OrderBy(t => t).ElementAt(1), 0, 3000);

                // in so long a list a row's tooltip is set when the pointer reaches it, not before
                var row = view.List.Items[0];
                Assert.Equal("", row.ToolTipText);
                var at = row.Bounds.Location;
                typeof(Control).GetMethod("OnMouseMove", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)
                    .Invoke(view.List, new object[] { new MouseEventArgs(MouseButtons.None, 0, at.X + 5, at.Y + 5, 0) });
                Assert.Contains("R00001", row.ToolTipText);
            }
            Assert.Empty(_errors);
        });

        // QP-12: every open cheque stays on the first page, and a cheque just recorded is in sight
        [Fact]
        public void A_cheque_recorded_with_F2_is_shown_and_open_cheques_can_all_be_chosen() => Sta(async () =>
        {
            _t.Sql(@"WITH RECURSIVE n(i) AS (SELECT 1 UNION ALL SELECT i+1 FROM n WHERE i<600)
                     INSERT INTO cheques(direction,source_type,cheque_no,due_date,amount_cents,status,created_by)
                     SELECT 'received','manual','OLD'||i, date('2020-01-01','+'||i||' days'), 100, 'cleared', 1 FROM n;");
            var view = new ChequesView(await SignIn("owner", "O1"));
            var ask = Ui.Ask;
            using (var form = Host(view))
            try
            {
                await view.LoadData();
                Ui.Ask = (title, fields) => new System.Collections.Generic.Dictionary<string, string>
                {
                    ["party"] = "Nimal", ["number"] = "NEW1", ["bank"] = "BOC", ["due"] = TestService.Date(3), ["amount"] = "25.00", ["note"] = ""
                };
                Assert.True(view.HandleKey(Keys.F2));
                await view.Pending;
                Assert.Equal("NEW1", view.Cheques.Items[0].SubItems[3].Text);
                Assert.True(view.Cheques.Items[0].Selected);

                // 601 open: all on one page, so one deposit can take any of them
                _t.Sql("UPDATE cheques SET status='pending'");
                await view.LoadData();
                Assert.False(view.Later.Visible);
                Assert.Equal(601, view.Cheques.Items.Count);
                Assert.DoesNotContain("more than one page", view.Summary.Text);

                _t.Sql(@"WITH RECURSIVE n(i) AS (SELECT 1 UNION ALL SELECT i+1 FROM n WHERE i<1500)
                         INSERT INTO cheques(direction,source_type,cheque_no,due_date,amount_cents,created_by)
                         SELECT 'received','manual','P'||i, date('2031-01-01','+'||i||' days'), 100, 1 FROM n;");
                await view.LoadData();
                Assert.Equal(2000, view.Cheques.Items.Count);
                Assert.Contains("2,101 are open, more than one page", view.Summary.Text);

                // one that falls on the second page: that page is the one shown
                Ui.Ask = (title, fields) => new System.Collections.Generic.Dictionary<string, string>
                {
                    ["party"] = "Nimal", ["number"] = "NEW2", ["bank"] = "BOC", ["due"] = "2040-01-01", ["amount"] = "25.00", ["note"] = ""
                };
                Assert.True(view.HandleKey(Keys.F2));
                await view.Pending;
                Assert.Equal("2,001 to 2,102 of 2,102", view.PageText.Text);
                Assert.Equal("NEW2", Assert.Single(view.Cheques.SelectedItems.Cast<ListViewItem>()).SubItems[3].Text);
            }
            finally { Ui.Ask = ask; }
            Assert.Empty(_errors);
        }, 120);

        // QP-12: the screen shows a page of the register; the totals stay those of all of it
        [Fact]
        public void Cheques_screen_pages_1200_cheques_and_totals_them_all() => Sta(async () =>
        {
            _t.Sql(@"WITH RECURSIVE n(i) AS (SELECT 1 UNION ALL SELECT i+1 FROM n WHERE i<1200)
                     INSERT INTO cheques(direction,source_type,cheque_no,due_date,amount_cents,status,created_by)
                     SELECT 'received','manual',printf('N%04d',i), date('2030-01-01','+'||i||' days'), 100,
                            CASE WHEN i>1190 THEN 'pending' ELSE 'cleared' END, 1 FROM n;");
            var view = new ChequesView(await SignIn("owner", "O1"));
            using (var form = Host(view))
            {
                await view.LoadData();
                Assert.Equal(500, view.Cheques.Items.Count);
                Assert.Equal("1 to 500 of 1,200", view.PageText.Text);
                Assert.False(view.Earlier.Enabled);
                Assert.Equal("N1191", view.Cheques.Items[0].SubItems[3].Text);         // open ones first
                Assert.Contains("received Rs 10.00", view.Summary.Text);

                view.Later.PerformClick();
                await view.Pending;
                view.Later.PerformClick();
                await view.Pending;
                Assert.Equal("1,001 to 1,200 of 1,200", view.PageText.Text);
                Assert.Equal("N0991", view.Cheques.Items[0].SubItems[3].Text);
                Assert.False(view.Later.Enabled);
                Assert.Contains("received Rs 10.00", view.Summary.Text);

                // another filter starts again at the first page
                view.Direction.SelectedIndex = 1;
                await view.LoadData();
                Assert.Equal("1 to 500 of 1,200", view.PageText.Text);
            }
            Assert.Empty(_errors);
        });
    }
}
