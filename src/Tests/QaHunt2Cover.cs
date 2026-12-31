using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Xunit;
using static Madara.Tests.TestService;

namespace Madara.Tests
{
    /// <summary>Second QA hunt: behaviour that was probed and holds.</summary>
    public sealed class QaHunt2Cover : QaHunt2Base
    {
        // ── roles and the phone ──

        private const string Id = "999999";

        private static readonly (string Method, string Path, string Allowed)[] Endpoints =
        {
            ("GET", "purchase-orders", "owner"), ("GET", "purchase-orders/" + Id, "owner"), ("POST", "purchase-orders", "owner"),
            ("PUT", "purchase-orders/" + Id, "owner"), ("POST", $"purchase-orders/{Id}/send", "owner"),
            ("POST", $"purchase-orders/{Id}/cancel", "owner"), ("POST", $"purchase-orders/{Id}/close", "owner"),
            ("GET", "reorder-suggestions", "owner preparer"), ("GET", "prices/bulk-filters", "owner"),
            ("POST", "prices/bulk-preview", "owner"), ("POST", "prices/bulk-apply", "owner"), ("GET", "reports/price-comparison", "owner"),
            ("GET", "reports/profit-loss", "owner"), ("GET", "reports/exceptions", "owner"), ("GET", "cheques", "owner"),
            ("POST", "cheques", "owner"), ("POST", $"cheques/{Id}/status", "owner"), ("GET", "bank-accounts", "owner"),
            ("POST", "bank-accounts", "owner"), ("GET", "bank-deposits", "owner"), ("POST", "bank-deposits", "owner"),
            ("GET", "stock-counts", "owner preparer pharmacist"), ("POST", "stock-counts", "owner preparer pharmacist"),
            ("GET", "stock-counts/options", "owner preparer pharmacist"), ("GET", "stock-counts/" + Id, "owner preparer pharmacist"),
            ("GET", $"stock-counts/{Id}/batches", "owner preparer pharmacist"), ("PUT", $"stock-counts/{Id}/lines", "owner preparer pharmacist"),
            ("POST", $"stock-counts/{Id}/post", "owner"), ("POST", $"stock-counts/{Id}/cancel", "owner"),
            ("GET", "messages", "owner"), ("POST", "messages", "owner"), ("POST", $"messages/{Id}/cancel", "owner"),
            ("POST", $"messages/{Id}/retry", "owner"), ("GET", "reports/closing-message", "owner"),
            ("POST", "reports/closing-message/send", "owner"), ("PUT", "attendance/" + Id, "owner"), ("GET", "targets", "owner"),
            ("PUT", "targets", "owner"), ("GET", "commission", "owner"), ("PUT", "commission/rates", "owner"),
            ("GET", "reports/non-moving", "owner"), ("GET", "insurers", "owner cashier pharmacist"), ("POST", "insurers", "owner"),
            ("PUT", "insurers/" + Id, "owner"), ("GET", "claims", "owner cashier pharmacist"), ("POST", "claims", "owner cashier pharmacist"),
            ("GET", "claims/" + Id, "owner cashier pharmacist"), ("POST", $"claims/{Id}/print", "owner cashier pharmacist"),
        };

        [Fact]
        public void Every_new_endpoint_lets_in_only_its_roles()
        {
            var wrong = new List<string>();
            foreach (var role in Pins.Keys)
            {
                var s = _t.Login(role, "R-" + role);
                foreach (var e in Endpoints)
                {
                    var r = s.Send(e.Method, "/api/v1/" + e.Path, e.Method == "GET" ? null : new { });
                    bool allowed = e.Allowed.Split(' ').Contains(role);
                    if (allowed ? r.Status == 401 || r.Status == 403 || r.Status >= 500 : r.Status != 403)
                        wrong.Add($"{role} {e.Method} {e.Path} -> {r.Status} {r.Body}");
                }
            }
            Assert.True(wrong.Count == 0, string.Join("\n", wrong));
        }

