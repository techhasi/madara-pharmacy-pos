using System;
using System.Linq;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using Xunit;
using static Madara.Tests.TestService;

namespace Madara.Tests
{
    /// <summary>US-23: points earned, spent and reversed; the ledger is the balance.</summary>
    public sealed class LoyaltyTests : IDisposable
    {
        private readonly TestService _t = new TestService();
        public void Dispose() => _t.Dispose();

        /// <summary>1 point for every Rs 10.00, each worth 50 cents.</summary>
        private void On(long per = 1000, long value = 50)
        {
            var owner = _t.Login("owner", "O9");
            Assert.Equal(200, owner.Send("PUT", "/api/v1/settings/loyalty_cents_per_point", new { value = per.ToString() }).Status);
            Assert.Equal(200, owner.Send("PUT", "/api/v1/settings/loyalty_point_value_cents", new { value = value.ToString() }).Status);
        }

        private long Points(int id)
        {
            long ledger = _t.Count($"SELECT COALESCE(SUM(points),0) FROM loyalty_ledger WHERE customer_id={id}");
            Assert.Equal(ledger, _t.Count($"SELECT loyalty_points FROM customers WHERE id={id}"));
            return ledger;
        }

        private JObject Sell(Session till, (int Item, int Batch) x, int? customer, int qty, long cents)
            => till.Ok("bills", new { slip_id = CustomerTests.Slip(_t, x, qty, customer), payments = Cash(cents) });

        private Reply Redeem(Session till, (int Item, int Batch) x, int customer, int qty, int points, long cents, string pin = null)
            => till.Post("bills", new
            {
                slip_id = CustomerTests.Slip(_t, x, qty, customer), discount_type = "loyalty", discount_value = points,
                override_username = pin == null ? null : "owner", override_pin = pin, payments = Cash(cents)
            });

        [Fact] public void Off_until_the_owner_sets_it()
        {
            var x = _t.Stock(qty: 20);
            int id = CustomerTests.Customer(_t);
            var till = _t.Till("C1");
            Sell(till, x, id, 4, 10000);
            Assert.Equal(0, Points(id));
            var off = Redeem(till, x, id, 1, 1, 2500);
            Assert.Equal((422, "loyalty_off"), (off.Status, off.Code));
        }

        [Fact] public void Earned_on_money_paid_now_by_a_retail_customer_only()
        {
            On();
            var x = _t.Stock(qty: 40);
            int id = CustomerTests.Customer(_t, limit: 100000);
            var till = _t.Till("O1", "owner");
            Sell(till, x, id, 3, 8000);                     // net 75.00, change back: floor(7500/1000)
            Assert.Equal(7, Points(id));
            till.Ok("bills", new { slip_id = CustomerTests.Slip(_t, x, 2, id), payments = new object[] { new { method = "cash", amount_cents = 1500 }, new { method = "credit", amount_cents = 3500 } } });
            Assert.Equal(8, Points(id));                    // only the 15.00 paid now
            till.Ok("bills", new { slip_id = CustomerTests.Slip(_t, x, 2, id, wholesale: true), payments = Cash(5000) });
            Assert.Equal(8, Points(id));
            Sell(till, x, null, 4, 10000);
            Assert.Equal(8, Points(id));
        }

        [Fact] public void Spent_as_a_discount_under_the_owners_limit_and_never_above_what_is_held_or_the_bill()
        {
            On(value: 100);
            var x = _t.Stock(qty: 100);
            int id = CustomerTests.Customer(_t);
            var till = _t.Till("C1");
            Sell(till, x, id, 20, 50000);
            Assert.Equal(50, Points(id));

            var preview = till.Ok($"customers/{id}/loyalty/redeem-preview", new { gross_cents = 2500, points = 1000 });
            Assert.Equal((50L, 25L, 25L, 2500L), ((long)preview["balance_points"], (long)preview["max_points"], (long)preview["points"], (long)preview["discount_cents"]));
            Assert.Equal("not_enough_points", Redeem(till, x, id, 40, 51, 100000).Code);
            Assert.Equal("too_many_points", Redeem(till, x, id, 1, 26, 2500).Code);
            // 5% of 200.00 is 10.00; more needs the owner
            var over = Redeem(till, x, id, 8, 11, 20000);
            Assert.Equal((422, "discount_override_required"), (over.Status, over.Code));
            Assert.Equal(201, Redeem(till, x, id, 8, 11, 20000, "1111").Status);
            Assert.Equal(1, _t.Count("SELECT COUNT(*) FROM bills WHERE discount_type='loyalty' AND discount_value=11 AND net_cents=18900"));
            Assert.Equal(50 - 11 + 18, Points(id));         // and earns on the 189.00 paid
        }

