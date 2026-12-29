using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using Xunit;
using static Madara.Tests.TestService;

namespace Madara.Tests
{
    public sealed class SlipAndBillTests : System.IDisposable
    {
        private readonly TestService _t = new TestService();
        public void Dispose() => _t.Dispose();

        private static object Slip(params object[] lines) => new { lines };
        private int Available(Session s, (int Item, int Batch) stock)
            => (int)s.Get($"items/{stock.Item}/batches").Body["batches"][0]["available_qty"];

        [Fact] public void Slip_reserves_stock_and_bill_takes_it()
        {
            var x = _t.Stock(qty: 10);
            var a = _t.Login("assistant");
            var slip = a.Ok("slips", Slip(Line(x, 3)));
            Assert.Matches("^SL[0-9]{6}$", (string)slip["slip_no"]);
            Assert.Equal(7, Available(a, x));
            Assert.Equal(10, _t.Remaining(x));

            var c = _t.Login("cashier");
            var bill = c.Ok("bills", new { slip_id = (int)slip["id"], payments = Cash(8000) });
            Assert.Equal(7500, (long)bill["net_cents"]);
            Assert.Equal(500, (long)bill["change_cents"]);
            Assert.NotNull((string)bill["paid_at"]);
            Assert.Equal(7, _t.Remaining(x));
            Assert.Equal(7, Available(a, x));
            Assert.Equal(0, _t.Count("SELECT COUNT(*) FROM stock_reservations WHERE released_at IS NULL"));
        }

        [Fact] public void Two_counters_cannot_reserve_the_same_last_unit()
        {
            for (int round = 0; round < 5; round++)
            {
                var x = _t.Stock(qty: 1);
                var counters = new[] { _t.Login("assistant", "C1"), _t.Login("preparer", "C2"), _t.Login("cashier", "C3") };
                using (var gate = new Barrier(counters.Length))
                {
                    var tasks = counters.Select(s => Task.Factory.StartNew(
                        () => { gate.SignalAndWait(); return s.Post("slips", Slip(Line(x))).Status; },
                        TaskCreationOptions.LongRunning)).ToArray();
                    Task.WaitAll(tasks);
                    var statuses = tasks.Select(t => t.Result).OrderBy(v => v).ToArray();
                    Assert.Equal(new[] { 201, 409, 409 }, statuses);
                }
            }
        }

        [Fact] public void Two_lines_on_one_batch_cannot_exceed_its_stock()
        {
            var x = _t.Stock(qty: 5);
            var r = _t.Login("assistant").Post("slips", Slip(Line(x, 3), Line(x, 3)));
            Assert.Equal(409, r.Status);
            Assert.Equal(0, _t.Count("SELECT COUNT(*) FROM slips"));
        }

        [Theory]
        [InlineData(0, 400)] [InlineData(-1, 400)]
        public void Quantity_must_be_positive(int qty, int status)
        {
            var x = _t.Stock();
            Assert.Equal(status, _t.Login("assistant").Post("slips", Slip(Line(x, qty))).Status);
        }

        [Fact] public void Counter_cannot_choose_the_price()
        {
            var x = _t.Stock(price: 2500);
            var r = _t.Login("assistant").Post("slips", Slip(Line(x, 1, 1)));
            Assert.Equal(422, r.Status);
            Assert.Equal("price_mismatch", r.Code);
        }

        [Fact] public void Expired_batch_is_refused_on_slip_and_on_bill()
        {
            var old = _t.Stock(expiryDays: -1);
            var a = _t.Login("assistant");
            Assert.Equal(422, a.Post("slips", Slip(Line(old))).Status);

            var x = _t.Stock();
            var slip = a.Ok("slips", Slip(Line(x)));
            _t.Sql($"UPDATE batches SET expiry_date='{Date(-1)}' WHERE id={x.Batch}");
            Assert.Equal(422, _t.Login("cashier").Post("bills", new { slip_id = (int)slip["id"], payments = Cash(2500) }).Status);
            Assert.Empty((JArray)a.Get($"items/{x.Item}/batches").Body["batches"]);
        }

