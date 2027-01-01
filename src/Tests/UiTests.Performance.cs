using System.Diagnostics;
using System.Linq;
using System.Windows.Forms;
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
    }
}
