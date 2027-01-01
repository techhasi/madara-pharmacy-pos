using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using Xunit;
using static Madara.Tests.TestService;

namespace Madara.Tests
{
    /// <summary>Card companies, cash refunds against credit notes, and looking a bill up (owner, 2026-12-30).</summary>
    public sealed class CardAndRefundTests : IDisposable
    {
        private readonly TestService _t = new TestService();
        public void Dispose() => _t.Dispose();

        private int Slip((int Item, int Batch) x, int qty = 1, int? customer = null)
            => (int)_t.Login("assistant", "A1").Ok("slips", new { lines = new[] { Line(x, qty) }, customer_id = customer })["id"];

        private static object Pay(int slip, string method, long cents, string company = null)
            => new { slip_id = slip, payments = new[] { new { method, amount_cents = cents, card_company = company } } };

        /// <summary>A credit note for two units (Rs 50.00) returned from a cash bill.</summary>
        private JObject Note(Session till)
        {
            var x = _t.Stock();
            var bill = till.Ok("bills", Pay(Slip(x, 2), "cash", 5000));
            return till.Ok("credit-notes", new
            {
                original_bill_id = (int)bill["id"], reason = "back",
                lines = new[] { new { item_id = x.Item, batch_id = x.Batch, qty = 2, unit_price_cents = 2500, return_stock = true } }
            });
        }

        private static Reply Refund(Session s, JObject note, long cents, string requestId = null)
            => s.Post($"credit-notes/{note["id"]}/refunds", new { amount_cents = cents, request_id = requestId ?? Guid.NewGuid().ToString() });

        /// <summary>A note for one unit (Rs 25.00) against a bill.</summary>
        private static JObject ReturnOne(Session till, JObject bill, (int Item, int Batch) x)
            => till.Ok("credit-notes", new
            {
                original_bill_id = (int)bill["id"], reason = "back",
                lines = new[] { new { item_id = x.Item, batch_id = x.Batch, qty = 1, unit_price_cents = 2500, return_stock = true } }
            });

        private static JToken Seen(Session s, JObject note) => s.Get("credit-notes?cn_no=" + note["cn_no"]).Body;

        [Fact] public void A_cash_refund_never_exceeds_the_cash_the_bill_received()
        {
            var x = _t.Stock();
            var till = _t.Till("C1");
            // pay later needs a customer account since release 2 (US-24)
            int family = CustomerTests.Customer(_t, limit: 100000);
            var onCredit = till.Ok("bills", Pay(Slip(x, customer: family), "credit", 2500));
            var owed = ReturnOne(till, onCredit, x);
            var none = Refund(till, owed, 1);
            Assert.Equal(409, none.Status);
            Assert.Equal("refund_exceeds_received", none.Code);
            Assert.Contains("received Rs 0.00 in payments", none.Body.ToString());
            Assert.Equal(0, (long)Seen(till, owed)["refundable_cents"]);
            Assert.Equal(2500, (long)Seen(till, owed)["balance_cents"]);     // the note keeps its value

            // owner, OQ-99: money paid by card is never handed back in cash, alone or with pay later
            var byCard = till.Ok("bills", Pay(Slip(x), "card", 2500, "Visa"));
            var carded = ReturnOne(till, byCard, x);
            var refused = Refund(till, carded, 1);
            Assert.Equal((409, "refund_exceeds_received"), (refused.Status, refused.Code));
            Assert.Contains("No cash refund on money paid by card or pay later.", refused.Body.ToString());
            Assert.Equal((0L, 2500L), ((long)Seen(till, carded)["refundable_cents"], (long)Seen(till, carded)["balance_cents"]));
            var both = till.Ok("bills", new
            {
                slip_id = Slip(x, customer: family),
                payments = new object[] { new { method = "card", amount_cents = 1500, card_company = "Visa" }, new { method = "credit", amount_cents = 1000 } }
            });
            Assert.Equal("refund_exceeds_received", Refund(till, ReturnOne(till, both, x), 1).Code);

            // part cash, part credit: Rs 30.00 received in cash, shared by both notes of the bill
            var part = till.Ok("bills", new
            {
                slip_id = Slip(x, 2, family),
                payments = new object[] { new { method = "cash", amount_cents = 3000 }, new { method = "credit", amount_cents = 2000 } }
            });
            JObject first = ReturnOne(till, part, x), second = ReturnOne(till, part, x);
            Assert.Equal(201, Refund(till, first, 2500).Status);
            Assert.Equal(500, (long)Seen(till, second)["refundable_cents"]);
            Assert.Contains("Rs 25.00 of it has been refunded", (string)Seen(till, second)["cap_reason"]);
            Assert.Equal("refund_exceeds_received", Refund(till, second, 501).Code);
            Assert.Equal(201, Refund(till, second, 500).Status);

            // change handed back was never received
            var cash = till.Ok("bills", Pay(Slip(x), "cash", 10000));
            Assert.Equal(2500, (long)Seen(till, ReturnOne(till, cash, x))["refundable_cents"]);
        }