        [Fact] public void Batch_expiring_today_can_still_be_sold()
        {
            var x = _t.Stock(expiryDays: 0);
            _t.Login("assistant").Ok("slips", Slip(Line(x)));
        }

        [Fact] public void Unpaid_slip_expires_and_releases_stock()
        {
            var x = _t.Stock(qty: 4);
            var a = _t.Login("assistant");
            var slip = a.Ok("slips", Slip(Line(x, 4)));
            _t.Sql("UPDATE slips SET expires_at=datetime('now','-1 minute')");

            // even before the sweep runs, an overdue slip cannot be paid
            var c = _t.Login("cashier");
            var pay = new { slip_id = (int)slip["id"], payments = Cash(10000) };
            Assert.Equal(409, c.Post("bills", pay).Status);

            var sweep = _t.Anonymous().Send("POST", "/internal/slips/expire", new { });
            Assert.Equal(1, (int)sweep.Body["expired_count"]);
            Assert.Equal("expired", (string)a.Get($"slips/{slip["id"]}").Body["status"]);
            Assert.Equal(4, Available(a, x));
            Assert.Equal(409, c.Post("bills", pay).Status);
        }

        [Fact] public void Cashier_finds_a_slip_by_its_number()
        {
            var x = _t.Stock();
            var slip = _t.Login("assistant").Ok("slips", Slip(Line(x)));
            var found = _t.Login("cashier").Get("slips?slip_no=" + slip["slip_no"]).Body["slips"];
            Assert.Equal((int)slip["id"], (int)found.Single()["id"]);
        }

        private int NewSlip((int Item, int Batch) x, int qty = 1, long price = 2500)
            => (int)_t.Login("assistant", "A").Ok("slips", Slip(Line(x, qty, price)))["id"];

        [Fact] public void Payment_below_net_is_refused_and_nothing_changes()
        {
            var x = _t.Stock();
            int slip = NewSlip(x);
            var r = _t.Login("cashier").Post("bills", new { slip_id = slip, payments = Cash(2499) });
            Assert.Equal(422, r.Status);
            Assert.Equal(10, _t.Remaining(x));
            Assert.Equal(0, _t.Count("SELECT COUNT(*) FROM bills"));
        }

        [Fact] public void A_slip_is_paid_only_once()
        {
            var x = _t.Stock();
            int slip = NewSlip(x);
            var c = _t.Login("cashier");
            c.Ok("bills", new { slip_id = slip, payments = Cash(2500) });
            Assert.Equal(409, c.Post("bills", new { slip_id = slip, payments = Cash(2500) }).Status);
            Assert.Equal(9, _t.Remaining(x));
        }

        [Fact] public void Card_cannot_overpay_and_card_numbers_are_never_stored()
        {
            var x = _t.Stock();
            int slip = NewSlip(x);
            var c = _t.Login("cashier");
            object Card(long cents, string reference, string last4)
                => new { slip_id = slip, payments = new[] { new { method = "card", amount_cents = cents, reference, card_last4 = last4 } } };
            Assert.Equal(422, c.Post("bills", Card(3000, "A1", "1234")).Status);
            Assert.Equal(400, c.Post("bills", Card(2500, "4111 1111 1111 1111", "1111")).Status);
            Assert.Equal(400, c.Post("bills", Card(2500, "A1", "4111111111111111")).Status);
            Assert.Equal(0, (long)c.Ok("bills", Card(2500, "APPR123", "1111"))["change_cents"]);
        }

        [Fact] public void Split_payment_gives_change_from_the_cash_part()
        {
            var x = _t.Stock();
            var bill = _t.Login("cashier").Ok("bills", new
            {
                slip_id = NewSlip(x),
                payments = new[] { new { method = "card", amount_cents = 2000 }, new { method = "cash", amount_cents = 1000 } }
            });
            Assert.Equal(500, (long)bill["change_cents"]);
        }

