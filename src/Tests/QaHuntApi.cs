using System;
using System.Collections.Generic;
using System.Linq;
using Madara.Service;
using Newtonsoft.Json.Linq;
using Xunit;

namespace Madara.Tests
{
    /// <summary>Bad input, permissions and sessions, straight at the API (US-11, US-12).</summary>
    public class QaHuntApiTests : IDisposable
    {
        private readonly TestService _t = new TestService();

        public void Dispose() => _t.Dispose();

        private static readonly string[] Bodied =
        {
            "POST auth/login", "POST items", "PUT items/1", "POST stock-adjustments", "POST suppliers", "PATCH suppliers/1",
            "POST slips", "POST slips/1/cancel", "POST bills", "POST bills/1/dispense", "POST bills/1/cancel",
            "POST credit-notes", "POST credit-notes/1/refunds", "POST shifts/open", "POST shifts/1/close",
            "POST shifts/1/cash-movements", "PUT settings/shop_name", "POST users", "PATCH users/2", "POST prescriptions",
            "POST grns", "POST grns/1/confirm", "POST supplier-payments", "POST supplier-returns", "POST holds/1/resume",
            "POST holds/1/discard", "POST quotations", "PUT favourites"
        };

        private static readonly string[] Garbage =
        {
            "", "null", "{}", "[]", "not json", "{\"lines\":", "42", "\"text\"",
            "{\"lines\":\"x\",\"payments\":\"x\",\"slip_id\":\"x\",\"amount_cents\":\"x\",\"qty\":\"x\",\"item_ids\":\"x\",\"roles\":\"x\"}",
            "{\"slip_id\":99999999999999999999,\"amount_cents\":99999999999999999999,\"supplier_id\":99999999999999999999,\"opening_cash_cents\":99999999999999999999,\"counted_cash_cents\":99999999999999999999}",
            "{\"lines\":[],\"payments\":[],\"item_ids\":[],\"roles\":[]}",
            "{\"lines\":[{}],\"payments\":[{}],\"item_ids\":[null],\"roles\":[null],\"barcodes\":[null]}",
            "{\"slip_id\":{},\"amount_cents\":[],\"reason\":{},\"type\":[],\"name\":{},\"value\":{},\"pin\":{}}"
        };

        private List<string> Crashes(Session s, IEnumerable<string> endpoints, IEnumerable<string> bodies)
        {
            var failed = new List<string>();
            foreach (var endpoint in endpoints)
                foreach (var body in bodies)
                {
                    var parts = endpoint.Split(' ');
                    var r = s.Send(parts[0], "/api/v1/" + parts[1], body);
                    if (r.Status >= 500) failed.Add($"{endpoint} {body} -> {r.Status}");
                }
            return failed;
        }

        [Fact]
        public void Garbage_bodies_never_give_500()
        {
            var shop = QaSeed.Awkward(_t);
            var failed = Crashes(shop.Owner, Bodied, Garbage);
            Assert.True(failed.Count == 0, string.Join("\n", failed));
        }

        [Fact]
        public void A_null_entry_in_a_list_gives_400_not_500()
        {
            var shop = QaSeed.Awkward(_t);
            var bodies = new (string, string)[]
            {
                ("POST slips", "{\"lines\":[null]}"),
                ("POST bills", "{\"slip_id\":1,\"payments\":[null]}"),
                ("POST credit-notes", "{\"reason\":\"r\",\"lines\":[null]}"),
                ("POST quotations", "{\"lines\":[null]}"),
                ("POST supplier-returns", "{\"supplier_id\":1,\"reason\":\"expired\",\"lines\":[null]}"),
                ("POST supplier-payments", "{\"supplier_id\":1,\"amount_cents\":5,\"method\":\"cash\",\"allocations\":[null]}"),
                ("POST prescriptions", "{\"patient_name\":\"p\",\"lines\":[null]}")
            };
            var failed = new List<string>();
            foreach (var (endpoint, body) in bodies) failed.AddRange(Crashes(shop.Owner, new[] { endpoint }, new[] { body }));
            Assert.True(failed.Count == 0, string.Join("\n", failed));
        }

        [Fact]
        public void Negative_age_or_duration_on_a_prescription_gives_400()
        {
            var x = _t.Stock();
            var rx = _t.Login("pharmacist");
            Assert.Equal(400, rx.Post("prescriptions", new { patient_name = "p", patient_age = -1 }).Status);
            Assert.Equal(400, rx.Post("prescriptions", new
            {
                patient_name = "p", lines = new[] { new { item_id = x.Item, dose = "1", duration_days = -3, instructions = "" } }
            }).Status);
        }

