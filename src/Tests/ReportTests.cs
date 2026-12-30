using System;
using System.Globalization;
using System.Linq;
using Newtonsoft.Json.Linq;
using Xunit;
using static Madara.Tests.TestService;

namespace Madara.Tests
{
    public sealed class ReportTests : IDisposable
    {
        private readonly TestService _t = new TestService();
        public void Dispose() => _t.Dispose();

        /// <summary>An assistant makes the slip; whoever takes the money is the "staff" of the sale.</summary>
        private JObject Sell(Session till, (int Item, int Batch) s, int qty, string method = "cash", long discount = 0)
        {
            var slip = _t.Login("assistant", "A1").Ok("slips", new { lines = new[] { Line(s, qty) } });
            long due = 2500 * qty - discount;
            return till.Ok("bills", new
            {
                slip_id = (int)slip["id"], type = "retail",
                discount_type = discount > 0 ? "fixed" : null, discount_value = discount, discount_reason = discount > 0 ? "test" : null,
                override_username = discount > 0 ? "owner" : null, override_pin = discount > 0 ? Pins["owner"] : null,
                payments = new[] { new { method, amount_cents = method == "cash" ? due + 500 : due } }
            });
        }

        private JObject Report(string query = "")
        {
            var r = _t.Login("owner").Get("reports/sales" + query);
            Assert.True(r.Status == 200, r.Status + " " + r.Body);
            return r.Body;
        }

        private static long N(JToken t, string key) => (long)t[key];

