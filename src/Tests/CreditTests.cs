using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using Xunit;
using static Madara.Tests.TestService;

namespace Madara.Tests
{
    /// <summary>US-24: pay later accounts, their limit, settlements, reversals and statements.</summary>
    public sealed class CreditTests : IDisposable
    {
        private readonly TestService _t = new TestService();
        public void Dispose() => _t.Dispose();

        private static object[] Credit(long cents) => new object[] { new { method = "credit", amount_cents = cents } };
        private int Slip((int Item, int Batch) x, int customer, int qty = 1) => CustomerTests.Slip(_t, x, qty, customer);
        private JObject Sell(Session till, (int Item, int Batch) x, int customer, int qty = 1)
            => till.Ok("bills", new { slip_id = Slip(x, customer, qty), payments = Credit(2500 * qty) });

        private static long Balance(Session s, int id) => (long)s.Get("customers/" + id).Body["balance_cents"];
        private long Ledger(int id) => _t.Count($"SELECT COALESCE(SUM(amount_cents),0) FROM customer_ledger WHERE customer_id={id}");

        private static Reply Pay(Session s, int id, long cents, string method = "cash", string requestId = null)
            => s.Post($"customers/{id}/payments", new { amount_cents = cents, method, cheque_no = "123456", bank = "BOC", card_company = "Visa", request_id = requestId ?? Guid.NewGuid().ToString() });

        private JObject Return(Session till, JObject bill, (int Item, int Batch) x, int qty = 1)
            => till.Ok("credit-notes", new
            {
                original_bill_id = (int)bill["id"], reason = "back",
                lines = new[] { new { item_id = x.Item, batch_id = x.Batch, qty, unit_price_cents = 2500, return_stock = true } }
            });

        private static JToken Seen(Session s, JToken note) => s.Get("credit-notes?cn_no=" + note["cn_no"]).Body;

        [Fact] public void Pay_later_needs_a_customer_who_is_allowed_and_within_the_limit()
        {
            var x = _t.Stock(qty: 20);
            var till = _t.Till("C1");
            var nobody = till.Post("bills", new { slip_id = CustomerTests.Slip(_t, x), payments = Credit(2500) });
            Assert.Equal((400, "customer_required"), (nobody.Status, nobody.Code));
            int plain = CustomerTests.Customer(_t, "Plain", "0700000001");
            var refused = till.Post("bills", new { slip_id = Slip(x, plain), payments = Credit(2500) });
            Assert.Equal((400, "credit_not_allowed"), (refused.Status, refused.Code));

            int family = CustomerTests.Customer(_t, "Family", "0700000002", limit: 6000);
            Sell(till, x, family, 2);
            var over = till.Post("bills", new { slip_id = Slip(x, family), payments = Credit(2500) });
            Assert.Equal((409, "credit_limit"), (over.Status, over.Code));
            Assert.Contains("owes Rs 50.00, limit Rs 60.00", over.Body.ToString());
            // the part over the limit paid in cash goes through; pay later never gives change
            var change = till.Post("bills", new { slip_id = Slip(x, family), payments = new object[] { new { method = "cash", amount_cents = 2500 }, new { method = "credit", amount_cents = 1000 } } });
            Assert.Equal((422, "overpaid"), (change.Status, change.Code));
            till.Ok("bills", new { slip_id = Slip(x, family), payments = new object[] { new { method = "cash", amount_cents = 1500 }, new { method = "credit", amount_cents = 1000 } } });
            Assert.Equal(6000, Balance(till, family));
            Assert.Equal(2, _t.Count("SELECT COUNT(*) FROM bills"));
            Assert.Equal(17, _t.Remaining(x));

            var owner = _t.Login("owner", "O1");
            var noLimit = CustomerTests.Put(owner, plain, new { credit_allowed = true });
            Assert.Equal((400, "limit_required"), (noLimit.Status, noLimit.Code));
        }

        [Fact] public void Two_counters_cannot_take_one_customer_over_the_limit()
        {
            var x = _t.Stock(qty: 20);
            int id = CustomerTests.Customer(_t, limit: 2500);
            var tills = new[] { _t.Till("C1"), _t.Till("O1", "owner") };
            var slips = new[] { Slip(x, id), Slip(x, id) };
            for (int round = 0; round < 3; round++)
            {
                var replies = Enumerable.Range(0, 2).Select(i => Task.Run(() => tills[i].Post("bills", new { slip_id = slips[i], payments = Credit(2500) })))
                    .ToArray().Select(t => t.Result).ToArray();
                Assert.Equal(1, replies.Count(r => r.Status == 201));
                Assert.Equal("credit_limit", replies.Single(r => r.Status == 409).Code);
                Assert.Equal(2500, Ledger(id));
                Assert.Equal(201, Pay(tills[0], id, 2500).Status);
                int loser = Array.FindIndex(replies, r => r.Status != 201);
                slips[1 - loser] = Slip(x, id);
            }
        }