        [Fact]
        public void Without_a_token_every_new_endpoint_is_401()
        {
            var s = _t.Anonymous();
            var wrong = Endpoints.Where(e => s.Send(e.Method, "/api/v1/" + e.Path, e.Method == "GET" ? null : new { }).Status != 401)
                                 .Select(e => e.Method + " " + e.Path).ToList();
            Assert.True(wrong.Count == 0, string.Join("\n", wrong));
        }

        [Fact]
        public void A_phone_signed_in_earlier_reaches_nothing_new_once_access_is_off()
        {
            var owner = Owner();
            Assert.Equal(200, Put(owner, "settings/phone_access_enabled", new { value = "1" }).Status);
            var phone = _t.Login("owner", "phone-a1");
            Assert.Equal(200, phone.Get("stock-counts").Status);
            Assert.Equal(200, Put(owner, "settings/phone_access_enabled", new { value = "0" }).Status);
            foreach (var path in new[] { "stock-counts", "reports/dashboard", "cheques", "reports/profit-loss" })
                Assert.Equal("phone_off", phone.Get(path).Code);
            Assert.Equal("phone_off", phone.Post("stock-counts", new { name = "x", scope = "all" }).Code);
            Assert.Equal(0, _t.Count("SELECT COUNT(*) FROM stock_counts"));
        }

        // ── money across reports ──

        [Fact]
        public void Profit_and_loss_sales_commission_closing_message_and_drawer_add_up()
        {
            var x = _t.Stock(qty: 20, price: 999, cost: 600);
            var till = _t.Till("C1");
            var owner = Owner();
            // 3 x 9.99 less 5%: 29.97 - 1.49 (the part cent is not given) = 28.48
            var slip = _t.Login("assistant", "SLIPS").Ok("slips", new { lines = new[] { Line(x, 3, 999) } });
            till.Ok("bills", new { slip_id = (int)slip["id"], discount_type = "percent", discount_value = 500, payments = Cash(2848) });
            var cancelled = Sell(till, x, 1, 999);
            var carded = Sell(till, x, 2, 999, "card");
            till.Ok("credit-notes", new
            {
                original_bill_id = (int)carded["id"], reason = "back",
                lines = new[] { new { item_id = x.Item, batch_id = x.Batch, qty = 1, unit_price_cents = 999, return_stock = true } }
            });
            owner.Ok($"bills/{cancelled["id"]}/cancel", new { reason = "wrong", return_to_stock = true });
            long shift = _t.Count("SELECT id FROM shifts");
            till.Ok($"shifts/{shift}/cash-movements", new { type = "expense", amount_cents = 500, reason = "Tea" });
            var close = till.Ok($"shifts/{shift}/close", new { counted_cash_cents = 3347 });

            var pl = Get(owner, "reports/profit-loss");
            Assert.Equal((4846L, 999L, 3847L), ((long)pl["total_sales_cents"], (long)pl["returns_cents"], (long)pl["net_sales_cents"]));
            Assert.Equal(1447, (long)pl["gross_profit_cents"]);
            Assert.Equal(947, (long)pl["net_profit_cents"]);
            var sales = Get(owner, "reports/sales")["totals"];
            Assert.Equal(3847, (long)sales["net_cents"] - (long)sales["returns_cents"]);
            var mine = Get(owner, "commission")["staff"].Single(r => (long)r["sales_cents"] > 0);
            Assert.Equal(3847, (long)mine["net_cents"]);
            var closing = Get(owner, "reports/closing-message");
            Assert.Equal((long)sales["net_cents"], (long)closing["sales_cents"]);
            Assert.Equal((long)sales["returns_cents"], (long)closing["returns_cents"]);
            Assert.Equal(3347, (long)close["expected_cash_cents"]);
            Assert.Equal(0, (long)close["variance_cents"]);
            Assert.Equal(3847, (long)Get(owner, "reports/dashboard")["targets"]["month_net_cents"]);
        }

