using System;
using System.Globalization;
using System.Linq;
using Madara.Service.Handlers;
using Newtonsoft.Json.Linq;
using Xunit;

namespace Madara.Tests
{
    public class TargetTests : StaffTestBase
    {
        private static readonly string Month = DateTime.Today.ToString("yyyy-MM", CultureInfo.InvariantCulture);

        [Theory]
        [InlineData(10000, 150, 150)]
        [InlineData(100, 50, 1)]            // half a cent goes up
        [InlineData(100, 49, 0)]
        [InlineData(12345, 250, 309)]       // 308.625
        [InlineData(-100, 50, -1)]
        public void Commission_is_rounded_half_up_to_the_cent(long net, int bps, long expected)
            => Assert.Equal(expected, TargetHandler.CommissionOf(net, bps));

        [Fact]
        public void Sales_count_for_the_cashier_less_returns_as_in_the_sales_report()
        {
            var x = T.Stock(qty: 40);
            var owner = T.Login("owner", "O1");
            var cashier = T.Till("C1");
            var other = T.Till("C2", "pharmacist");     // takes the owner's return below
            var first = Sell(cashier, x, 4);                        // 100.00
            Sell(cashier, x, 2);                                    // 50.00
            Return(cashier, first, x);                              // -25.00
            var mine = Sell(T.Till("O1", "owner"), x, 1);           // 25.00 for the owner
            var cancelled = Sell(cashier, x, 1);
            owner.Ok($"bills/{cancelled["id"]}/cancel", new { reason = "no", return_to_stock = true });

            Assert.Equal(200, Put(owner, "commission/rates", new { user_id = cashier.UserId, rate_bps = 250 }).Status);
            var report = owner.Get($"commission?from={TestService.Date(0)}&to={TestService.Date(0)}").Body;
            JToken Row(int user) => report["staff"].Single(s => (int)s["user_id"] == user);
            Assert.Equal(17500, (long)Row(cashier.UserId)["sales_cents"]);
            Assert.Equal(5000, (long)Row(cashier.UserId)["returns_cents"]);
            Assert.Equal(12500, (long)Row(cashier.UserId)["net_cents"]);
            Assert.Equal(313, (long)Row(cashier.UserId)["commission_cents"]);       // 312.5
            Assert.Equal(2500, (long)Row(owner.UserId)["net_cents"]);
            Assert.Equal(0, (long)Row(owner.UserId)["commission_cents"]);

            var sales = owner.Get($"reports/sales?from={TestService.Date(0)}&to={TestService.Date(0)}").Body;
            Assert.Equal((long)sales["totals"]["net_cents"] - (long)sales["totals"]["returns_cents"],
                         report["staff"].Sum(s => (long)s["net_cents"]));
        }

        [Fact]
        public void A_target_stays_until_changed_and_the_dashboard_compares_month_and_day()
        {
            var x = T.Stock(qty: 10);
            var owner = T.Login("owner", "O1");
            var cashier = T.Till("C1");
            Sell(cashier, x, 4);
            var next = DateTime.Today.AddMonths(1).ToString("yyyy-MM", CultureInfo.InvariantCulture);
            var before = DateTime.Today.AddMonths(-2).ToString("yyyy-MM", CultureInfo.InvariantCulture);

            Assert.Equal(200, Put(owner, "targets", new { month = before, user_id = 0, amount_cents = 3100000 }).Status);
            Assert.Equal(200, Put(owner, "targets", new { month = Month, user_id = cashier.UserId, amount_cents = 500000 }).Status);
            Assert.Equal(3100000, (long)owner.Get("targets").Body["shop_cents"]);     // carried forward
            Assert.Equal(500000, (long)owner.Get("targets?month=" + next).Body["staff"].Single(s => (int)s["user_id"] == cashier.UserId)["target_cents"]);
            Assert.Equal(0, (long)owner.Get("targets?month=2000-01").Body["shop_cents"]);

            var t = owner.Get("reports/dashboard").Body["targets"];
            int days = DateTime.DaysInMonth(DateTime.Today.Year, DateTime.Today.Month);
            Assert.Equal(3100000, (long)t["month_target_cents"]);
            Assert.Equal(10000, (long)t["month_net_cents"]);
            Assert.Equal((long)Math.Round(3100000m / days, MidpointRounding.AwayFromZero), (long)t["today_target_cents"]);
            Assert.Equal(10000, (long)t["today_net_cents"]);
            Assert.Equal(1, T.Count($"SELECT COUNT(*) FROM audit_log WHERE action='target_set' AND entity_id={cashier.UserId}"));
        }