        [Fact] public void Discount_above_the_limit_needs_the_owner_pin()
        {
            var x = _t.Stock(price: 10000);
            int slip = NewSlip(x, 1, 10000);
            var c = _t.Login("cashier");
            object Pay(int bps, string user = null, string pin = null) => new
            {
                slip_id = slip, discount_type = "percent", discount_value = bps, discount_reason = "regular",
                override_username = user, override_pin = pin, payments = Cash(10000)
            };
            var refused = c.Post("bills", Pay(1000));
            Assert.Equal("discount_override_required", refused.Code);
            Assert.Equal(401, c.Post("bills", Pay(1000, "owner", "9999")).Status);
            Assert.Equal(1, _t.Count("SELECT COUNT(*) FROM audit_log WHERE action='auth_login_fail'"));   // not rolled back
            Assert.Equal(403, c.Post("bills", Pay(1000, "cashier", Pins["cashier"])).Status);

            var bill = c.Ok("bills", Pay(1000, "owner", Pins["owner"]));
            Assert.Equal(9000, (long)bill["net_cents"]);
            Assert.Contains("approved by owner", _t.Sql(db => Madara.Service.Db.Text(db, "SELECT discount_reason FROM bills")));
            Assert.Equal(0, _t.Count("SELECT COUNT(*) FROM audit_log WHERE COALESCE(new_json,'') LIKE '%" + Pins["owner"] + "%'"));
        }

        [Fact] public void Discount_within_the_item_limit_needs_no_approval()
        {
            var x = _t.Stock(price: 10000, discountBps: 2000);
            var bill = _t.Login("cashier").Ok("bills", new
            { slip_id = NewSlip(x, 1, 10000), discount_type = "fixed", discount_value = 2000, payments = Cash(8000) });
            Assert.Equal(8000, (long)bill["net_cents"]);
        }

        [Theory]
        [InlineData("fixed", -100, 400)] [InlineData("percent", 10001, 400)] [InlineData("fixed", 999999, 422)] [InlineData("bogus", 1, 400)]
        public void Bad_discounts_are_refused(string type, int value, int status)
        {
            var x = _t.Stock();
            var r = _t.Login("cashier").Post("bills", new { slip_id = NewSlip(x), discount_type = type, discount_value = value, payments = Cash(2500) });
            Assert.Equal(status, r.Status);
        }

        [Fact] public void Schedule_III_needs_a_prescription()
        {
            var x = _t.Stock(schedule3: true);
            var a = _t.Login("assistant");
            var c = _t.Login("cashier");
            var without = a.Ok("slips", Slip(Line(x)));
            var r = c.Post("bills", new { slip_id = (int)without["id"], payments = Cash(2500) });
            Assert.Equal(422, r.Status);
            Assert.Equal("prescription_required", r.Code);

            int rx = (int)a.Ok("prescriptions", new { patient_name = "Test Patient", slmc_no = "123", lines = new[] { new { item_id = x.Item, dose = "1x3", duration_days = 5 } } })["id"];
            var with = a.Ok("slips", new { prescription_id = rx, lines = new[] { Line(x) } });
            c.Ok("bills", new { slip_id = (int)with["id"], payments = Cash(2500) });
        }

        private JObject PaidBill((int Item, int Batch) x, int qty = 2)
            => _t.Login("cashier", "A").Ok("bills", new { slip_id = NewSlip(x, qty), payments = Cash(2500 * qty) });

        [Fact] public void Pharmacist_sees_lines_without_cost_and_dispenses_once()
        {
            var x = _t.Stock();
            var bill = PaidBill(x);
            var p = _t.Login("pharmacist");
            var seen = p.Get("bills?bill_no=" + bill["bill_no"]).Body;
            var line = seen["lines"].Single();
            Assert.Equal("Medicine 1", (string)line["name"]);
            Assert.Equal("B1", (string)line["batch_no"]);
            Assert.Equal(2, (int)line["qty"]);
            Assert.DoesNotContain("cost", seen.ToString());

            _t.Sql("UPDATE bills SET paid_at=datetime('now','-3 days')");   // no time limit on dispensing
            var done = p.Ok($"bills/{bill["id"]}/dispense");
            Assert.Equal("dispensed", (string)done["status"]);
            Assert.Equal(p.UserId, (int)done["pharmacist_id"]);
            Assert.Equal(409, p.Post($"bills/{bill["id"]}/dispense").Status);
            Assert.Equal(1, _t.Count("SELECT COUNT(*) FROM audit_log WHERE action='bill_dispense'"));
        }

