using System.Linq;
using System.Threading.Tasks;
using Madara.Service;
using Newtonsoft.Json.Linq;
using Xunit;
using static Madara.Tests.TestService;

namespace Madara.Tests
{
    /// <summary>Order numbers run from 1 each day for the whole shop; /shop serves the printed shop details.</summary>
    public sealed class OrderNumberTests : System.IDisposable
    {
        private readonly TestService _t = new TestService();
        public void Dispose() => _t.Dispose();

        private int NewSlip((int Item, int Batch) x)
            => (int)_t.Login("assistant", "A1").Ok("slips", new { lines = new[] { Line(x) } })["id"];

        private JObject Pay(Session cashier, int slip) => cashier.Ok("bills", new { slip_id = slip, payments = Cash(2500) });

        private static int OpenShift(Session cashier) => (int)cashier.Ok("shifts/open", new { opening_cash_cents = 0 })["id"];

        [Fact] public void Numbers_start_at_one_increase_and_carry_on_into_a_new_shift()
        {
            var x = _t.Stock();
            var c = _t.Login("cashier");
            int shift = OpenShift(c);
            var first = Pay(c, NewSlip(x));
            var second = Pay(c, NewSlip(x));
            Assert.Equal(1, (int)first["order_no"]);
            Assert.Equal(2, (int)second["order_no"]);
            Assert.Equal(2, (int)c.Get("bills/" + second["id"]).Body["order_no"]);
            Assert.Equal(new[] { 2, 1 }, c.Get("bills").Body["bills"].Select(b => (int)b["order_no"]));

            // a cancelled bill keeps its number; it is not handed out again
            Assert.Equal(200, _t.Login("owner", "O1").Post($"bills/{second["id"]}/cancel", new { reason = "x", return_to_stock = true }).Status);
            Assert.Equal(3, (int)Pay(c, NewSlip(x))["order_no"]);

            c.Ok($"shifts/{shift}/close", new { counted_cash_cents = 5000 });
            OpenShift(c);
            Assert.Equal(4, (int)Pay(c, NewSlip(x))["order_no"]);       // owner rule: the day's numbers, not the shift's
        }

        /// <summary>Moves the bills made so far to yesterday, as a test cannot move the clock.</summary>
        private void NextDay() => _t.Sql("UPDATE bills SET order_date=date(order_date,'-1 day')");

        [Fact] public void Cashiers_on_different_shifts_share_one_sequence_which_restarts_next_day()
        {
            var x = _t.Stock(qty: 20);
            var cashier = _t.Till("C1");
            var owner = _t.Till("O1", "owner");
            Assert.Equal(1, (int)Pay(cashier, NewSlip(x))["order_no"]);
            Assert.Equal(2, (int)Pay(owner, NewSlip(x))["order_no"]);
            Assert.Equal(3, (int)Pay(cashier, NewSlip(x))["order_no"]);
            Assert.Equal(2, _t.Count("SELECT COUNT(DISTINCT shift_id) FROM bills"));

            // a shift left open over midnight starts again at 1 without clashing with its own earlier numbers
            NextDay();
            Assert.Equal(1, (int)Pay(cashier, NewSlip(x))["order_no"]);
            Assert.Equal(2, (int)Pay(owner, NewSlip(x))["order_no"]);
        }

        [Fact] public void Upgrading_in_the_middle_of_a_day_carries_on_above_todays_numbers()
        {
            var x = _t.Stock(qty: 20);
            var cashier = _t.Till("C1");
            var owner = _t.Till("O1", "owner");
            Pay(cashier, NewSlip(x));
            Pay(cashier, NewSlip(x));
            var third = Pay(owner, NewSlip(x));
            _t.Sql("DROP INDEX idx_bills_day_order");
            _t.Sql("ALTER TABLE bills DROP COLUMN order_date");
            _t.Sql($"UPDATE bills SET order_no=1 WHERE id={third["id"]}");      // per shift, as before: two "1"s today
            _t.Sql("PRAGMA user_version = 2");
            _t.Restart();
            Assert.Equal(3, (int)Pay(_t.Till("C1"), NewSlip(x))["order_no"]);
        }

        [Fact] public void A_bill_without_an_open_shift_is_refused_and_nothing_is_sold()
        {
            var x = _t.Stock();
            var c = _t.Login("cashier");
            var body = new { slip_id = NewSlip(x), payments = Cash(2500) };
            var refused = c.Post("bills", body);
            Assert.Equal(409, refused.Status);
            Assert.Equal("shift_required", refused.Code);
            Assert.Equal(0, _t.Count("SELECT COUNT(*) FROM bills"));
            Assert.Equal(10, _t.Remaining(x));

            // someone else's shift does not count: shifts belong to the person taking the money
            OpenShift(_t.Login("owner", "O1"));
            Assert.Equal(409, c.Post("bills", body).Status);

            OpenShift(c);
            Assert.Equal(1, (int)c.Ok("bills", body)["order_no"]);
        }

        [Fact] public void Counters_selling_at_once_never_get_the_same_number()
        {
            var x = _t.Stock(qty: 20);
            var counters = new[] { _t.Till("C1"), _t.Till("O1", "owner") };
            var slips = Enumerable.Range(0, 12).Select(_ => NewSlip(x)).ToArray();
            var numbers = new int[slips.Length];
            Parallel.For(0, slips.Length, new ParallelOptions { MaxDegreeOfParallelism = 6 },
                i => numbers[i] = (int)Pay(counters[i % 2], slips[i])["order_no"]);
            Assert.Equal(Enumerable.Range(1, slips.Length), numbers.OrderBy(n => n));
        }

        [Fact] public void Numbering_carries_on_after_a_service_restart()
        {
            var x = _t.Stock();
            var c = _t.Login("cashier");
            OpenShift(c);
            Pay(c, NewSlip(x));
            _t.Restart();
            Assert.Equal(2, (int)Pay(_t.Login("cashier"), NewSlip(x))["order_no"]);
        }

        [Fact] public void A_database_from_before_order_numbers_is_upgraded()
        {
            _t.Sql("DROP INDEX idx_bills_day_order");
            _t.Sql("ALTER TABLE bills DROP COLUMN order_date");
            _t.Sql("ALTER TABLE bills DROP COLUMN order_no");
            _t.Sql("INSERT INTO settings(key,value) VALUES('require_rx_for_schedule3','1')");
            _t.Sql("PRAGMA user_version = 1");
            _t.Restart();

            var x = _t.Stock(schedule3: true);
            var c = _t.Login("cashier");
            OpenShift(c);
            Assert.Equal(1, (int)Pay(c, NewSlip(x))["order_no"]);
            Assert.Equal(0, _t.Count("SELECT COUNT(*) FROM settings WHERE key='require_rx_for_schedule3'"));
            Assert.Equal(TestService.LatestSchema, _t.Count("PRAGMA user_version"));      // the newest version
        }

        [Fact] public void Shop_details_are_readable_by_any_signed_in_user()
        {
            var shop = _t.Login("cashier").Get("shop").Body;
            Assert.Equal("Madara Pharmacy", (string)shop["shop_name"]);
            Assert.Equal("", (string)shop["shop_address"]);

            var owner = _t.Login("owner");
            Assert.Equal(200, owner.Send("PUT", "/api/v1/settings/shop_phone", new { value = "0372281340" }).Status);
            foreach (var role in new[] { "assistant", "preparer", "pharmacist" })
                Assert.Equal("0372281340", (string)_t.Login(role).Get("shop").Body["shop_phone"]);
            Assert.Equal(401, _t.Anonymous().Get("shop").Status);
        }
    }
}