        [Fact]
        public void An_invoice_date_at_the_end_of_the_calendar_is_refused_not_crashed()
        {
            var x = _t.Stock();
            var owner = _t.Login("owner");
            int supplier = (int)owner.Ok("suppliers", new { name = "Credit Co", credit_days = 30 })["id"];
            var r = owner.Post("grns", new
            {
                supplier_id = supplier, invoice_no = "Z", invoice_date = "9999-12-31",
                invoice_gross_cents = 100, invoice_discount_cents = 0, invoice_total_cents = 100,
                lines = new[] { new { item_id = x.Item, batch_no = "Z", expiry_date = TestService.Date(90), ordered_qty = 1, received_qty = 1,
                                      free_qty = 0, unit_cost_cents = 100, selling_price_cents = 200, wholesale_price_cents = 200 } }
            });
            Assert.True(r.Status == 400 || r.Status == 422, $"{r.Status} {r.Body}");
        }

        [Fact]
        public void Odd_query_strings_never_give_500()
        {
            QaSeed.Awkward(_t);
            var owner = _t.Login("owner");
            var paths = new[]
            {
                "items/search?q=%25&limit=-1&offset=abc", "items/search?q=%27%22%5C_&limit=999999999999", "items/search?q=" + new string('a', 2000),
                "items?filter=nope", "items?limit=0&offset=99999999", "items/99999999999/batches", "bills?from=2026-02-30", "bills?order_no=x",
                "bills?q=%25%27", "bills/99999999999", "slips?status=%27%20OR%201=1--", "reports/sales?from=0001-01-01",
                "reports/sales?from=2999-12-31&to=2999-12-31", "reports/medicines?limit=abc", "reports/medicines?offset=2147483647",
                "reports/expiring-batches?within_days=2147483647", "reports/expiring-batches?within_days=-5", "reports/daily-summary?date=31-12-2026",
                "reports/cashier-summary?shift_id=-1", "credit-notes?cn_no=%27", "prescriptions?from=x", "stock-adjustments?limit=-9",
                "grns/check?supplier_id=abc", "suppliers/1/items", "quotations/999"
            };
            var failed = paths.Select(p => (p, r: owner.Get(p))).Where(x => x.r.Status >= 500).Select(x => x.p + " -> " + x.r.Status).ToList();
            Assert.True(failed.Count == 0, string.Join("\n", failed));
        }

        // ── permissions ──────────────────────────────────────────────────────
        private static readonly string[] All = { "assistant", "preparer", "cashier", "pharmacist", "owner" };

        // one sign-in per role for the whole table: hashing a PIN is slow
        private static readonly (string Endpoint, string Allowed)[] Gates =
        {
            ("POST bills", "cashier,owner"),
            ("POST bills/1/dispense", "pharmacist,owner"),
            ("POST bills/1/cancel", "owner"),
            ("GET bills/1", "cashier,pharmacist,owner"),
            ("GET bills", "cashier,pharmacist,owner"),
            ("POST slips", "assistant,preparer,cashier,owner"),
            ("GET slips", "cashier,owner"),
            ("POST slips/1/cancel", "preparer,cashier,owner"),
            ("POST credit-notes", "cashier,owner"),
            ("GET credit-notes?cn_no=CN000001", "assistant,cashier,owner"),
            ("POST credit-notes/1/refunds", "cashier,owner"),
            ("POST shifts/open", "cashier,pharmacist,owner"),
            ("POST shifts/1/close", "cashier,owner"),
            ("POST shifts/1/cash-movements", "cashier,owner"),
            ("GET card-companies", "cashier,owner"),
            ("GET settings", "owner"),
            ("PUT settings/shop_name", "owner"),
            ("GET users", "owner"),
            ("POST users", "owner"),
            ("PATCH users/2", "owner"),
            ("GET prescriptions", "pharmacist,owner"),
            ("GET prescriptions/1", "pharmacist,owner"),
            ("POST prescriptions", "assistant,preparer,pharmacist,owner"),
            ("GET reports/dashboard", "owner"),
            ("GET reports/daily-summary", "owner"),
            ("GET reports/sales", "owner"),
            ("GET reports/medicines", "owner"),
            ("GET reports/medicines/filters", "owner"),
            ("GET reports/stock", "owner"),
            ("GET reports/purchases", "owner"),
            ("GET reports/cashier-summary?shift_id=1", "cashier,owner"),
            ("GET reports/expiring-batches", "preparer,pharmacist,owner"),
            ("GET items", "preparer,pharmacist,owner"),
            ("POST items", "owner"),
            ("GET items/1/details", "owner"),
            ("PUT items/1", "owner"),
            ("GET stock-adjustments", "owner"),
            ("POST stock-adjustments", "owner"),
            ("POST grns", "owner"),
            ("POST grns/1/confirm", "owner"),
            ("GET grns/check", "owner"),
            ("GET suppliers/1/items?q=a", "owner"),
            ("GET suppliers/1/credit", "owner"),
            ("GET supplier-accounts", "preparer,owner"),
            ("GET suppliers/1/statement", "preparer,owner"),
            ("GET suppliers/1/batches", "preparer,owner"),
            ("PATCH suppliers/1", "preparer,owner"),
            ("POST supplier-payments", "owner"),
            ("POST supplier-returns", "preparer,owner"),
            ("GET supplier-returns/1", "preparer,owner"),
            ("POST backup/run", "owner"),
            ("GET holds", "assistant,preparer,cashier,owner"),
            ("GET quotations", "assistant,preparer,cashier,owner"),
            ("GET favourites", "assistant,preparer,cashier,owner"),
            ("PUT favourites", "owner"),
        };