        [Fact] public void Owner_cancels_once_within_a_day()
        {
            var x = _t.Stock(qty: 10);
            var bill = PaidBill(x);
            var o = _t.Login("owner");
            var cancel = new { reason = "wrong \"item\"", return_to_stock = true };
            var r = o.Post($"bills/{bill["id"]}/cancel", cancel);
            Assert.Equal(200, r.Status);
            Assert.Equal(5000, (long)r.Body["credit_note"]["total_cents"]);
            Assert.Equal(10, _t.Remaining(x));
            Assert.Equal(409, o.Post($"bills/{bill["id"]}/cancel", cancel).Status);
            Assert.Equal(10, _t.Remaining(x));
            Assert.Equal(1, _t.Count("SELECT COUNT(*) FROM credit_notes WHERE status='open'"));
            var audit = _t.Sql(db => Madara.Service.Db.Text(db, "SELECT new_json FROM audit_log WHERE action='bill_cancel'"));
            Assert.Equal("wrong \"item\"", (string)JObject.Parse(audit)["reason"]);
        }

        [Fact] public void Cancel_after_24_hours_is_refused()
        {
            var x = _t.Stock();
            var bill = PaidBill(x);
            _t.Sql("UPDATE bills SET paid_at=datetime('now','-25 hours')");
            var r = _t.Login("owner").Post($"bills/{bill["id"]}/cancel", new { reason = "late", return_to_stock = true });
            Assert.Equal(422, r.Status);
            Assert.Equal("cancel_window_elapsed", r.Code);
            Assert.Equal(8, _t.Remaining(x));
        }

        [Fact] public void Credit_note_without_a_bill_returns_stock()
        {
            var x = _t.Stock(qty: 5);
            var c = _t.Login("cashier");
            object Note(int batch, bool back) => new
            { reason = "returned", lines = new[] { new { item_id = x.Item, batch_id = batch, qty = 2, unit_price_cents = 2500, return_stock = back } } };
            var made = c.Ok("credit-notes", Note(x.Batch, true));
            Assert.Matches("^CN[0-9]{6}$", (string)made["cn_no"]);
            Assert.Equal(5000, (long)made["total_cents"]);
            Assert.Equal(7, _t.Remaining(x));
            Assert.Equal(400, c.Post("credit-notes", Note(x.Batch + 99, true)).Status);
        }

        [Fact] public void Credit_note_rules()
        {
            var x = _t.Stock(nonReturnable: true);
            var y = _t.Stock();
            object Note((int Item, int Batch) s, int? billId = null, int qty = 1) => new
            { original_bill_id = billId, reason = "r", lines = new[] { new { item_id = s.Item, batch_id = s.Batch, qty, unit_price_cents = 2500, return_stock = true } } };
            var c = _t.Login("cashier");
            Assert.Equal("non_returnable", c.Post("credit-notes", Note(x)).Code);
            Assert.Equal(403, _t.Login("assistant").Post("credit-notes", Note(y)).Status);
            _t.Sql("UPDATE settings SET value='1' WHERE key='assistant_can_create_credit_notes'");
            _t.Login("assistant").Ok("credit-notes", Note(y));

            int bill = (int)PaidBill(y, 2)["id"];
            c.Ok("credit-notes", Note(y, bill, 2));
            Assert.Equal("over_return", c.Post("credit-notes", Note(y, bill, 1)).Code);
            Assert.Equal("already_returned", _t.Login("owner").Post($"bills/{bill}/cancel", new { reason = "x", return_to_stock = true }).Code);
        }
    }
}