        [Fact]
        public void A_day_with_nothing_reports_zero_and_a_one_cent_bill_reports_its_loss()
        {
            var owner = Owner();
            Assert.Equal(0, (long)Get(owner, "reports/profit-loss")["net_profit_cents"]);
            Assert.Equal(0, (long)Get(owner, "reports/closing-message")["sales_cents"]);
            Assert.Empty(Get(owner, "reports/exceptions")["rows"].Where(r => (string)r["type"] != "denied"));

            var x = _t.Stock(price: 1000, cost: 700);
            var till = _t.Till("C1");
            var slip = _t.Login("assistant", "SLIPS").Ok("slips", new { lines = new[] { Line(x, 1, 1000) } });
            till.Ok("bills", new
            {
                slip_id = (int)slip["id"], discount_type = "fixed", discount_value = 999,
                override_username = "owner", override_pin = Pins["owner"], payments = Cash(1)
            });
            var pl = Get(owner, "reports/profit-loss");
            Assert.Equal((1L, -699L), ((long)pl["total_sales_cents"], (long)pl["gross_profit_cents"]));
            var below = Get(owner, "reports/exceptions?type=below_cost")["rows"];
            Assert.Equal(699, (long)Assert.Single(below)["amount_cents"]);
        }

        [Theory]
        [InlineData(1000, 5, 0, 1001)]          // 1000.5 rounds half up
        [InlineData(2345, 250, 0, 2404)]        // 2403.625
        [InlineData(2500, 1, 100, 2600)]        // 2500.25 is 2500, a price that does not change is not listed
        public void Bulk_prices_round_to_the_cent_and_up_to_the_step(long price, int bps, int step, long expected)
        {
            var x = _t.Stock(price: price, cost: 500);
            var rows = Owner().Ok("prices/bulk-preview", new { q = Code(x), mode = "percent", selling_bps = bps, round_to_cents = step })["rows"];
            if (step > 0 && (price * (10000 + bps) + 5000) / 10000 == price) Assert.Empty(rows);
            else Assert.Equal(expected, (long)rows[0]["new_selling_cents"]);
        }

        // ── two counters at once ──

        private static Reply[] Together(params System.Func<Reply>[] calls)
        {
            var tasks = calls.Select(Task.Run).ToArray();
            Task.WaitAll(tasks);
            return tasks.Select(t => t.Result).ToArray();
        }

        [Fact]
        public void The_last_unit_held_by_a_slip_cannot_be_counted_away()
        {
            var x = _t.Stock(qty: 1);
            var owner = Owner();
            var slip = _t.Login("assistant", "A1").Ok("slips", new { lines = new[] { Line(x) } });
            int count = NewCount(owner);
            Counted(owner, count, x, 0);
            var result = owner.Ok($"stock-counts/{count}/post", new { revision = Revision(owner, count) });
            Assert.Single(result["refused"]);
            Assert.Equal("open", (string)result["status"]);
            _t.Till("C1").Ok("bills", new { slip_id = (int)slip["id"], payments = Cash(2500) });
            Assert.Equal(0, _t.Remaining(x));
        }

        [Fact]
        public void After_a_count_leaves_one_unit_only_one_of_two_counters_gets_it()
        {
            var x = _t.Stock(qty: 5);
            var owner = Owner();
            int count = NewCount(owner);
            Counted(owner, count, x, 1);
            owner.Ok($"stock-counts/{count}/post", new { revision = Revision(owner, count) });
            Session a = _t.Login("assistant", "A1"), b = _t.Login("preparer", "A2");
            var replies = Together(() => a.Post("slips", new { lines = new[] { Line(x) } }),
                                   () => b.Post("slips", new { lines = new[] { Line(x) } }));
            Assert.Equal(new[] { 201, 409 }, replies.Select(r => r.Status).OrderBy(s => s));
        }

