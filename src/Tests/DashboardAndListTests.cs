using System.Linq;
using Newtonsoft.Json.Linq;
using Xunit;
using static Madara.Tests.TestService;

namespace Madara.Tests
{
    public sealed class DashboardAndListTests : System.IDisposable
    {
        private readonly TestService _t = new TestService();
        public void Dispose() => _t.Dispose();

        /// <summary>Plenty, low (3 of minimum 5), none left, one expired and one expiring item.</summary>
        private void Shelves()
        {
            _t.Stock(qty: 50);
            var low = _t.Stock(qty: 3);
            _t.Sql($"UPDATE items SET min_stock=5 WHERE id={low.Item}");
            var gone = _t.Stock(qty: 4);
            _t.Sql($"UPDATE batches SET remaining_qty=0 WHERE id={gone.Batch}");
            _t.Stock(qty: 6, expiryDays: -2);
            _t.Stock(qty: 7, expiryDays: 10);
        }

        private JToken List(Session s, string query)
        {
            var r = s.Get("items?" + query);
            Assert.Equal(200, r.Status);
            return r.Body;
        }

        [Theory]
        [InlineData("low", "Medicine 2")]
        [InlineData("out", "Medicine 3,Medicine 4")]        // an item with only expired units cannot be sold
        [InlineData("expired", "Medicine 4")]
        [InlineData("expiring", "Medicine 5")]
        [InlineData("all", "Medicine 1,Medicine 2,Medicine 3,Medicine 4,Medicine 5")]
        public void Items_filter_by_stock_state(string filter, string names)
        {
            Shelves();
            var body = List(_t.Login("owner"), "filter=" + filter);
            Assert.Equal(names, string.Join(",", body["items"].Select(i => (string)i["name"])));
            Assert.Equal(body["items"].Count(), (int)body["total"]);
            Assert.Equal(5, (int)body["counts"]["all"]);
        }

        [Fact]
        public void Items_search_pages_and_hides_cost()
        {
            Shelves();
            var owner = _t.Login("owner");
            var page = List(owner, "limit=2&offset=2");
            Assert.Equal(5, (int)page["total"]);
            Assert.Equal("Medicine 3", (string)page["items"][0]["name"]);
            Assert.Single(List(owner, "q=Medicine%202")["items"]);
            Assert.Equal(2000, (long)page["items"][0]["cost_cents"]);
            foreach (var role in new[] { "pharmacist", "preparer" })
                Assert.All(List(_t.Login(role, role), "")["items"], i => Assert.True(i["cost_cents"] == null || i["cost_cents"].Type == JTokenType.Null));
            foreach (var role in new[] { "assistant", "cashier" })
                Assert.Equal(403, _t.Login(role, role).Get("items").Status);
            Assert.Equal(400, owner.Get("items?filter=nonsense").Status);
        }

        private JObject Sell((int Item, int Batch) s, int qty)
        {
            var cashier = _t.Login("cashier", "C1");
            var slip = cashier.Ok("slips", new { lines = new[] { Line(s, qty) } });
            return cashier.Ok("bills", new { slip_id = (int)slip["id"], type = "retail", payments = Cash(2500 * qty + 500) });
        }

        [Fact]
        public void Dashboard_totals_match_the_bills()
        {
            var a = _t.Stock(qty: 20);
            Sell(a, 3);
            var second = Sell(a, 1);
            var owner = _t.Login("owner");
            owner.Ok($"bills/{second["id"]}/cancel", new { reason = "wrong", return_to_stock = true });

            var d = owner.Get("reports/dashboard").Body;
            var day = owner.Get("reports/daily-summary").Body;
            Assert.Equal((long)day["net_cents"], (long)d["net_today_cents"]);
            Assert.Equal((int)day["bills_count"], (int)d["bills_today"]);
            Assert.Equal(2500, (long)d["returns_today_cents"]);
            Assert.Equal(7, d["week"].Count());
            Assert.Equal(10000, (long)d["methods"].Single()["value"]);      // cash less the change handed back
            Assert.Equal(3, (long)d["top_items"].Single()["value"]);        // the cancelled bill is not a sale
            Assert.Equal(1, (int)d["to_dispense"]);

            foreach (var role in new[] { "assistant", "preparer", "cashier", "pharmacist" })
                Assert.Equal(403, _t.Login(role, role).Get("reports/dashboard").Status);
        }

        [Fact]
        public void Bills_list_by_day_status_and_number()
        {
            var a = _t.Stock(qty: 20);
            var first = Sell(a, 1);
            var second = Sell(a, 2);
            var pharmacist = _t.Login("pharmacist", "P1");
            pharmacist.Ok($"bills/{first["id"]}/dispense");

            var all = pharmacist.Get("bills").Body;
            Assert.Equal(new[] { (string)second["bill_no"], (string)first["bill_no"] }, all["bills"].Select(b => (string)b["bill_no"]));
            Assert.Equal(1, (int)all["counts"]["paid"]);
            Assert.Single(pharmacist.Get("bills?status=dispensed").Body["bills"]);
            Assert.Single(pharmacist.Get("bills?q=" + second["bill_no"]).Body["bills"]);
            Assert.Empty(pharmacist.Get($"bills?from={Date(-3)}&to={Date(-1)}").Body["bills"]);
            Assert.Equal((string)first["bill_no"], (string)pharmacist.Get("bills?bill_no=" + first["bill_no"]).Body["bill_no"]);
            Assert.Equal(400, pharmacist.Get("bills?from=yesterday").Status);
            Assert.Equal(403, _t.Login("assistant", "A1").Get("bills").Status);
        }
    }
}