        [Fact]
        public void Only_the_listed_roles_get_in()
        {
            var x = _t.Stock();
            var people = All.ToDictionary(role => role, role => _t.Login(role, "P-" + role));
            var wrong = new List<string>();
            foreach (var (endpoint, allowed) in Gates)
            {
                var parts = endpoint.Split(' ');
                foreach (var role in All)
                {
                    // these two check the fields first, so they need a body that gets as far as the role check
                    string body = endpoint == "POST items" ? "{\"code\":\"R-" + role + "\",\"name\":\"n\"}"
                        : endpoint == "POST credit-notes" ? "{\"reason\":\"r\",\"lines\":[{\"item_id\":" + x.Item + ",\"qty\":1}]}" : "{}";
                    var r = people[role].Send(parts[0], "/api/v1/" + parts[1], parts[0] == "GET" ? null : body);
                    // "shift_required" style answers still mean the role was let through
                    if (allowed.Split(',').Contains(role) == (r.Status == 403) || r.Status >= 500)
                        wrong.Add($"{endpoint} {role} -> {r.Status} {r.Body?["code"]}");
                }
            }
            Assert.True(wrong.Count == 0, string.Join("\n", wrong));
        }

        [Fact]
        public void A_cashier_cannot_touch_another_cashiers_shift()
        {
            var owner = _t.Login("owner");
            owner.Ok("users", new { username = "cashier2", pin = "7777", roles = new[] { "cashier" } });
            var first = _t.Till("T1");
            var second = _t.Login("cashier2" , "T2", "7777");
            long id = _t.Count("SELECT id FROM shifts");
            Assert.Equal(403, second.Post($"shifts/{id}/close", new { counted_cash_cents = 0 }).Status);
            Assert.Equal(403, second.Post($"shifts/{id}/cash-movements", new { type = "paid_out", amount_cents = 1, reason = "r" }).Status);
            Assert.Equal(403, second.Get($"reports/cashier-summary?shift_id={id}").Status);
        }

        [Fact]
        public void Cost_is_hidden_from_everyone_not_chosen_on_every_item_and_bill_answer()
        {
            var shop = QaSeed.Awkward(_t);
            foreach (var role in new[] { "assistant", "preparer", "cashier", "pharmacist" })
            {
                var s = _t.Login(role, "C-" + role);
                var paths = new List<string> { "items/search?q=QA&include_cost=true", "items/" + shop.Paracetamol,
                    $"items/{shop.Paracetamol}/batches?include_expired=true&include_empty=true", $"items/{shop.Paracetamol}/alternatives" };
                if (role == "preparer" || role == "pharmacist") paths.Add("items?filter=all");
                if (role == "cashier" || role == "pharmacist") paths.Add("bills/1");
                if (role == "preparer") paths.Add("suppliers/1/batches");
                foreach (var path in paths)
                {
                    var r = s.Get(path);
                    Assert.True(r.Status == 200, $"{role} {path} -> {r.Status}");
                    Assert.DoesNotContain("cost_cents\":", r.Body.ToString(Newtonsoft.Json.Formatting.None));
                }
            }
        }

        [Fact]
        public void A_preparer_not_chosen_cannot_read_a_return_cost_off_the_statement()
        {
            var x = _t.Stock(qty: 10, price: 2500, cost: 1234);
            var preparer = _t.Login("preparer");
            int supplier = (int)preparer.Get("suppliers").Body["suppliers"][0]["id"];
            var note = preparer.Ok("supplier-returns", new { supplier_id = supplier, reason = "damaged", lines = new[] { new { batch_id = x.Batch, qty = 1 } } });
            Assert.Null((long?)note["total_cents"]);         // the return itself hides it
            var entry = preparer.Get($"suppliers/{supplier}/statement").Body["entries"].Single(e => (string)e["type"] == "return");
            Assert.NotEqual(1234L, (long?)entry["credit_cents"] ?? 0);
        }