        [Fact]
        public void The_same_count_posted_twice_at_once_adjusts_once()
        {
            var x = _t.Stock(qty: 10);
            var owner = Owner();
            var other = _t.Login("owner", "O2");
            int count = NewCount(owner);
            Counted(owner, count, x, 7);
            string revision = Revision(owner, count);
            var replies = Together(() => owner.Post($"stock-counts/{count}/post", new { revision }),
                                   () => other.Post($"stock-counts/{count}/post", new { revision }));
            Assert.Equal(new[] { 200, 409 }, replies.Select(r => r.Status).OrderBy(s => s));
            Assert.Equal(7, _t.Remaining(x));
        }

        [Fact]
        public void The_same_price_preview_applied_twice_at_once_changes_prices_once()
        {
            var x = _t.Stock(price: 2500);
            var owner = Owner();
            var other = _t.Login("owner", "O2");
            string token = (string)owner.Ok("prices/bulk-preview", new { q = Code(x), mode = "percent", selling_bps = 1000 })["token"];
            var body = new { q = Code(x), mode = "percent", selling_bps = 1000, token };
            var replies = Together(() => owner.Post("prices/bulk-apply", body), () => other.Post("prices/bulk-apply", body));
            Assert.Equal(new[] { 200, 409 }, replies.Select(r => r.Status).OrderBy(s => s));
            Assert.Equal(2750, _t.Count($"SELECT selling_price_cents FROM item_prices WHERE item_id={x.Item} ORDER BY id DESC LIMIT 1"));
        }

        [Fact]
        public void The_same_cheque_banked_twice_at_once_is_counted_once()
        {
            var owner = Owner();
            var other = _t.Login("owner", "O2");
            int account = (int)owner.Ok("bank-accounts", new { bank = "BOC", account_name = "Shop", account_no = "1" })["id"];
            int cheque = (int)owner.Ok("cheques", new { party = "කමලා පෙරේරා", cheque_no = "9", due_date = Date(0), amount_cents = 123457 })["id"];
            var body = new { account_id = account, method = "cheque", cheque_ids = new[] { cheque } };
            var replies = Together(() => owner.Post("bank-deposits", body), () => other.Post("bank-deposits", body));
            Assert.Equal(new[] { 201, 409 }, replies.Select(r => r.Status).OrderBy(s => s));
            Assert.Equal(123457, (long)Get(owner, "bank-accounts")["accounts"][0]["deposited_cents"]);
            Assert.Equal("කමලා පෙරේරා", (string)Get(owner, "cheques")["cheques"][0]["party"]);
        }

        [Fact]
        public void Two_counters_claiming_one_bill_make_one_claim()
        {
            var x = _t.Stock();
            var one = _t.Till("C1");
            var two = _t.Till("C2", "pharmacist");
            var bill = Sell(one, x);
            var owner = Owner();
            int insurer = (int)owner.Ok("insurers", new { name = "Ceylinco", active = true })["id"];
            var body = new { bill_id = (int)bill["id"], insurer_id = insurer, member_no = "1", patient_name = "නිමල්" };
            var replies = Together(() => one.Post("claims", body), () => two.Post("claims", body));
            Assert.Equal(new[] { 201, 409 }, replies.Select(r => r.Status).OrderBy(s => s));
            Assert.Equal("නිමල්", (string)replies.Single(r => r.Status == 201).Body["patient_name"]);
        }

        // ── expired batches ──

        [Fact]
        public void An_expired_batch_is_counted_down_and_stays_unsellable()
        {
            var x = _t.Stock(qty: 10, expiryDays: -1);
            var owner = Owner();
            int count = NewCount(owner);
            Counted(owner, count, x, 8);
            owner.Ok($"stock-counts/{count}/post", new { revision = Revision(owner, count) });
            Assert.Equal(8, _t.Remaining(x));
            Assert.NotEqual(201, _t.Login("assistant", "A1").Post("slips", new { lines = new[] { Line(x) } }).Status);
        }

        // ── a power cut during a save: the write fails half way, then the service starts again ──

        private void PowerCut(string trigger, System.Func<Reply> save)
        {
            _t.Sql("CREATE TRIGGER power_cut " + trigger + " BEGIN SELECT RAISE(ABORT,'power cut'); END");
            Assert.Equal(500, save().Status);
            _t.Restart();
            _t.Sql("DROP TRIGGER power_cut");
        }