        [Fact] public void Settlement_lowers_the_balance_and_cash_counts_in_the_shift()
        {
            var x = _t.Stock(qty: 20);
            int id = CustomerTests.Customer(_t, limit: 100000);
            var till = _t.Till("C1");
            Sell(till, x, id, 4);                          // Rs 100.00 owed

            var tooMuch = Pay(till, id, 10001);
            Assert.Equal((409, "over_payment"), (tooMuch.Status, tooMuch.Code));
            string once = Guid.NewGuid().ToString();
            Assert.Equal(201, Pay(till, id, 3000, "cash", once).Status);
            Assert.Equal(201, Pay(till, id, 3000, "cash", once).Status);      // a retry records nothing more
            Assert.Equal("request_reused", Pay(till, id, 100, "cash", once).Code);
            Assert.Equal(201, Pay(till, id, 2000, "cheque").Status);
            Assert.Equal(201, Pay(till, id, 1000, "card").Status);
            Assert.Equal(201, Pay(till, id, 500, "transfer").Status);
            Assert.Equal(3500, Balance(till, id));
            Assert.Equal(1, _t.Count("SELECT COUNT(*) FROM customer_payments WHERE cheque_no='123456' AND bank='BOC' AND cheque_date IS NOT NULL AND shift_id IS NOT NULL"));
            Assert.Equal(1, _t.Count("SELECT COUNT(*) FROM customer_payments WHERE card_company='Visa'"));

            var closed = till.Ok($"shifts/{_t.Count("SELECT id FROM shifts")}/close", new { counted_cash_cents = 3000 });
            Assert.Equal((3000L, 0L), ((long)closed["expected_cash_cents"], (long)closed["variance_cents"]));

            Assert.Equal("shift_required", Pay(till, id, 100).Code);       // no drawer to put cash in
            Assert.Equal(201, Pay(till, id, 100, "transfer").Status);
            Assert.Equal(403, Pay(_t.Login("assistant", "A1"), id, 100).Status);
            Assert.Equal(403, _t.Login("assistant", "A1").Get($"customers/{id}/statement").Status);
            Assert.Equal(400, till.Post($"customers/{id}/payments", new { amount_cents = 100, method = "cash" }).Status);
            var pan = till.Post($"customers/{id}/payments", new { amount_cents = 100, method = "card", card_company = "Visa", reference = "4111 1111 1111 1111", request_id = Guid.NewGuid() });
            Assert.Equal("card_number_rejected", pan.Code);
        }

        [Fact] public void Two_settlements_at_once_cannot_overpay()
        {
            var x = _t.Stock(qty: 5);
            int id = CustomerTests.Customer(_t, limit: 100000);
            var tills = new[] { _t.Till("C1"), _t.Till("O1", "owner") };
            Sell(tills[0], x, id);
            var replies = tills.Select(till => Task.Run(() => Pay(till, id, 2500))).ToArray().Select(t => t.Result).ToArray();
            Assert.Equal(1, replies.Count(r => r.Status == 201));
            Assert.Equal(0, Ledger(id));
            Assert.Equal(1, _t.Count("SELECT COUNT(*) FROM cash_movements"));
        }

