using System;
using System.Linq;
using System.Threading.Tasks;
using Xunit;

namespace Madara.Tests
{
    public class QaHuntMoreTests : IDisposable
    {
        private readonly TestService _t = new TestService();

        public void Dispose() => _t.Dispose();

        private static int[] Race(Func<Reply> a, Func<Reply> b)
        {
            var go = new System.Threading.ManualResetEventSlim();
            var tasks = new[] { a, b }.Select(c => Task.Factory.StartNew(() => { go.Wait(); return c().Status; }, TaskCreationOptions.LongRunning)).ToArray();
            go.Set();
            Task.WaitAll(tasks);
            return tasks.Select(t => t.Result).OrderBy(s => s).ToArray();
        }

        [Fact]
        public void Two_dispense_presses_dispense_once()
        {
            var x = _t.Stock();
            var bill = QaSeed.Sell(_t.Till(), x, 1);
            var a = _t.Login("pharmacist", "A");
            var b = _t.Login("owner", "B");
            Assert.Equal(new[] { 200, 409 }, Race(() => a.Post($"bills/{bill["id"]}/dispense"), () => b.Post($"bills/{bill["id"]}/dispense")));
        }

        [Fact]
        public void Two_confirms_of_one_goods_received_add_stock_once()
        {
            var x = _t.Stock();
            var a = _t.Login("owner", "A");
            var b = _t.Login("owner", "B");
            var grn = a.Ok("grns", new
            {
                supplier_id = QaSeed.Supplier(a, "Supplier"), invoice_no = "R", invoice_date = TestService.Date(0),
                invoice_gross_cents = 500, invoice_discount_cents = 0, invoice_total_cents = 500,
                lines = new[] { new { item_id = x.Item, batch_no = "R", expiry_date = TestService.Date(90), ordered_qty = 5, received_qty = 5,
                                      free_qty = 0, unit_cost_cents = 100, selling_price_cents = 200, wholesale_price_cents = 200 } }
            });
            Assert.Equal(new[] { 200, 409 }, Race(() => a.Post($"grns/{grn["id"]}/confirm"), () => b.Post($"grns/{grn["id"]}/confirm")));
            Assert.Equal(15, _t.Count($"SELECT SUM(remaining_qty) FROM batches WHERE item_id={x.Item}"));
        }

        [Fact]
        public void Whoever_can_open_a_shift_can_close_it()
        {
            var rx = _t.Login("pharmacist");
            var shift = rx.Ok("shifts/open", new { opening_cash_cents = 0 });
            Assert.Equal(200, rx.Post($"shifts/{shift["id"]}/close", new { counted_cash_cents = 0 }).Status);
        }
    }
}
