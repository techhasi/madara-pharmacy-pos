using System;
using System.Linq;
using Newtonsoft.Json.Linq;
using Xunit;

namespace Madara.Tests
{
    /// <summary>A whole trading day through the API, and every report held against the bills underneath it.</summary>
    public class QaHunt3FlowTests : IDisposable
    {
        private readonly TestService _t = new TestService();

        public void Dispose() => _t.Dispose();

        private static object Pay(string method, long cents, string company = null)
            => new { method, amount_cents = cents, card_company = company };

        private static JObject Get(Session s, string path)
        {
            var r = s.Get(path);
            Assert.True(r.Status == 200, $"GET {path} -> {r.Status} {r.Body}");
            return r.Body;
        }

        [Fact]
        public void A_days_trading_reads_the_same_on_every_report()
        {
            var owner = _t.Login("owner");
            foreach (var (key, value) in new[] { ("loyalty_cents_per_point", "1000"), ("loyalty_point_value_cents", "100") })
                Assert.Equal(200, owner.Send("PUT", "/api/v1/settings/" + key, new { value }).Status);
            var x = _t.Stock(qty: 200, price: 2333, cost: 1100);
            var till = _t.Login("cashier", "C1");
            till.Ok("shifts/open", new { opening_cash_cents = 500000 });
            int customer = (int)owner.Ok("customers", new { name = "Regular", phone = "0771234567", consent_history = true })["id"];
            Assert.Equal(200, owner.Send("PUT", "/api/v1/customers/" + customer, new { credit_allowed = true, credit_limit_cents = 10_000_000 }).Status);
            string company = (string)Get(till, "card-companies")["companies"][0];

            JObject Sell(int qty, object[] payments, string discount = null, int value = 0, int? who = null, bool wholesale = false)
            {
                var seller = wholesale ? owner : till;
                long unit = 2333;
                var slip = seller.Ok("slips", new { wholesale, buyer_name = wholesale ? "Clinic" : null, lines = new[] { TestService.Line(x, qty, unit) } });
                return till.Ok("bills", new
                {
                    slip_id = (int)slip["id"], type = "retail", customer_id = who ?? 0, discount_type = discount, discount_value = value,
                    payments, override_username = "owner", override_pin = "1111"
                });
            }

            var cash = Sell(3, new[] { Pay("cash", 10000) });                                      // 6999, change 3001
            var split = Sell(2, new[] { Pay("cash", 1000), Pay("card", 3666, company) });          // 4666
            Sell(1, new[] { Pay("lankaQR", 2333) });
            Sell(7, new[] { Pay("cash", 20000) }, "percent", 333);                                 // owner approves nothing below 5%
            Sell(9, new[] { Pay("cash", 20000) }, "fixed", 3000);                                  // above 5%: approved
            Sell(4, new[] { Pay("credit", 9000), Pay("cash", 332) }, who: customer);
            Sell(30, new[] { Pay("cash", 70000) }, who: customer);                                 // earns points
            var points = Sell(5, new[] { Pay("cash", 12000) }, "loyalty", 7, customer);
            Sell(6, new[] { Pay("cash", 13998) }, wholesale: true);
            var cancelled = Sell(2, new[] { Pay("cash", 4666) });
            owner.Ok($"bills/{cancelled["id"]}/cancel", new { reason = "wrong item", return_to_stock = true });

            object Line(int qty) => new { item_id = x.Item, batch_id = x.Batch, qty, unit_price_cents = 2333, return_stock = true };
            var back = till.Ok("credit-notes", new { original_bill_id = (int)cash["id"], reason = "r", lines = new[] { Line(1) } });
            till.Ok($"credit-notes/{back["id"]}/refunds", new { amount_cents = 2333, request_id = Guid.NewGuid() });
            till.Ok("credit-notes", new { original_bill_id = (int)points["id"], reason = "r", lines = new[] { Line(2) } });
            till.Ok("credit-notes", new { reason = "no bill", lines = new[] { Line(1) } });

            till.Ok($"customers/{customer}/payments", new { amount_cents = 5000, method = "cash", request_id = Guid.NewGuid() });
            long shift = _t.Count("SELECT id FROM shifts");
            foreach (var (type, cents) in new[] { ("paid_in", 700L), ("paid_out", 300L), ("petty", 150L), ("expense", 95L) })
                till.Ok($"shifts/{shift}/cash-movements", new { type, amount_cents = cents, reason = type });

            long Sum(string column) => _t.Count($"SELECT SUM({column}) FROM bills");
            long gross = Sum("gross_cents"), net = Sum("net_cents"), returns = _t.Count("SELECT SUM(total_cents) FROM credit_notes");
            int bills = (int)_t.Count("SELECT COUNT(*) FROM bills");
            long cashTaken = _t.Count("SELECT SUM(amount_cents) FROM bill_payments WHERE method='cash'") - Sum("change_cents");

            var daily = Get(owner, "reports/daily-summary");
            var sales = Get(owner, "reports/sales");
            var dash = Get(owner, "reports/dashboard");
            var mine = Get(till, "reports/cashier-summary?shift_id=" + shift);
            var closing = Get(owner, "reports/closing-message");

            Assert.Equal((gross, gross - net, net, bills, returns),
                ((long)daily["gross_cents"], (long)daily["discount_cents"], (long)daily["net_cents"], (int)daily["bills_count"], (long)daily["returns_cents"]));
            var totals = sales["totals"];
            Assert.Equal((gross, gross - net, net, bills, returns),
                ((long)totals["gross_cents"], (long)totals["discount_cents"], (long)totals["net_cents"], (int)totals["bills"], (long)totals["returns_cents"]));
            Assert.Equal((net, returns, (long)bills), ((long)dash["net_today_cents"], (long)dash["returns_today_cents"], (long)dash["bills_today"]));
            Assert.Equal(net, daily["by_payment_method"].Sum(m => (long)m["amount_cents"]));
            Assert.Equal(net, sales["methods"].Sum(m => (long)m["amount_cents"]));
            Assert.Equal(net, dash["methods"].Sum(m => (long)m["value"]));
            Assert.Equal(net, sales["series"].Sum(m => (long)m["net_cents"]));
            Assert.Equal(net, sales["staff"].Sum(m => (long)m["net_cents"]));
            Assert.Equal(returns, sales["staff"].Sum(m => (long)m["returns_cents"]));
            Assert.Equal((net, returns, bills), ((long)closing["sales_cents"], (long)closing["returns_cents"], (int)closing["bills"]));
            Assert.Equal((net, gross, cashTaken), ((long)mine["net_cents"], (long)mine["gross_cents"], (long)mine["cash_in_cents"]));

            var commission = Get(owner, "commission")["staff"];
            Assert.Equal(net - returns, commission.Sum(c => (long)c["net_cents"]));
            Assert.Equal(net - returns, (long)dash["targets"]["month_net_cents"]);

            // the profit figures of the two sales reports describe the same money
            var medicines = Get(owner, "reports/medicines")["totals"];
            Assert.Equal((long)totals["profit"]["sales_cents"], (long)medicines["net_cents"]);
            Assert.Equal((long)totals["profit"]["cost_cents"], (long)medicines["cost_cents"]);

            var close = till.Ok($"shifts/{shift}/close", new { counted_cash_cents = 0 });
            long expected = 500000 + cashTaken + 5000 + 700 - 300 - 150 - 95 - 2333;
            Assert.Equal(expected, (long)close["expected_cash_cents"]);
            Assert.Equal(expected, 500000 + (long)close["cash_in_cents"] + (long)close["paid_in_cents"] - (long)close["paid_out_cents"]
                                   - (long)close["petty_cents"] - (long)close["expense_cents"] - (long)close["refunds_cents"]);
            Assert.Equal(expected, (long)Get(owner, "reports/closing-message")["expected_cash_cents"]);
            // by hand: 69 units at 23.33 = 1,609.77; less 5.43 (3.33% of 163.31, cut to the cent), 30.00 and 7 points of 1.00
            Assert.Equal((160977L, 160977L - 543 - 3000 - 700), (gross, net));
            Assert.Equal((long)split["net_cents"], 4666);
        }