        [Fact] public void Cancelling_a_bill_takes_its_pay_later_part_off_the_account()
        {
            var x = _t.Stock(qty: 20);
            int id = CustomerTests.Customer(_t, limit: 100000);
            var till = _t.Till("C1");
            var owner = _t.Till("O1", "owner");
            Sell(till, x, id);                             // another bill that stays
            var bill = till.Ok("bills", new { slip_id = Slip(x, id, 2), payments = new object[] { new { method = "cash", amount_cents = 1000 }, new { method = "credit", amount_cents = 4000 } } });
            var cancel = owner.Ok($"bills/{bill["id"]}/cancel", new { reason = "wrong", return_to_stock = true });
            Assert.Equal(4000, (long)cancel["account_reversed_cents"]);
            Assert.Equal(2500, Balance(till, id));
            var note = Seen(till, cancel["credit_note"]);
            Assert.Equal((4000L, 1000L, 1000L, 0L), ((long)note["applied_cents"], (long)note["balance_cents"], (long)note["refundable_cents"], (long)Seen(owner, cancel["credit_note"])["applied_cents"] - 4000));

            // already settled: the account never goes below zero, the rest stays on the note
            var paid = Sell(till, x, id);
            Assert.Equal(201, Pay(till, id, 4000).Status);      // 1000 left owing
            var second = owner.Ok($"bills/{paid["id"]}/cancel", new { reason = "wrong", return_to_stock = true });
            Assert.Equal(1000, (long)second["account_reversed_cents"]);
            Assert.Equal(0, Balance(till, id));
            var left = Seen(till, second["credit_note"]);
            Assert.Equal((1500L, 0L), ((long)left["balance_cents"], (long)left["refundable_cents"]));     // no cash for a pay later bill
        }

        [Fact] public void A_return_on_a_pay_later_bill_can_be_applied_to_the_account_instead_of_cash()
        {
            var x = _t.Stock(qty: 20);
            int id = CustomerTests.Customer(_t, limit: 100000);
            var till = _t.Till("C1");
            var bill = Sell(till, x, id, 3);
            var note = Return(till, bill, x, 2);
            var seen = Seen(till, note);
            Assert.Equal((5000L, 0L, 5000L), ((long)seen["balance_cents"], (long)seen["refundable_cents"], (long)seen["can_apply_cents"]));
            Assert.Equal(403, _t.Login("assistant", "A1").Post($"credit-notes/{note["id"]}/apply-to-account").Status);

            var replies = new[] { till, _t.Till("O1", "owner") }.Select(s => Task.Run(() => s.Post($"credit-notes/{note["id"]}/apply-to-account"))).ToArray().Select(t => t.Result).ToArray();
            Assert.Equal(1, replies.Count(r => r.Status == 200));
            Assert.Equal("nothing_to_apply", replies.Single(r => r.Status == 409).Code);
            Assert.Equal(2500, Balance(till, id));
            Assert.Equal((0L, 5000L), ((long)Seen(till, note)["balance_cents"], (long)Seen(till, note)["applied_cents"]));
            Assert.Equal("over_refund", till.Post($"credit-notes/{note["id"]}/refunds", new { amount_cents = 1, request_id = Guid.NewGuid() }).Code);

            // a cash bill's note goes to no account
            var cash = till.Ok("bills", new { slip_id = Slip(x, id), payments = Cash(2500) });
            Assert.Equal(0, (long)Seen(till, Return(till, cash, x))["can_apply_cents"]);
        }

        [Fact] public void Cash_back_and_the_account_together_never_exceed_the_bill()
        {
            var x = _t.Stock(qty: 20);
            int id = CustomerTests.Customer(_t, limit: 100000);
            var till = _t.Till("O1", "owner");
            // gross 100.00 less 5%: net 95.00, 50.00 cash and 45.00 on the account
            var bill = till.Ok("bills", new
            {
                slip_id = Slip(x, id, 4), discount_type = "percent", discount_value = 500,
                payments = new object[] { new { method = "cash", amount_cents = 5000 }, new { method = "credit", amount_cents = 4500 } }
            });
            Sell(till, x, id, 2);                           // owes 50.00 more, so the whole 95.00 fits on the account
            var note = Return(till, bill, x, 4);            // credited at the line price, 100.00 (OQ-98)
            Assert.Equal(200, till.Post($"credit-notes/{note["id"]}/apply-to-account").Status);
            var seen = Seen(till, note);
            Assert.Equal((9500L, 0L), ((long)seen["applied_cents"], (long)seen["refundable_cents"]));
            Assert.Equal("refund_exceeds_received", till.Post($"credit-notes/{note["id"]}/refunds", new { amount_cents = 500, request_id = Guid.NewGuid() }).Code);
            Assert.Equal(0, _t.Count("SELECT COUNT(*) FROM cash_movements WHERE credit_note_id IS NOT NULL"));
        }