        [Fact]
        public void A_cut_while_posting_a_count_adjusts_nothing_and_it_can_be_posted_again()
        {
            var a = _t.Stock(qty: 10);
            var b = _t.Stock(qty: 10);
            var owner = Owner();
            int count = NewCount(owner);
            Counted(owner, count, a, 8);
            Counted(owner, count, b, 8);
            string revision = Revision(owner, count);
            PowerCut("BEFORE INSERT ON stock_adjustments WHEN (SELECT COUNT(*) FROM stock_adjustments)>=1",
                () => owner.Post($"stock-counts/{count}/post", new { revision }));
            Assert.Equal((10, 10), (_t.Remaining(a), _t.Remaining(b)));
            Assert.Equal(0, _t.Count("SELECT COUNT(*) FROM stock_adjustments"));
            owner = Owner();
            owner.Ok($"stock-counts/{count}/post", new { revision });
            Assert.Equal((8, 8), (_t.Remaining(a), _t.Remaining(b)));
        }

        [Fact]
        public void A_cut_while_banking_two_cheques_leaves_both_pending_and_no_deposit()
        {
            var owner = Owner();
            int account = (int)owner.Ok("bank-accounts", new { bank = "BOC", account_name = "Shop", account_no = "1" })["id"];
            int Cheque(string no) => (int)owner.Ok("cheques", new { party = "P", cheque_no = no, due_date = Date(0), amount_cents = 100 })["id"];
            var body = new { account_id = account, method = "cheque", cheque_ids = new[] { Cheque("1"), Cheque("2") } };
            PowerCut("BEFORE UPDATE ON cheques WHEN (SELECT COUNT(*) FROM cheques WHERE status='deposited')>=1",
                () => owner.Post("bank-deposits", body));
            Assert.Equal(0, _t.Count("SELECT COUNT(*) FROM bank_deposits"));
            Assert.Equal(2, _t.Count("SELECT COUNT(*) FROM cheques WHERE status='pending'"));
        }

        [Fact]
        public void A_cut_while_confirming_goods_of_an_order_changes_neither_stock_nor_order()
        {
            var x = _t.Stock(qty: 10);
            var owner = Owner();
            int order = (int)owner.Ok("purchase-orders", new { supplier_id = SupplierId(), lines = new[] { new { item_id = x.Item, qty = 5 } } })["id"];
            owner.Ok($"purchase-orders/{order}/send");
            int grn = SaveGrn(owner, SupplierId(), x.Item, "NEW1", 5, order: order);
            PowerCut("BEFORE UPDATE ON purchase_order_lines", () => owner.Post($"grns/{grn}/confirm"));
            Assert.Equal(10, _t.Count($"SELECT SUM(remaining_qty) FROM batches WHERE item_id={x.Item}"));
            owner = Owner();
            Assert.Equal("sent", (string)Get(owner, "purchase-orders/" + order)["status"]);
            owner.Ok($"grns/{grn}/confirm");
            Assert.Equal("received", (string)Get(owner, "purchase-orders/" + order)["status"]);
        }

        [Fact]
        public void A_cut_while_saving_a_claim_leaves_none_and_the_number_is_not_lost()
        {
            var x = _t.Stock();
            var till = _t.Till("C1");
            var bill = Sell(till, x);
            int insurer = (int)Owner().Ok("insurers", new { name = "Ceylinco", active = true })["id"];
            var body = new { bill_id = (int)bill["id"], insurer_id = insurer, member_no = "1", patient_name = "P" };
            PowerCut("BEFORE INSERT ON audit_log WHEN NEW.action='claim_create'", () => till.Post("claims", body));
            Assert.Equal(0, _t.Count("SELECT COUNT(*) FROM insurance_claims"));
            Assert.Equal("CL000001", (string)_t.Till("C1").Ok("claims", body)["claim_no"]);
        }
    }
}
