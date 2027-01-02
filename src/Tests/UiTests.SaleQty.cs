using System;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows.Forms;
using Madara.Client.Views;
using Xunit;

namespace Madara.Tests
{
    /// <summary>Typing the quantity of a line already on the slip (owner, 2027-01-02).</summary>
    public sealed partial class UiTests
    {
        private static async Task TypeQty(SlipView sale, string qty)
        {
            sale.Search.Text = "";
            await sale.ScanOrPick();            // Enter on the empty search box opens the selected line's entry
            Assert.True(sale.LineQty.Visible);
            sale.LineQty.Text = qty;
            Assert.True(sale.HandleKey(Keys.Enter));
            await sale.Pending;
            Assert.False(sale.LineQty.Visible);
        }

        [Fact]
        public void A_quantity_is_typed_on_a_scanned_line() => Sta(async () =>
        {
            var x = _t.Stock(qty: 5, expiryDays: 40, barcode: "4790001");
            _t.Sql($@"INSERT INTO batches(item_id,batch_no,expiry_date,received_qty,remaining_qty,cost_cents)
                      VALUES({x.Item},'LATER','{TestService.Date(400)}',5,5,100)");
            _t.Stock(qty: 9, barcode: "4790002");
            var sale = new SlipView(await SignIn("assistant", "S1"));
            var f = Host(sale);
            sale.Activated();
            sale.Search.Text = "4790001";
            await sale.ScanOrPick();

            // the line just scanned is selected, and the focus stays where the next barcode goes
            Assert.Same(sale.Lines.Single(), sale.Cart.SelectedItems[0].Tag);
            Assert.False(sale.LineQty.Visible);
            sale.Search.Text = "";
            await sale.ScanOrPick();
            Assert.Equal("1", sale.LineQty.Text);
            Assert.Equal("1", sale.LineQty.SelectedText);
            Shot(f, "48-sale-type-quantity");
            Assert.True(sale.HandleKey(Keys.F5));                          // not saved with a quantity half typed
            Assert.Equal(0, _t.Count("SELECT COUNT(*) FROM slips"));
            sale.LineQty.Text = "4";
            Assert.True(sale.HandleKey(Keys.Escape));                      // cancels the entry, keeps the sale
            Assert.False(sale.LineQty.Visible);
            Assert.Equal(1, sale.Lines.Single().Qty);

            await TypeQty(sale, "8");                                      // up, over two batches
            Assert.Equal(new[] { 5, 3 }, sale.Lines.Select(l => l.Qty));
            await TypeQty(sale, "8");                                      // the same number again changes nothing
            Assert.Equal(new[] { 5, 3 }, sale.Lines.Select(l => l.Qty));

            await TypeQty(sale, "11");                                     // more than both batches hold
            Assert.Equal("Only 10 of Medicine 1 in stock.", _errors.Single());
            Assert.Equal(new[] { 5, 3 }, sale.Lines.Select(l => l.Qty));
            _errors.Clear();

            foreach (var bad in new[] { "", "-2", "1.5", "abc" })
            {
                await TypeQty(sale, bad);
                Assert.Equal("Quantity must be a whole number, 0 or above.", _errors.Single());
                Assert.Equal(new[] { 5, 3 }, sale.Lines.Select(l => l.Qty));
                _errors.Clear();
            }

            await TypeQty(sale, "2");                                      // down: the last batch line goes first
            Assert.Equal(("B1", 2), (sale.Lines.Single().BatchNo, sale.Lines.Single().Qty));

            // a barcode scanned into the open entry goes to the search, not into the quantity
            await TypeQty(sale, "4790002");
            Assert.Equal(new[] { 2, 1 }, sale.Lines.Select(l => l.Qty));
            Assert.Empty(_errors);

            await TypeQty(sale, "0");                                      // the line just scanned is taken off
            Assert.Equal(x.Item, sale.Lines.Single().ItemId);
        });

        [Fact]
        public void Digits_Enter_and_double_click_on_a_line_open_its_quantity() => Sta(async () =>
        {
            _t.Stock(qty: 20, price: 100, barcode: "4790001");
            var sale = new SlipView(await SignIn("assistant", "S1"));
            var f = Host(sale);
            sale.Search.Text = "4790001";
            await sale.ScanOrPick();

            sale.Cart.Focus();
            Assert.True(sale.HandleKey(Keys.D1));
            Assert.Equal("1", sale.LineQty.Text);
            Assert.Equal(1, sale.LineQty.SelectionStart);                   // the next digit follows it
            Assert.False(sale.HandleKey(Keys.D2));                          // and is typed into the box
            sale.LineQty.Text = "12";
            sale.HandleKey(Keys.Enter);
            await sale.Pending;
            Assert.Equal(12, sale.Lines.Single().Qty);
            Assert.Equal("Total Rs 12.00", sale.Total.Text);

            sale.Cart.Focus();
            Assert.True(sale.HandleKey(Keys.Enter));
            Assert.Equal("12", sale.LineQty.SelectedText);
            sale.Search.Focus();                                            // clicked away: nothing changes
            Assert.False(sale.LineQty.Visible);

            var cell = sale.Cart.Items[0].SubItems[4].Bounds;
            sale.CartDoubleClicked(new System.Drawing.Point(cell.Left + cell.Width / 2, cell.Top + cell.Height / 2));
            Assert.True(sale.LineQty.Visible);
            sale.HandleKey(Keys.Escape);
            var name = sale.Cart.Items[0].SubItems[1].Bounds;
            sale.CartDoubleClicked(new System.Drawing.Point(name.Left + 10, name.Top + name.Height / 2));
            Assert.Equal("12", sale.LineQty.Text);
            Assert.Empty(_errors);
        });

        [DllImport("user32.dll")]
        private static extern IntPtr SendMessage(IntPtr window, int message, IntPtr wparam, IntPtr lparam);

        /// <summary>Digits as a keyboard or scanner sends them: the screen sees each first, then the entry.</summary>
        private static void Keystrokes(SlipView sale, string digits)
        {
            foreach (char c in digits)
                if (!sale.HandleKey(Keys.D0 + (c - '0'))) SendMessage(sale.LineQty.Handle, 0x102 /* WM_CHAR */, (IntPtr)c, IntPtr.Zero);
        }

        private static async Task Typed(SlipView sale, string digits)
        {
            sale.Cart.Focus();
            Keystrokes(sale, digits);
            Assert.True(sale.HandleKey(Keys.Enter));
            await sale.Pending;
            Assert.False(sale.LineQty.Visible);
        }

        [Fact]
        public void A_scan_after_typed_digits_is_not_lost() => Sta(async () =>
        {
            var a = _t.Stock(qty: 20, barcode: "4790001");
            var b = _t.Stock(qty: 20, barcode: "4790002");
            var sale = new SlipView(await SignIn("assistant", "S1"));
            var f = Host(sale);
            sale.Search.Text = "4790001";
            await sale.ScanOrPick();
            int Of(int item) => sale.Lines.Where(l => l.ItemId == item).Sum(l => l.Qty);

            await Typed(sale, "12" + "4790002");                           // "12" never entered, then a scan
            Assert.Equal((1, 1), (Of(a.Item), Of(b.Item)));
            Assert.Equal("Quantity 12 was not applied. Medicine 2 was scanned and added.", _errors.Single());
            Assert.Equal("", sale.Search.Text);
            _errors.Clear();

            await Typed(sale, "12" + "88888888");                          // no such barcode
            Assert.Contains("is not a known barcode. Nothing was added or changed.", _errors.Single());
            Assert.Equal((1, 1), (Of(a.Item), Of(b.Item)));
            Assert.Equal("", sale.Search.Text);
            _errors.Clear();
            sale.Search.Text = "4790001";                                  // and the next scan works
            await sale.ScanOrPick();
            Assert.Equal(2, Of(a.Item));

            await Typed(sale, "4790002");                                  // a scan with a slip line focused
            Assert.Equal((2, 2), (Of(a.Item), Of(b.Item)));
            Assert.Empty(_errors);
        });

        [Fact]
        public void A_half_typed_quantity_is_kept_by_buttons_and_dropped_when_rows_move() => Sta(async () =>
        {
            _t.Stock(qty: 20, barcode: "4790001");
            var sale = new SlipView(await SignIn("assistant", "S1"));
            var f = Host(sale);
            sale.Search.Text = "4790001";
            await sale.ScanOrPick();
            sale.Cart.Focus();
            Keystrokes(sale, "7");

            foreach (var text in new[] { "Save slip", "Hold", "New sale", "Remove" })
            {
                var button = Find<Button>(sale).Single(x => x.Text == text);
                button.Focus();
                button.PerformClick();
                await sale.Pending;
                Assert.True(sale.LineQty.Visible, text);
                Assert.Equal("7", sale.LineQty.Text);
                Assert.Equal(1, sale.Lines.Single().Qty);
            }
            Assert.Equal(0, _t.Count("SELECT COUNT(*) FROM slips"));
            Assert.True(sale.HandleKey(Keys.Enter));
            await sale.Pending;
            Assert.Equal(7, sale.Lines.Single().Qty);

            sale.Cart.Focus();
            Keystrokes(sale, "3");
            typeof(Control).GetMethod("OnMouseWheel", BindingFlags.Instance | BindingFlags.NonPublic)
                .Invoke(sale.LineQty, new object[] { new MouseEventArgs(MouseButtons.None, 0, 0, 0, -120) });
            Assert.False(sale.LineQty.Visible);
            sale.Cart.Focus();
            Keystrokes(sale, "3");
            f.ClientSize = new System.Drawing.Size(900, 560);
            Application.DoEvents();
            Assert.True(sale.LineQty.Visible, "a resize moves the entry with its cell, it does not cancel it");
            var cellNow = sale.Cart.Items[0].SubItems[4].Bounds;
            // a one-line box keeps its own height; it sits on the cell at the same place and width
            Assert.Equal((cellNow.X, cellNow.Y, cellNow.Width), (sale.LineQty.Left, sale.LineQty.Top, sale.LineQty.Width));
            Assert.True(sale.HandleKey(Keys.Escape));
            Assert.False(sale.LineQty.Visible);
            Assert.Equal(7, sale.Lines.Single().Qty);
            Assert.Empty(_errors);
        });

        [Fact]
        public void A_quantity_is_typed_on_a_wholesale_and_a_resumed_sale() => Sta(async () =>
        {
            _t.Stock(qty: 10, price: 2500, barcode: "4790001");
            _t.Sql("UPDATE item_prices SET wholesale_price_cents=2000");
            var sale = new SlipView(await SignIn("owner", "O1"));
            var f = Host(sale);
            sale.Search.Text = "4790001";
            await sale.ScanOrPick();
            Answer(("buyer", "City Clinic"));
            sale.ToggleWholesale();
            sale.Cart.Items[0].Selected = true;                           // the lines were drawn again at the new price
            await TypeQty(sale, "6");
            Assert.Equal("Wholesale Rs 120.00", sale.Total.Text);

            Answer(("name", "Kumari"));
            await sale.Hold();
            Answer(("action", "Resume"));
            await sale.HeldSales();
            Assert.Equal(6, sale.Lines.Single().Qty);

            await TypeQty(sale, "10");                                     // its own 6 held units count as free to it
            Assert.Equal("Wholesale Rs 200.00", sale.Total.Text);
            await TypeQty(sale, "11");
            Assert.Equal("Only 10 of Medicine 1 in stock.", _errors.Single());
            Assert.Equal(10, sale.Lines.Single().Qty);
            _errors.Clear();
            await sale.Confirm();
            Assert.Equal(10, _t.Count("SELECT SUM(qty) FROM stock_reservations WHERE released_at IS NULL"));
            Assert.Empty(_errors);
        });
    }
}