        [Fact] public void A_second_cheque_of_the_same_amount_is_recorded_and_an_id_is_never_taken_for_another()
        {
            var x = _t.Stock(qty: 20);
            int id = CustomerTests.Customer(_t, limit: 100000);
            var till = _t.Till("C1");
            Sell(till, x, id, 4);                           // 100.00
            Reply Cheque(string no, string requestId) => till.Post($"customers/{id}/payments",
                new { amount_cents = 2500, method = "cheque", cheque_no = no, bank = "BOC", request_id = requestId });
            string first = Guid.NewGuid().ToString();
            Assert.True(Cheque("111111", first).Status < 300);
            Assert.True(Cheque("111111", first).Status < 300);                  // the same one sent again
            Assert.Equal("request_reused", Cheque("222222", first).Code);       // never swallowed as a repeat
            Assert.True(Cheque("222222", Guid.NewGuid().ToString()).Status < 300);
            Assert.Equal(2, _t.Count("SELECT COUNT(*) FROM customer_payments"));
            Assert.Equal(5000, Balance(till, id));
        }

        [Fact] public void A_statement_opens_lists_and_closes_over_a_period()
        {
            var x = _t.Stock(qty: 20);
            int id = CustomerTests.Customer(_t, limit: 100000);
            var till = _t.Till("C1");
            var old = Sell(till, x, id, 2);
            _t.Sql($"UPDATE customer_ledger SET at=datetime('now','-40 days')");
            var bill = Sell(till, x, id);
            Assert.Equal(201, Pay(till, id, 3000).Status);
            Assert.Equal(200, till.Post($"credit-notes/{Return(till, bill, x)["id"]}/apply-to-account").Status);

            var s = till.Get($"customers/{id}/statement?from={Date(-7)}&to={Date(0)}").Body;
            Assert.Equal((5000L, 2000L), ((long)s["opening_cents"], (long)s["closing_cents"]));
            Assert.Equal(new[] { "bill", "payment", "return" }, s["entries"].Select(e => (string)e["type"]));
            Assert.Equal(new[] { 7500L, 4500L, 2000L }, s["entries"].Select(e => (long)e["balance_cents"]));
            Assert.Equal((string)bill["bill_no"], (string)s["entries"][0]["number"]);
            Assert.StartsWith("CP", (string)s["entries"][1]["number"]);
            Assert.Equal(400, till.Get($"customers/{id}/statement?from=2026-13-01").Status);
        }

        [Fact] public void The_balance_is_the_sum_of_the_ledger_over_random_sequences()
        {
            var x = _t.Stock(qty: 500);
            var random = new Random(24);
            int id = CustomerTests.Customer(_t, limit: 20000);
            var till = _t.Till("O1", "owner");
            var open = new List<JObject>();
            for (int i = 0; i < 40; i++)
            {
                long before = Ledger(id);
                switch (random.Next(4))
                {
                    case 0:
                        int qty = random.Next(1, 4);
                        var r = till.Post("bills", new { slip_id = Slip(x, id, qty), payments = Credit(2500 * qty) });
                        Assert.Equal(before + 2500 * qty <= 20000 ? 201 : 409, r.Status);
                        if (r.Status == 201) open.Add(r.Body);
                        break;
                    case 1:
                        long amount = random.Next(1, 9000);
                        Assert.Equal(amount <= before ? 201 : 409, Pay(till, id, amount).Status);
                        break;
                    case 2:
                        if (open.Count == 0) continue;
                        var cancelled = open[random.Next(open.Count)];
                        open.Remove(cancelled);
                        till.Ok($"bills/{cancelled["id"]}/cancel", new { reason = "r", return_to_stock = true });
                        break;
                    default:
                        if (open.Count == 0) continue;
                        var returned = open[random.Next(open.Count)];
                        open.Remove(returned);
                        till.Post($"credit-notes/{Return(till, returned, x)["id"]}/apply-to-account");
                        break;
                }
                Assert.InRange(Ledger(id), 0, 20000);
                Assert.Equal(Ledger(id), Balance(till, id));
                Assert.Equal(Ledger(id), (long)till.Get($"customers/{id}/statement").Body["closing_cents"]);
            }
        }

        [Fact] public void Old_pay_later_bills_without_a_customer_stay_and_are_counted_apart()
        {
            var x = _t.Stock(qty: 5);
            var till = _t.Till("C1");
            var bill = till.Ok("bills", new { slip_id = CustomerTests.Slip(_t, x), payments = Cash(2500) });
            _t.Sql($"UPDATE bill_payments SET method='credit' WHERE bill_id={bill["id"]}");      // as Release 1 saved them
            var accounts = till.Get("customers/search?accounts=true").Body;
            Assert.Equal((2500L, 1, 0), ((long)accounts["no_account_cents"], (int)accounts["no_account_bills"], (int)accounts["total"]));
            Assert.Equal(200, till.Get("bills/" + bill["id"]).Status);
        }
    }
}