        // ── permissions, power cuts, expiry, races ───────────────────────────
        [Fact]
        public void Every_route_that_needs_a_sign_in_refuses_a_caller_without_one()
        {
            var nobody = _t.Anonymous();
            var get = new[]
            {
                "items", "items/search?q=a", "items/1", "items/1/batches", "items/1/details", "items/1/alternatives", "stock-adjustments",
                "stock-counts", "stock-counts/options", "stock-counts/1", "stock-counts/1/batches", "suppliers", "supplier-accounts",
                "suppliers/1/statement", "suppliers/1/batches", "suppliers/1/credit", "suppliers/1/items", "supplier-returns/1", "grns/check",
                "purchase-orders", "purchase-orders/1", "reorder-suggestions", "prices/bulk-filters", "slips", "slips/1", "holds", "quotations",
                "quotations/1", "favourites", "bills", "bills/1", "credit-notes?cn_no=CN000001", "shifts/current", "customers/search", "customers/1",
                "customers/1/history", "customers/1/statement", "prescriptions", "prescriptions/1", "insurers", "claims", "claims/1", "cheques",
                "bank-accounts", "bank-deposits", "attendance", "targets", "commission", "users", "messages", "reports/closing-message",
                "reports/dashboard", "reports/daily-summary", "reports/cashier-summary?shift_id=1", "reports/expiring-batches", "reports/sales",
                "reports/medicines", "reports/medicines/filters", "reports/stock", "reports/purchases", "reports/profit-loss",
                "reports/exceptions", "reports/non-moving", "reports/price-comparison", "settings", "shop", "labels/settings", "card-companies",
                "backup/status"
            };
            var open = get.Where(path => nobody.Get(path).Status != 401).ToList();
            var post = new[]
            {
                "items", "stock-adjustments", "free-stock", "stock-counts", "stock-counts/1/post", "stock-counts/1/cancel", "suppliers",
                "supplier-payments", "supplier-returns", "grns", "grns/1/confirm", "purchase-orders", "purchase-orders/1/send",
                "purchase-orders/1/cancel", "purchase-orders/1/close", "prices/bulk-preview", "prices/bulk-apply", "slips", "slips/1/cancel",
                "holds/1/resume", "holds/1/discard", "quotations", "bills", "bills/1/dispense", "bills/1/cancel", "bills/1/reprint",
                "credit-notes", "credit-notes/1/refunds", "credit-notes/1/apply-to-account", "shifts/open", "shifts/1/close",
                "shifts/1/cash-movements", "customers", "customers/1/anonymise", "customers/1/payments", "customers/1/loyalty/redeem-preview",
                "prescriptions", "insurers", "claims", "claims/1/print", "cheques", "cheques/1/status", "bank-accounts", "bank-deposits",
                "attendance/clock-out", "users", "messages", "messages/1/cancel", "messages/1/retry", "reports/closing-message/send", "backup/run"
            };
            open.AddRange(post.Where(path => nobody.Post(path).Status != 401));
            Assert.Empty(open);
        }

