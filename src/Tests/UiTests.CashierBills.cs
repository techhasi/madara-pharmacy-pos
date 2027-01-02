using System.Linq;
using System.Threading.Tasks;
using Madara.Client.Views;
using Xunit;

namespace Madara.Tests
{
    public sealed partial class UiTests
    {
        [Fact]
        public void A_payment_left_unanswered_is_settled_even_when_no_bill_is_left() => Sta(async () =>
        {
            _t.Stock(qty: 1, cost: 1000);
            _t.Sql("UPDATE grns SET pay_at_cashier=1");
            using var line = new LossyLine(_t.Url);
            var desk = await OpenDesk(line);
            line.Instead = (401, "");                   // saved, and the answer says to sign in again
            line.Lose = "cashier/supplier-bills";
            Answer();
            Assert.Equal(401, (await Assert.ThrowsAsync<Madara.Client.ApiException>(() => desk.Cashier.PaySupplierBill())).Status);
            Assert.Equal(1, Payments);

            var after = await OpenDesk(line);           // signed in again: nothing is waiting any more
            _infos.Clear();
            await after.Cashier.PaySupplierBill();
            Assert.Contains("This payment was already saved at ", _infos[0]);
            Assert.Contains("No supplier bill is waiting", _infos[1]);
            Assert.Equal(1, Payments);
            _infos.Clear();
            await after.Cashier.PaySupplierBill();      // settled: not asked about again
            Assert.Contains("No supplier bill is waiting", Assert.Single(_infos));
        });

        [Fact]
        public void A_bill_marked_on_goods_received_is_paid_from_the_cashier_screen() => Sta(async () =>
        {
            var owner = await SignIn("owner", "O1");
            _t.Sql("INSERT INTO suppliers(name) VALUES('Dinsu')");
            _t.Sql("INSERT INTO items(code,name) VALUES('A','Item A')");
            var grn = new GrnView(owner);
            Host(grn);
            await grn.LoadSuppliers();
            grn.Suppliers.SelectedIndex = 0;
            Line(("batch", "B1"), ("expiry", "07/2029"), ("received", "10"), ("cost", "10"), ("sell", "20"));
            grn.Item.Text = "A";
            await grn.AddLine();
            grn.InvoiceNo.Text = "D-7";
            grn.Gross.Text = grn.InvoiceValue.Text = "100";
            grn.PaidNowBox.Checked = true;
            grn.AtCashierBox.Checked = true;
            Assert.False(grn.PaidNowBox.Checked);       // one or the other
            await grn.Save();
            Assert.Empty(_errors);
            Assert.Contains("To be paid at the cashier: Rs 100.00.", _infos.Last());
            Assert.False(grn.AtCashierBox.Checked);
            Assert.Equal(0, _t.Count("SELECT COUNT(*) FROM supplier_payments"));

            var api = await SignIn("cashier", "C1");
            var cashier = new CashierView(api);
            var form = Host(cashier);
            await cashier.PaySupplierBill();
            Assert.Contains("Open a shift first", _errors.Last());
            _errors.Clear();
            await OpenShift(api);

            Answer(("amount", "150"));
            await cashier.PaySupplierBill();
            Assert.Contains("Only Rs 100.00 is due", _errors.Last());
            _errors.Clear();

            Answer();                                   // empty amount: all that is due
            Assert.True(cashier.HandleKey(System.Windows.Forms.Keys.F9));
            await cashier.Pending;
            Assert.Empty(_errors);
            Assert.Equal(1, _t.Count("SELECT COUNT(*) FROM supplier_payments WHERE amount_cents=10000 AND shift_id IS NOT NULL"));
            await cashier.PaySupplierBill();
            Assert.Contains("No supplier bill is waiting", _infos.Last());
            await cashier.Summary();
            Assert.Contains("Supplier bills paid: Rs 100.00", _infos.Last());
            Answer(("counted", "0"));
            await cashier.CloseShift();
            var line = _printed.Last().Doc.Single(l => l.Left == "Supplier bills paid");
            Assert.Equal("-100.00", line.Right);
        });
    }
}