        [Fact] public void A_bill_cheque_marked_not_paid_gives_no_cash_back()
        {
            var x = _t.Stock();
            var till = _t.Till("C1");
            var bill = till.Ok("bills", new { slip_id = Slip(x), payments = new[] { new { method = "cheque", amount_cents = 2500, reference = "BNC1" } } });
            var owner = _t.Login("owner");
            int cheque = (int)owner.Get("cheques").Body["cheques"].Single(c => (string)c["cheque_no"] == "BNC1")["id"];
            var note = ReturnOne(till, bill, x);
            Assert.Equal(2500, (long)Seen(till, note)["refundable_cents"]);          // a cheque not yet bounced counts

            owner.Ok($"cheques/{cheque}/status", new { status = "bounced", note = "no funds" });   // "Not paid", OQ-151
            Assert.Equal(0, (long)Seen(till, note)["refundable_cents"]);
            Assert.Equal("refund_exceeds_received", Refund(till, note, 1).Code);
        }

        [Fact] public void A_split_bill_gives_back_only_its_cash_part()
        {
            var x = _t.Stock();
            var till = _t.Till("C1");
            var bill = till.Ok("bills", new
            {
                slip_id = Slip(x, 2),
                payments = new object[] { new { method = "card", amount_cents = 4000, card_company = "Visa" }, new { method = "cash", amount_cents = 2000 } }
            });
            var note = till.Ok("credit-notes", new
            {
                original_bill_id = (int)bill["id"], reason = "back",
                lines = new[] { new { item_id = x.Item, batch_id = x.Batch, qty = 2, unit_price_cents = 2500, return_stock = true } }
            });
            Assert.Equal(1000, (long)Seen(till, note)["refundable_cents"]);         // 20.00 cash less 10.00 change
            Assert.Equal("refund_exceeds_received", Refund(till, note, 1001).Code);
            Assert.Equal(201, Refund(till, note, 1000).Status);
        }

        [Fact] public void A_cancelled_card_bill_gives_no_cash_back()
        {
            var x = _t.Stock();
            var till = _t.Till("C1");
            var owner = _t.Till("O1", "owner");
            var bill = till.Ok("bills", Pay(Slip(x), "card", 2500, "Visa"));
            var note = owner.Ok($"bills/{bill["id"]}/cancel", new { reason = "wrong", return_to_stock = true })["credit_note"].ToObject<JObject>();
            foreach (var who in new[] { till, owner })
                Assert.Equal("refund_exceeds_received", Refund(who, note, 1).Code);
            Assert.Equal(0, _t.Count("SELECT COUNT(*) FROM cash_movements"));
        }

        [Fact] public void A_note_without_the_bill_is_issued_but_never_refunded_in_cash()
        {
            var x = _t.Stock();
            var till = _t.Till("C1");
            var owner = _t.Till("O1", "owner");
            var note = owner.Ok("credit-notes", new
            {
                reason = "no receipt", lines = new[] { new { item_id = x.Item, batch_id = x.Batch, qty = 1, unit_price_cents = 2500, return_stock = false } }
            });
            var seen = Seen(till, note);
            Assert.Equal((2500L, 0L), ((long)seen["balance_cents"], (long)seen["refundable_cents"]));
            Assert.Null((string)seen["warning"]);
            foreach (var who in new[] { till, owner })
            {
                var refused = Refund(who, note, 1);
                Assert.Equal((409, "refund_needs_bill"), (refused.Status, refused.Code));
                Assert.Contains("No cash refund without the bill. The credit note can be used later.", refused.Body.ToString());
            }
            Assert.Equal(0, _t.Count("SELECT COUNT(*) FROM cash_movements"));
            Assert.Equal(201, Refund(till, Note(till), 2500).Status);       // with the bill it is refunded as before
        }