        [Fact]
        public void A_power_cut_while_money_is_taken_or_given_back_leaves_nothing_half_saved()
        {
            var owner = _t.Login("owner");
            var x = _t.Stock();
            var till = _t.Till();
            int customer = (int)owner.Ok("customers", new { name = "Regular", consent_history = true })["id"];
            owner.Send("PUT", "/api/v1/customers/" + customer, new { credit_allowed = true, credit_limit_cents = 100000 });
            var slip = till.Ok("slips", new { lines = new[] { TestService.Line(x, 2) } });
            var bill = till.Ok("bills", new { slip_id = (int)slip["id"], customer_id = customer, payments = new[] { Pay("credit", 2500), Pay("cash", 2500) } });
            var note = till.Ok("credit-notes", new
            {
                original_bill_id = (int)bill["id"], reason = "r",
                lines = new[] { new { item_id = x.Item, batch_id = x.Batch, qty = 1, unit_price_cents = 2500, return_stock = true } }
            });
            var payment = new { amount_cents = 1000, method = "cash", request_id = Guid.NewGuid() };
            var refund = new { amount_cents = 1000, request_id = Guid.NewGuid() };
            _t.Sql("CREATE TRIGGER cut BEFORE INSERT ON cash_movements BEGIN SELECT RAISE(ABORT,'power cut'); END");

            Assert.Equal(500, till.Post($"customers/{customer}/payments", payment).Status);
            Assert.Equal(500, till.Post($"credit-notes/{note["id"]}/refunds", refund).Status);
            _t.Restart();
            Assert.Equal(0, _t.Count("SELECT COUNT(*) FROM customer_payments"));
            Assert.Equal(2500, _t.Count("SELECT SUM(amount_cents) FROM customer_ledger"));
            Assert.Equal(0, _t.Count("SELECT COUNT(*) FROM cash_movements"));

            // the same request after the restart goes through once
            _t.Sql("DROP TRIGGER cut");
            var again = _t.Login("cashier");
            again.Ok($"customers/{customer}/payments", payment);
            again.Ok($"customers/{customer}/payments", payment);
            Assert.Equal(1500, _t.Count("SELECT SUM(amount_cents) FROM customer_ledger"));
        }