        [Fact] public void Two_counters_cannot_spend_the_same_points()
        {
            On(value: 100);
            var x = _t.Stock(qty: 100);
            int id = CustomerTests.Customer(_t);
            var tills = new[] { _t.Till("C1"), _t.Till("O1", "owner") };
            Sell(tills[0], x, id, 4, 10000);                // 10 points
            _t.Sql("UPDATE settings SET value='100000' WHERE key='loyalty_cents_per_point'");
            var slips = tills.Select(_ => CustomerTests.Slip(_t, x, 10, id)).ToArray();
            var replies = Enumerable.Range(0, 2).Select(i => Task.Run(() => tills[i].Post("bills", new
            { slip_id = slips[i], discount_type = "loyalty", discount_value = 10, payments = Cash(25000) }))).ToArray().Select(t => t.Result).ToArray();
            Assert.Equal(1, replies.Count(r => r.Status == 201));
            Assert.Equal("not_enough_points", replies.Single(r => r.Status == 409).Code);
            Assert.Equal(0, Points(id));
        }

        [Theory]
        [InlineData(2, 1000, new[] { 1, 1 }, new[] { 2000, 2000 })]        // 50.00 less 10.00: 20.00 and 5 points each
        [InlineData(3, 1000, new[] { 1, 1, 1 }, new[] { 2166, 2167, 2167 })]    // 65.00 does not divide by three
        [InlineData(3, 1000, new[] { 3 }, new[] { 6500 })]
        public void A_return_gives_back_points_or_money_for_their_share_never_both(int qty, int off, int[] parts, int[] money)
        {
            On(value: 100);
            var x = _t.Stock(qty: 100);
            int id = CustomerTests.Customer(_t);
            var till = _t.Till("O1", "owner");
            Sell(till, x, id, 20, 50000);                   // 50 points
            long cash = qty * 2500 - off;
            var bill = Redeem(till, x, id, qty, off / 100, cash, "1111");
            Assert.Equal(201, bill.Status);
            long given = 0;
            for (int i = 0; i < parts.Length; i++)
            {
                var note = till.Ok("credit-notes", new
                {
                    original_bill_id = (int)bill.Body["id"], reason = "back",
                    lines = new[] { new { item_id = x.Item, batch_id = x.Batch, qty = parts[i], unit_price_cents = 2500, return_stock = true } }
                });
                Assert.Equal(money[i], (long)note["total_cents"]);
                // the lines the profit report adds up come to the same as the note
                Assert.Equal(money[i], _t.Count($"SELECT SUM(qty*unit_price_cents) FROM credit_note_lines WHERE credit_note_id={note["id"]}"));
                Assert.True(till.Post($"credit-notes/{note["id"]}/refunds", new { amount_cents = money[i], request_id = Guid.NewGuid() }).Status < 300);
                given += money[i];
            }
            Assert.Equal(cash, given);                      // the money received, not a cent more
            Assert.Equal(50, Points(id));                   // and the points as before the bill
        }

        [Fact] public void A_cancel_reverses_all_and_returns_reverse_their_share()
        {
            On(value: 100);
            var x = _t.Stock(qty: 100);
            int id = CustomerTests.Customer(_t);
            var till = _t.Till("O1", "owner");
            Sell(till, x, id, 20, 50000);                   // 50 points
            var bill = Redeem(till, x, id, 8, 10, 20000);  // uses 10, earns 19 on 190.00
            Assert.Equal(201, bill.Status);
            Assert.Equal(59, Points(id));
            till.Ok($"bills/{bill.Body["id"]}/cancel", new { reason = "r", return_to_stock = true });
            Assert.Equal(50, Points(id));

            var second = Redeem(till, x, id, 8, 10, 20000);
            void Return(int qty) => till.Ok("credit-notes", new
            {
                original_bill_id = (int)second.Body["id"], reason = "back",
                lines = new[] { new { item_id = x.Item, batch_id = x.Batch, qty, unit_price_cents = 2500, return_stock = true } }
            });
            Return(2);                                      // a quarter: 4 of 19 earned, 2 of 10 spent
            Assert.Equal(59 - 4 + 2, Points(id));
            Return(3);
            Assert.Equal(59 - 11 + 6, Points(id));
            Return(3);                                      // all returned: as before the bill
            Assert.Equal(50, Points(id));
            Assert.True(_t.Count("SELECT COUNT(*) FROM loyalty_ledger WHERE type LIKE '%reversal' AND credit_note_id IS NOT NULL") >= 6);
        }
    }
}