        [Fact] public void A_note_from_before_refund_tracking_is_for_the_owner_to_refund()
        {
            var till = _t.Till("C1");
            var owner = _t.Till("O1", "owner");
            // as an earlier version stored it: the note without the refund-tracking mark
            var bill = till.Ok("bills", Pay(Slip(_t.Stock(), 2), "cash", 5000));
            _t.Sql($@"INSERT INTO credit_notes(id,cn_no,original_bill_id,reason,total_cents,status,issued_by)
                      VALUES(900,'CN000900',{bill["id"]},'old',5000,'open',{till.UserId})");
            var old = JObject.Parse("{\"id\":900,\"cn_no\":\"CN000900\"}");

            Assert.Contains("before refund tracking", (string)Seen(till, old)["warning"]);
            Assert.Equal(0, (long)Seen(till, old)["refundable_cents"]);
            Assert.Equal(403, Refund(till, old, 100).Status);
            Assert.Equal(5000, (long)Seen(owner, old)["refundable_cents"]);
            Assert.Equal(201, Refund(owner, old, 100).Status);
            Assert.Equal(403, Refund(till, old, 100).Status);      // still the owner's after a first refund
            Assert.Equal(1, _t.Count("SELECT COUNT(*) FROM cash_movements"));
        }

        [Fact] public void A_repeated_refund_request_records_once()
        {
            var till = _t.Till("C1");
            var note = Note(till);
            string id = Guid.NewGuid().ToString();
            Assert.Equal(201, Refund(till, note, 5000, id).Status);
            var again = Refund(till, note, 5000, id.ToUpperInvariant());
            Assert.Equal(201, again.Status);
            Assert.Equal(0, (long)again.Body["balance_cents"]);
            Assert.Equal("request_reused", Refund(till, note, 100, id).Code);
            Assert.Equal(400, till.Post($"credit-notes/{note["id"]}/refunds", new { amount_cents = 100 }).Status);

            // the answer was lost and the shift closed before the retry
            till.Ok($"shifts/{_t.Count("SELECT id FROM shifts")}/close", new { counted_cash_cents = 0 });
            Assert.Equal(201, Refund(till, note, 5000, id).Status);
            Assert.Equal(1, _t.Count("SELECT COUNT(*) FROM cash_movements"));
        }

        [Fact] public void Shift_close_slip_lines_add_up_to_the_expected_cash()
        {
            var till = _t.Till("C1");
            var note = Note(till);                                  // Rs 50.00 cash
            long shift = _t.Count("SELECT id FROM shifts");
            foreach (var (type, cents) in new[] { ("paid_in", 100000), ("paid_out", 700), ("petty", 300), ("expense", 200) })
                till.Ok($"shifts/{shift}/cash-movements", new { type, amount_cents = cents, reason = type });
            Assert.Equal(201, Refund(till, note, 1500).Status);

            var closed = till.Ok($"shifts/{shift}/close", new { counted_cash_cents = 0 }).ToObject<Madara.Shared.ShiftCloseResponse>();
            var slip = Madara.Client.Printing.ShiftClose(closed);
            long Cents(string label) => (long)(decimal.Parse(slip.Single(l => l.Left == label).Right, System.Globalization.CultureInfo.InvariantCulture) * 100);
            var parts = new[] { "Opening cash", "Cash sales", "Refunds paid", "Paid in", "Paid out", "Petty cash", "Expenses" };
            Assert.Equal(new long[] { 0, 5000, -1500, 100000, -700, -300, -200 }, parts.Select(Cents).ToArray());
            Assert.Equal(Cents("Expected in drawer"), parts.Sum(Cents));
        }

        [Fact] public void A_card_payment_needs_a_company_from_the_shop_list()
        {
            var x = _t.Stock();
            var till = _t.Till();
            int slip = Slip(x);
            Assert.Equal("card_company_required", till.Post("bills", Pay(slip, "card", 2500)).Code);
            Assert.Equal("card_company_required", till.Post("bills", Pay(slip, "card", 2500, "Diners")).Code);
            Assert.Equal(0, _t.Count("SELECT COUNT(*) FROM bills"));

            var bill = till.Ok("bills", Pay(slip, "card", 2500, "amex"));
            Assert.Equal("Amex", _t.Sql(c => Madara.Service.Db.Text(c, "SELECT card_company FROM bill_payments")));
            Assert.Equal("Amex", (string)till.Get("bills/" + bill["id"]).Body["payments"][0]["card_company"]);

            // no other method keeps one
            till.Ok("bills", Pay(Slip(x), "cash", 2500, "Visa"));
            Assert.Equal(1, _t.Count("SELECT COUNT(*) FROM bill_payments WHERE card_company IS NOT NULL"));
        }

        [Fact] public void The_owner_keeps_the_list_and_it_takes_no_numbers()
        {
            var owner = _t.Till("O1", "owner");
            var till = _t.Till("C1");
            string List() => string.Join(",", till.Get("card-companies").Body["companies"].Select(c => (string)c));
            Assert.Equal("Visa,Mastercard,Amex,Other", List());
            Reply Set(string value) => owner.Send("PUT", "/api/v1/settings/card_companies", new { value });
            Assert.Equal(400, Set("4111 1111 1111 1111").Status);
            Assert.Equal(400, Set("\r\n").Status);
            Assert.Equal(200, Set("Visa\r\nUnionPay\r\n").Status);
            Assert.Equal("Visa,UnionPay", List());
            Assert.Equal(403, _t.Login("assistant").Get("card-companies").Status);
        }

        [Fact] public void Card_takings_show_by_company_at_shift_close_and_in_the_sales_report()
        {
            var x = _t.Stock(qty: 20);
            var till = _t.Login("cashier", "C1");
            int shift = (int)till.Ok("shifts/open", new { opening_cash_cents = 1000 })["id"];
            till.Ok("bills", Pay(Slip(x, 2), "card", 5000, "Visa"));
            till.Ok("bills", Pay(Slip(x), "card", 2500, "Visa"));
            till.Ok("bills", Pay(Slip(x), "card", 2500, "Mastercard"));
            till.Ok("bills", Pay(Slip(x), "cash", 3000));
            string Cards(JToken list) => string.Join(",", list.Select(c => $"{c["company"]}:{c["bills"]}:{c["amount_cents"]}"));
            const string expected = "Visa:2:7500,Mastercard:1:2500";

            Assert.Equal(expected, Cards(till.Get("reports/cashier-summary?shift_id=" + shift).Body["cards"]));
            var owner = _t.Login("owner", "O1");
            var report = owner.Get("reports/sales").Body;
            Assert.Equal(expected, Cards(report["cards"]));
            Assert.Equal(10000, (long)report["methods"].Single(m => (string)m["method"] == "card")["amount_cents"]);
            Assert.Empty(owner.Get("reports/sales?method=cash").Body["cards"]);

            var closed = till.Ok($"shifts/{shift}/close", new { counted_cash_cents = 3500 });
            Assert.Equal(expected, Cards(closed["cards"]));
            Assert.Equal(10000, (long)closed["card_in_cents"]);
            Assert.Equal(2500, (long)closed["cash_in_cents"]);
            Assert.Equal(3500, (long)closed["expected_cash_cents"]);
            Assert.Equal(0, (long)closed["variance_cents"]);
        }

        [Fact] public void Refunds_are_partial_never_more_than_the_balance_and_audited()
        {
            var till = _t.Till("C1");
            var note = Note(till);
            var first = Refund(till, note, 2000);
            Assert.Equal(201, first.Status);
            Assert.Equal(2000, (long)first.Body["refunded_cents"]);
            Assert.Equal(3000, (long)first.Body["balance_cents"]);

            var over = Refund(till, note, 3001);
            Assert.Equal(409, over.Status);
            Assert.Equal("over_refund", over.Code);
            Assert.Equal(201, Refund(till, note, 3000).Status);
            Assert.Equal("over_refund", Refund(till, note, 1).Code);
            Assert.Equal(400, Refund(till, note, 0).Status);

            var seen = till.Get("credit-notes?cn_no=" + ((string)note["cn_no"]).ToLowerInvariant()).Body;
            Assert.Equal(5000, (long)seen["total_cents"]);
            Assert.Equal(5000, (long)seen["refunded_cents"]);
            Assert.Equal(0, (long)seen["balance_cents"]);
            Assert.Equal(2, seen["refunds"].Count());
            Assert.Equal(2, _t.Count("SELECT COUNT(*) FROM audit_log WHERE action='credit_note_refund'"));
            Assert.Equal(404, till.Get("credit-notes?cn_no=CN999999").Status);
        }

        [Fact] public void A_refund_comes_out_of_the_open_shifts_drawer()
        {
            var till = _t.Till("C1");
            var note = Note(till);                                  // Rs 50.00 cash sale, then returned
            int shift = (int)_t.Count("SELECT id FROM shifts");
            Assert.Equal(201, Refund(till, note, 1500).Status);

            Assert.Equal(1500, (long)till.Get("reports/cashier-summary?shift_id=" + shift).Body["refunds_cents"]);
            var closed = till.Ok($"shifts/{shift}/close", new { counted_cash_cents = 3500 });
            Assert.Equal(1500, (long)closed["refunds_cents"]);
            Assert.Equal(3500, (long)closed["expected_cash_cents"]);

            // the drawer is closed: nothing can be paid out of it
            var late = Refund(till, note, 100);
            Assert.Equal(409, late.Status);
            Assert.Equal("shift_required", late.Code);
            Assert.Equal(403, Refund(_t.Login("assistant"), note, 100).Status);
            Assert.Equal(1, _t.Count("SELECT COUNT(*) FROM cash_movements"));
        }

        [Fact] public void Two_counters_cannot_refund_the_same_money()
        {
            var one = _t.Till("C1");
            var two = _t.Till("O2", "owner");
            var note = Note(one);
            for (int round = 0; round < 5; round++)
            {
                _t.Sql("DELETE FROM cash_movements");
                using (var start = new Barrier(2))
                {
                    var tasks = new[] { one, two }.Select(s => Task.Factory.StartNew(() => { start.SignalAndWait(); return Refund(s, note, 3000); },
                        TaskCreationOptions.LongRunning)).ToArray();
                    Task.WaitAll(tasks);
                    Assert.Equal("201,409", string.Join(",", tasks.Select(t => t.Result.Status).OrderBy(n => n)));
                }
                Assert.Equal(3000, _t.Count("SELECT SUM(amount_cents) FROM cash_movements"));
            }
        }

        [Fact] public void A_bill_is_found_by_its_order_number_and_day()
        {
            var x = _t.Stock();
            var till = _t.Till("C1");
            var bill = till.Ok("bills", Pay(Slip(x), "cash", 2500));
            Assert.Equal((string)bill["bill_no"], (string)till.Get("bills?order_no=1").Body["bill_no"]);
            Assert.Equal((string)bill["bill_no"], (string)till.Get("bills?order_no=1&date=" + Date(0)).Body["bill_no"]);
            Assert.Equal(404, till.Get("bills?order_no=1&date=" + Date(-1)).Status);
            Assert.Equal(404, till.Get("bills?order_no=2").Status);
            Assert.Equal(400, till.Get("bills?order_no=x").Status);
            Assert.Equal(403, _t.Login("assistant").Get("bills?order_no=1").Status);
        }

        [Fact] public void A_version_8_database_is_upgraded()
        {
            var till = _t.Till("C1");
            var note = Note(till);
            _t.Sql("DROP INDEX idx_cash_movements_credit_note");
            _t.Sql("ALTER TABLE cash_movements DROP COLUMN credit_note_id");
            _t.Sql("ALTER TABLE bill_payments DROP COLUMN card_company");
            _t.Sql("DELETE FROM settings WHERE key='card_companies'");
            _t.Sql("PRAGMA user_version = 8");

            _t.Restart();
            Assert.Equal(TestService.LatestSchema, _t.Count("PRAGMA user_version"));
            _t.Sql("PRAGMA user_version = 8");      // running it again does no harm
            _t.Restart();
            till = _t.Login("cashier", "C1");
            Assert.Equal(201, Refund(till, note, 100).Status);
            Assert.Equal(4, till.Get("card-companies").Body["companies"].Count());
        }
    }
}