        private void Backdate(JObject bill, string localNoon)
        {
            var utc = DateTime.ParseExact(localNoon, "yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture).ToUniversalTime();
            _t.Sql($"UPDATE bills SET paid_at='{utc:yyyy-MM-dd HH:mm:ss}' WHERE id={bill["id"]}");
        }

        [Fact]
        public void Totals_methods_staff_and_items_match_the_bills()
        {
            var a = _t.Stock(qty: 50);
            var b = _t.Stock(qty: 50);
            var cashier = _t.Login("cashier", "C1");
            Sell(cashier, a, 4, discount: 1000);                       // 10000 - 1000
            Sell(cashier, b, 2, "card");                               // 5000
            Sell(_t.Login("owner", "O2"), a, 1);                       // 2500

            var r = Report();
            var t = r["totals"];
            Assert.Equal(3, (int)t["bills"]);
            Assert.Equal(17500, N(t, "gross_cents"));
            Assert.Equal(1000, N(t, "discount_cents"));
            Assert.Equal(16500, N(t, "net_cents"));
            Assert.Equal(5500, N(t, "average_cents"));
            Assert.Equal(0, N(t, "returns_cents"));
            // cash is net of change, so the methods add up to net sales
            Assert.Equal("cash:11500,card:5000", string.Join(",", r["methods"].Select(m => $"{m["method"]}:{m["amount_cents"]}")));
            Assert.Equal("cashier:2:14000,owner:1:2500", string.Join(",", r["staff"].Select(s => $"{s["name"]}:{s["bills"]}:{s["net_cents"]}")));
            Assert.Equal(7000, N(r["staff"][0], "average_cents"));
            Assert.Equal("Medicine 1:5:12500,Medicine 2:2:5000", string.Join(",", r["top_items"].Select(i => $"{i["name"]}:{i["qty"]}:{i["sales_cents"]}")));

            var daily = _t.Login("owner").Get("reports/daily-summary").Body;
            Assert.Equal(N(daily, "net_cents"), N(t, "net_cents"));
            Assert.Equal(N(daily, "gross_cents"), N(t, "gross_cents"));
        }

        [Fact]
        public void Buckets_by_day_week_and_month_using_the_local_date()
        {
            var a = _t.Stock(qty: 50);
            var cashier = _t.Login("cashier", "C1");
            Backdate(Sell(cashier, a, 1), "2026-03-01 00:30");     // Sunday, still February in UTC east of Greenwich
            Backdate(Sell(cashier, a, 2), "2026-03-02 12:00");     // Monday
            Backdate(Sell(cashier, a, 3), "2026-04-10 23:30");
            Backdate(Sell(cashier, a, 4), "2026-04-11 12:00");     // after the range

            const string range = "?from=2026-02-28&to=2026-04-10";
            var days = Report(range)["series"];
            Assert.Equal(42, days.Count());
            Assert.Equal(0, N(days[0], "net_cents"));
            Assert.Equal(2500, N(days[1], "net_cents"));
            Assert.Equal(7500, N(days.Last, "net_cents"));

            var weeks = Report(range + "&group=week")["series"];
            Assert.Equal("2026-02-23", (string)weeks[0]["start"]);      // a week is named by its Monday
            Assert.Equal(2500, N(weeks[0], "net_cents"));
            Assert.Equal(5000, N(weeks[1], "net_cents"));

            var months = Report(range + "&group=month");
            Assert.Equal("2026-02-01:0:0,2026-03-01:2:7500,2026-04-01:1:7500",
                string.Join(",", months["series"].Select(m => $"{m["start"]}:{m["bills"]}:{m["net_cents"]}")));
            Assert.Equal(15000, N(months["totals"], "net_cents"));
        }

        [Fact]
        public void Filters_by_staff_and_payment_method()
        {
            var a = _t.Stock(qty: 50);
            var cashier = _t.Login("cashier", "C1");
            var owner = _t.Login("owner", "O2");
            Sell(cashier, a, 2);
            var card = Sell(cashier, a, 3, "card");
            Sell(owner, a, 1, "card");
            owner.Ok("credit-notes", new
            {
                original_bill_id = (int)card["id"], reason = "back",
                lines = new[] { new { item_id = a.Item, batch_id = a.Batch, qty = 1, unit_price_cents = 2500, return_stock = true } }
            });

            var mine = Report("?user_id=" + cashier.UserId);
            Assert.Equal(12500, N(mine["totals"], "net_cents"));
            Assert.Equal(2500, N(mine["totals"], "returns_cents"));     // against the cashier of the bill, not who issued it
            Assert.Single(mine["staff"]);

            var byCard = Report("?method=card");
            Assert.Equal(2, (int)byCard["totals"]["bills"]);
            Assert.Equal(10000, N(byCard["totals"], "net_cents"));
            Assert.Equal(2500, N(byCard["totals"], "returns_cents"));
            Assert.Equal("card", (string)Assert.Single(byCard["methods"])["method"]);
            Assert.Equal(4, N(Assert.Single(byCard["top_items"]), "qty"));

            var both = Report($"?method=cash&user_id={owner.UserId}");
            Assert.Equal(0, (int)both["totals"]["bills"]);
            Assert.Equal(0, N(both["totals"], "average_cents"));
            Assert.Empty(both["staff"]);
        }

        [Fact]
        public void A_sale_counts_for_the_cashier_who_took_the_payment_not_who_made_the_slip()      // OQ-32
        {
            var a = _t.Stock(qty: 10);
            var cashier = _t.Login("cashier", "C1");
            Sell(cashier, a, 2);                                    // the assistant makes the slip

            var row = Assert.Single(Report()["staff"]);
            Assert.Equal(cashier.UserId, (int)row["user_id"]);
            Assert.Equal(0, (int)Report("?user_id=" + _t.Login("assistant", "A1").UserId)["totals"]["bills"]);
        }

        [Fact]
        public void Cancelled_bills_stay_in_sales_and_their_refund_shows_as_returns()
        {
            var a = _t.Stock(qty: 50);
            var cashier = _t.Login("cashier", "C1");
            Sell(cashier, a, 2);
            var wrong = Sell(cashier, a, 4);
            _t.Login("owner").Ok($"bills/{wrong["id"]}/cancel", new { reason = "wrong", return_to_stock = true });

            var r = Report();
            Assert.Equal(2, (int)r["totals"]["bills"]);
            Assert.Equal(15000, N(r["totals"], "net_cents"));
            Assert.Equal(10000, N(r["totals"], "returns_cents"));
            Assert.Equal(10000, N(Assert.Single(r["staff"]), "returns_cents"));
            Assert.Equal(2, N(Assert.Single(r["top_items"]), "qty"));      // top items leave the cancelled bill out
            var daily = _t.Login("owner").Get("reports/daily-summary").Body;
            Assert.Equal(N(daily, "net_cents"), N(r["totals"], "net_cents"));
            Assert.Equal(N(daily, "returns_cents"), N(r["totals"], "returns_cents"));
        }

        [Fact]
        public void Average_bill_rounds_half_a_cent_up()
        {
            var a = _t.Stock(qty: 10);
            var cashier = _t.Login("cashier", "C1");
            Sell(cashier, a, 1);                       // 2500
            Sell(cashier, a, 1, discount: 1);          // 2499, so the average is 2499.5
            Assert.Equal(2500, N(Report()["totals"], "average_cents"));
        }

        [Fact]
        public void A_refund_counts_on_the_day_of_the_credit_note_even_if_the_sale_was_earlier()
        {
            var a = _t.Stock(qty: 10);
            var cashier = _t.Login("cashier", "C1");
            var bill = Sell(cashier, a, 2);
            Backdate(bill, TestService.Date(-5) + " 12:00");
            _t.Login("owner", "O2").Ok("credit-notes", new
            {
                original_bill_id = (int)bill["id"], reason = "back",
                lines = new[] { new { item_id = a.Item, batch_id = a.Batch, qty = 1, unit_price_cents = 2500, return_stock = true } }
            });

            var today = Report();
            Assert.Equal(0, (int)today["totals"]["bills"]);
            Assert.Equal(2500, N(today["totals"], "returns_cents"));
            Assert.Equal(2500, N(Assert.Single(today["staff"]), "returns_cents"));      // listed although nothing was sold
            var thatDay = Report("?from=" + TestService.Date(-5));
            Assert.Equal(5000, N(thatDay["totals"], "net_cents"));
            Assert.Equal(0, N(thatDay["totals"], "returns_cents"));
        }

        [Fact]
        public void Two_counters_paying_for_the_last_unit_are_reported_once()
        {
            var a = _t.Stock(qty: 1);
            var slip = _t.Login("assistant", "A1").Ok("slips", new { lines = new[] { Line(a) } });
            Assert.Equal(409, _t.Login("assistant", "A2").Post("slips", new { lines = new[] { Line(a) } }).Status);

            var counters = new[] { _t.Login("cashier", "C1"), _t.Login("owner", "O2") };
            var body = new { slip_id = (int)slip["id"], type = "retail", payments = Cash(2500) };
            var replies = System.Threading.Tasks.Task.WhenAll(counters.Select(c =>
                System.Threading.Tasks.Task.Run(() => c.Post("bills", body).Status))).GetAwaiter().GetResult();

            Assert.Equal("201,409", string.Join(",", replies.OrderBy(s => s)));
            Assert.Equal(0, _t.Remaining(a));
            var r = Report();
            Assert.Equal(1, (int)r["totals"]["bills"]);
            Assert.Equal(2500, N(r["totals"], "net_cents"));
        }

        [Fact]
        public void Stock_expiring_today_is_still_sellable_value_and_yesterday_is_expired()
        {
            _t.Stock(qty: 3, cost: 1000, expiryDays: 0);
            _t.Stock(qty: 2, cost: 1000, expiryDays: -1);
            var r = _t.Login("owner").Get("reports/stock").Body;
            Assert.Equal(3000, N(r, "cost_cents"));
            Assert.Equal(2000, N(r, "expired_cost_cents"));
        }

        [Fact]
        public void Reports_need_a_signed_in_user()
        {
            Assert.Equal(401, _t.Anonymous().Get("reports/sales").Status);
            Assert.Equal(401, _t.Anonymous().Get("reports/stock").Status);
        }

        [Theory]
        [InlineData("from=2026-02-02&to=2026-02-01")]
        [InlineData("from=yesterday")]
        [InlineData("from=2026-02-01&to=2026-13-01")]
        [InlineData("from=2025-01-01&to=2026-02-05")]       // 401 days
        [InlineData("group=year")]
        [InlineData("user_id=abc")]
        [InlineData("user_id=0")]
        [InlineData("method=bitcoin")]
        public void Bad_parameters_are_refused(string query)
            => Assert.Equal(400, _t.Login("owner").Get("reports/sales?" + query).Status);

        [Fact]
        public void The_longest_allowed_range_is_400_days()
            => Assert.Equal(400, Report("?from=2025-01-01&to=2026-02-04")["series"].Count());

        [Theory]
        [InlineData("assistant")]
        [InlineData("preparer")]
        [InlineData("cashier")]
        [InlineData("pharmacist")]
        public void Only_the_owner_sees_reports(string role)
        {
            var s = _t.Login(role);
            Assert.Equal(403, s.Get("reports/sales").Status);
            Assert.Equal(403, s.Get("reports/stock").Status);
        }

        [Fact]
        public void Stock_report_values_batches_and_counts_alerts()
        {
            _t.Stock(qty: 10, price: 2500, cost: 2000, expiryDays: 800);
            _t.Stock(qty: 4, price: 1000, cost: 600, expiryDays: -3);
            _t.Stock(qty: 2, price: 1000, cost: 700, expiryDays: 10);

            var r = _t.Login("owner").Get("reports/stock").Body;
            Assert.Equal(21400, N(r, "cost_cents"));
            Assert.Equal(27000, N(r, "retail_cents"));
            Assert.Equal(2400, N(r, "expired_cost_cents"));
            Assert.Equal(1, (int)r["expired_count"]);
            Assert.Equal(1, (int)r["expiring_count"]);
            Assert.Equal(1, (int)r["out_count"]);
            var months = r["expiry"];
            Assert.Equal(13, months.Count());
            Assert.Equal(2400, N(months[0], "cost_cents"));
            Assert.Equal(1400, months.Skip(1).Sum(m => N(m, "cost_cents")));
        }
    }
}