        [Fact]
        public void A_held_sale_whose_batch_expires_while_held_cannot_be_saved()
        {
            var x = _t.Stock();
            var till = _t.Till();
            var held = till.Ok("slips", new { hold = true, lines = new[] { TestService.Line(x) } });
            _t.Sql($"UPDATE batches SET expiry_date='{TestService.Date(-1)}'");
            till.Ok($"holds/{held["id"]}/resume");
            var r = till.Post("slips", new { resumed_slip_id = (int)held["id"], lines = new[] { TestService.Line(x) } });
            Assert.Equal(422, r.Status);
        }

        [Fact]
        public void Two_counters_cannot_take_up_or_sell_the_last_held_unit()
        {
            var x = _t.Stock(qty: 1);
            var one = _t.Till("C1");
            var two = _t.Till("C2", "owner");
            var held = one.Ok("slips", new { hold = true, lines = new[] { TestService.Line(x) } });
            Assert.Equal(409, two.Post("slips", new { lines = new[] { TestService.Line(x) } }).Status);
            var go = new System.Threading.ManualResetEventSlim();
            var tasks = new[] { one, two }.Select(s => System.Threading.Tasks.Task.Factory.StartNew(
                () => { go.Wait(); return s.Post($"holds/{held["id"]}/resume").Status; }, System.Threading.Tasks.TaskCreationOptions.LongRunning)).ToArray();
            go.Set();
            System.Threading.Tasks.Task.WaitAll(tasks);
            Assert.Equal(new[] { 200, 409 }, tasks.Select(t => t.Result).OrderBy(s => s));
        }