        [Fact]
        public void Only_the_owner_sets_and_reads_targets_and_bad_values_are_refused()
        {
            var cashier = T.Login("cashier", "C1");
            Assert.Equal(403, cashier.Get("targets").Status);
            Assert.Equal(403, cashier.Get("commission").Status);
            Assert.Equal(403, Put(cashier, "targets", new { user_id = 0, amount_cents = 1 }).Status);
            Assert.Equal(403, Put(cashier, "commission/rates", new { user_id = cashier.UserId, rate_bps = 10000 }).Status);
            Assert.Equal(403, cashier.Get("reports/non-moving").Status);
            var owner = T.Login("owner", "O1");
            Assert.Equal(400, Put(owner, "targets", new { user_id = 0, amount_cents = -1 }).Status);
            Assert.Equal(400, Put(owner, "targets", new { month = "July", user_id = 0, amount_cents = 1 }).Status);
            Assert.Equal(404, Put(owner, "targets", new { user_id = 999, amount_cents = 1 }).Status);
            Assert.Equal(400, Put(owner, "commission/rates", new { user_id = cashier.UserId, rate_bps = 10001 }).Status);
            Assert.Equal(404, Put(owner, "commission/rates", new { user_id = 999, rate_bps = 1 }).Status);
            Assert.Equal(400, owner.Get("commission?from=2026-12-31&to=2026-01-01").Status);
        }

        [Fact]
        public void Non_moving_items_are_those_in_stock_and_unsold_for_the_set_days_valued_at_cost()
        {
            var owner = T.Login("owner", "O1");
            var sold = T.Stock(qty: 10);
            var never = T.Stock(qty: 10, cost: 3000);
            var old = T.Stock(qty: 10, cost: 1000);
            var gone = T.Stock(qty: 1);
            var inactive = T.Stock(qty: 5);
            var till = T.Till("C1");
            Sell(till, sold);
            Sell(till, gone);
            var long_ago = Sell(till, old);
            T.Sql($"UPDATE bills SET paid_at=strftime('%Y-%m-%dT%H:%M:%fZ','now','-100 days') WHERE id={long_ago["id"]}");
            T.Sql($"UPDATE items SET active=0 WHERE id={inactive.Item}");

            var card = owner.Get("reports/dashboard").Body["non_moving"];
            Assert.Equal(90, (int)card["days"]);
            Assert.Equal(2, (int)card["count"]);
            Assert.Equal(39000, (long)card["value_cents"]);              // 10 x 30.00 + 9 x 10.00
            Assert.Equal(new[] { never.Item, old.Item }, card["items"].Select(i => (int)i["item_id"]));
            Assert.Null((string)card["items"][0]["last_sold"]);
            Assert.Equal(TestService.Date(-100), (string)card["items"][1]["last_sold"]);

            Put(owner, "settings/non_moving_days", new { value = "120" });
            Assert.Equal(1, (int)owner.Get("reports/non-moving").Body["count"]);
        }

        [Fact]
        public void The_dashboard_card_shows_ten_and_counts_all()
        {
            for (int i = 0; i < 12; i++) T.Stock(qty: 1, cost: 100 + i);
            var owner = T.Login("owner", "O1");
            var card = owner.Get("reports/dashboard").Body["non_moving"];
            Assert.Equal(10, card["items"].Count());
            Assert.Equal(12, (int)card["count"]);
            Assert.Equal(111, (long)card["items"][0]["value_cents"]);
            Assert.Equal(12, owner.Get("reports/non-moving").Body["items"].Count());
        }
    }
}