        // ── sessions ─────────────────────────────────────────────────────────
        [Fact]
        public void Expired_logged_out_and_changed_sessions_get_401()
        {
            var owner = _t.Login("owner", "O");
            var cashier = _t.Login("cashier", "C");
            TokenStore.Validate(cashier.Token).ExpiresAt = DateTime.UtcNow.AddSeconds(-1);
            Assert.Equal(401, cashier.Get("shifts/current").Status);

            cashier = _t.Login("cashier", "C");
            Assert.Equal(204, cashier.Post("auth/logout").Status);
            Assert.Equal(401, cashier.Get("shifts/current").Status);

            foreach (var change in new object[] { new { pin = "9999" }, new { roles = new[] { "assistant" } }, new { active = false } })
            {
                var pharmacist = _t.Login("pharmacist", "P", _t.Count("SELECT COUNT(*) FROM audit_log WHERE action='user_patch'") == 0 ? "5555" : "9999");
                Assert.True(owner.Send("PATCH", "/api/v1/users/" + pharmacist.UserId, change).Status == 200);
                Assert.Equal(401, pharmacist.Get("shifts/current").Status);
            }

            var assistant = _t.Login("assistant", "A");
            assistant.Station = "B";
            Assert.Equal(401, assistant.Get("shop").Status);
        }

        [Fact]
        public void Every_refused_sign_in_is_audited_including_locked_and_inactive()
        {
            var anon = _t.Anonymous("L1");
            for (int i = 0; i < 5; i++) Assert.Equal(401, anon.Post("auth/login", new { username = "cashier", pin = "0000", station = "L1" }).Status);
            long before = _t.Count("SELECT COUNT(*) FROM audit_log");
            Assert.Equal("locked", anon.Post("auth/login", new { username = "cashier", pin = "4444", station = "L1" }).Code);
            Assert.True(_t.Count("SELECT COUNT(*) FROM audit_log") > before, "a sign-in to a locked account left no record");

            _t.Sql("UPDATE users SET active=0 WHERE username='assistant'");
            before = _t.Count("SELECT COUNT(*) FROM audit_log");
            Assert.Equal(403, anon.Post("auth/login", new { username = "assistant", pin = "2222", station = "L1" }).Status);
            Assert.True(_t.Count("SELECT COUNT(*) FROM audit_log") > before, "a sign-in by a removed user left no record");
        }

        // ── text and codes ───────────────────────────────────────────────────
        [Fact]
        public void Sinhala_long_and_quoted_names_survive_search_sale_and_bill()
        {
            var shop = QaSeed.Awkward(_t);
            Assert.Equal(QaSeed.Sinhala, (string)shop.Till.Get("items/search?q=QA-PARA").Body["items"].Single()["name"]);
            Assert.Single(shop.Till.Get("items/search?q=" + Uri.EscapeDataString("100% =SUM")).Body["items"]);
            var bill = QaSeed.Sell(shop.Till, QaSeed.Batch(_t, shop.Sachet, "S1"), 1, 1);
            Assert.Contains("O'Brien's", (string)shop.Till.Get("bills/" + bill["id"]).Body["lines"][0]["name"]);
        }

        [Fact]
        public void A_Sinhala_name_can_be_searched_for()
        {
            var shop = QaSeed.Awkward(_t);
            var found = shop.Till.Get("items/search?q=" + Uri.EscapeDataString(QaSeed.Sinhala.Substring(0, 4))).Body;
            Assert.Equal(1, (int)found["total"]);
        }

        [Fact]
        public void Item_codes_that_differ_only_in_case_are_duplicates()
        {
            var owner = _t.Login("owner");
            owner.Ok("items", new { code = "abc-1", name = "one" });
            Assert.Equal(409, owner.Post("items", new { code = "ABC-1", name = "two" }).Status);
        }

        [Fact]
        public void A_blank_display_name_is_not_accepted_on_edit()
        {
            var owner = _t.Login("owner");
            var cashier = _t.Login("cashier", "C");
            owner.Send("PATCH", "/api/v1/users/" + cashier.UserId, new { display_name = "   " });
            Assert.NotEqual("", (_t.Sql(c => c.Text("SELECT display_name FROM users WHERE username='cashier'")) ?? "").Trim());
        }
    }
}