        // ── returned in full (OQ-180) ────────────────────────────────────────
        [Fact]
        public void A_bill_returned_in_full_leaves_the_dispensing_queue_and_counts()
        {
            var x = _t.Stock(qty: 10);
            var till = _t.Till();
            var owner = _t.Login("owner");
            var pharmacist = _t.Login("pharmacist", "P1");
            var ids = Enumerable.Range(0, 2).Select(_ =>
            {
                var slip = till.Ok("slips", new { lines = new[] { TestService.Line(x, 2) } });
                return (int)till.Ok("bills", new { slip_id = (int)slip["id"], payments = TestService.Cash(5000) })["id"];
            }).ToArray();
            void Return(int bill, int qty) => till.Ok("credit-notes", new
            {
                original_bill_id = bill, reason = "r",
                lines = new[] { new { item_id = x.Item, batch_id = x.Batch, qty, unit_price_cents = 2500, return_stock = true } }
            });
            int Waiting() => (int)owner.Get("reports/dashboard").Body["to_dispense"];
            int[] Queue(string status) => pharmacist.Get("bills?status=" + status).Body["bills"].Select(b => (int)b["id"]).ToArray();

            Return(ids[0], 1);          // a part return still has something to hand out
            Return(ids[1], 1);
            Assert.Equal(2, Waiting());
            Assert.False((bool)pharmacist.Get("bills/" + ids[1]).Body["returned_in_full"]);

            Return(ids[1], 1);          // the rest, on a second note
            Assert.Equal(1, Waiting());
            Assert.Equal(new[] { ids[0] }, Queue("paid"));
            var all = pharmacist.Get("bills").Body;
            Assert.Equal(2, all["bills"].Count());
            Assert.Equal(1, (int)all["counts"]["paid"]);
            Assert.Equal(1, (int)all["counts"]["returned"]);
            var returned = pharmacist.Get("bills/" + ids[1]).Body;
            Assert.True((bool)returned["returned_in_full"]);
            Assert.Equal("paid", (string)returned["status"]);          // what it should read is the owner's call (OQ-300)
            var refused = pharmacist.Post($"bills/{ids[1]}/dispense");
            Assert.Equal((409, "fully_returned"), (refused.Status, refused.Code));
        }

        // ── users ────────────────────────────────────────────────────────────
        [Fact]
        public void Renaming_a_person_does_not_sign_them_out()
        {
            var owner = _t.Login("owner");
            var till = _t.Login("cashier", "C1");
            // the edit form always sends the ticked roles, changed or not
            Assert.Equal(200, owner.Send("PATCH", "/api/v1/users/" + till.UserId,
                new { display_name = "Nimal", roles = new[] { "cashier" }, active = true, can_manage_stock = false }).Status);
            Assert.Equal(200, till.Get("shifts/current").Status);
            Assert.Equal(200, owner.Send("PATCH", "/api/v1/users/" + owner.UserId, new { display_name = "Boss", roles = new[] { "owner" }, active = true }).Status);
            Assert.Equal(200, owner.Get("users").Status);
        }

        [Fact]
        public void A_changed_role_still_signs_the_person_out()
        {
            var owner = _t.Login("owner");
            var till = _t.Login("cashier", "C1");
            Assert.Equal(200, owner.Send("PATCH", "/api/v1/users/" + till.UserId, new { roles = new[] { "cashier", "preparer" } }).Status);
            Assert.Equal(401, till.Get("shifts/current").Status);

            // a role unticked on the edit form, which sends every field
            var both = _t.Login("cashier", "C1");
            Assert.Equal(200, both.Get("stock-counts").Status);
            Assert.Equal(200, owner.Send("PATCH", "/api/v1/users/" + both.UserId,
                new { display_name = "cashier", roles = new[] { "cashier" }, active = true, can_manage_stock = false }).Status);
            Assert.Equal(401, both.Get("shifts/current").Status);
            var after = _t.Login("cashier", "C1");
            Assert.Equal(403, after.Get("stock-counts").Status);
        }

        [Fact]
        public async System.Threading.Tasks.Task Changing_chosen_staff_makes_the_counter_sign_the_person_in_afresh()
        {
            var owner = _t.Login("owner");
            int id = _t.Login("assistant", "B1").UserId;
            var counter = new Madara.Client.Api(_t.Url, "A1");
            async System.Threading.Tasks.Task<bool> Told(bool chosen)
            {
                Assert.Equal(200, owner.Send("PATCH", "/api/v1/users/" + id,
                    new { display_name = "Helper", roles = new[] { "assistant" }, active = true, can_manage_stock = chosen }).Status);
                await counter.Get<JObject>("shifts/current");       // still signed in: the service applies the flag itself
                return counter.PermissionsChanged;
            }

            bool was = false;
            foreach (bool chosen in new[] { true, false })
            {
                await counter.Login("assistant", TestService.Pins["assistant"]);
                Assert.Equal(was, counter.CanManageStock);
                Assert.False(await Told(was));          // a rename, the tick as it was
                Assert.True(await Told(chosen));
                was = chosen;
            }
        }
    }
}
