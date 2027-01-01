using System;
using System.Collections.Generic;
using System.Linq;
using Xunit;

namespace Madara.Tests
{
    /// <summary>Hunt 4: the role table of the whole service, and stock that could reach a removed product (OQ-388).</summary>
    public sealed class QaHunt4Tests : IDisposable
    {
        private readonly TestService _t = new TestService();
        public void Dispose() => _t.Dispose();

        // Who may call each route, from docs/api-contract.md: O owner, A assistant, C cashier, H pharmacist, P preparer.
        // Nobody here is chosen staff, so "owner or chosen staff" is O. The assistant's credit note setting is off.
        private const string Table = @"
            GET items/search OACHP; GET items/1 OACHP; GET items/1/batches OACHP; GET items/1/alternatives OACHP; GET items OHP; POST items O;
            GET items/1/details O; PUT items/1 O; POST items/1/deactivate O; GET stock-adjustments O; POST stock-adjustments O; POST free-stock O;
            GET suppliers OP; POST slips OACP; GET slips CO; POST slips/1/cancel PCO; GET holds OACP; POST holds/1/resume OACP; POST holds/1/discard OACP;
            POST bills CO; GET bills CHO; GET bills/1 CHO; POST bills/1/dispense HO; POST bills/1/cancel O; POST bills/1/reprint CO;
            POST credit-notes CO; GET credit-notes?cn_no=CN000001 ACO; POST credit-notes/1/refunds CO; POST credit-notes/1/apply-to-account CO;
            GET card-companies CO; GET cash-movements O; POST cash-movements/1/reverse O; POST customers/1/deactivate O; POST users/1/deactivate O;
            POST quotations/1/remove OACP; POST shifts/open CHO; POST shifts/1/close CHO; POST shifts/1/cash-movements CO; GET shifts/current OACHP;
            GET settings O; PUT settings/shop_name O; GET users O; POST users O; PATCH users/1 O;
            POST prescriptions OAHP; GET prescriptions HO; GET prescriptions/1 HO; POST prescriptions/1/delete O;
            POST grns O; POST grns/1/confirm O; GET grns/check O; GET suppliers/1/items O;
            GET reports/daily-summary O; GET reports/cashier-summary?shift_id=1 CO; GET reports/expiring-batches PHO;
            GET reports/sales O; GET reports/medicines O; GET reports/medicines/filters O; GET reports/stock O; GET reports/purchases O;
            GET reports/dashboard O; GET reports/profit-loss O; GET reports/exceptions O; GET reports/non-moving O;
            GET supplier-accounts PO; PATCH suppliers/1 PO; POST suppliers/1/deactivate O; GET suppliers/1/statement PO; GET suppliers/1/batches PO;
            POST supplier-payments O; POST supplier-returns PO; GET supplier-returns/1 PO;
            GET cheques OP; POST cheques O; GET bank-accounts O; POST bank-accounts O; POST bank-accounts/1/deactivate O;
            GET bank-deposits O; POST bank-deposits O; POST supplier-payments/1/reverse O; POST customer-payments/1/reverse O;
            POST bank-deposits/1/reverse O; POST cheques/1/reverse O;
            GET sms O; PUT sms O; POST sms/test O; POST sms/test-send O; POST sms/held/send O; POST sms/held/discard O;
            GET messages O; POST messages O; POST messages/1/cancel O; POST messages/1/retry O;
            GET reports/closing-message O; POST reports/closing-message/send O; PUT attendance/1 O; POST attendance/1/delete O;
            GET targets O; PUT targets O; GET commission O; PUT commission/rates O;
            POST insurers O; PUT insurers/1 O; GET insurers CHO; GET claims CHO; POST claims CHO; GET claims/1 CHO; POST claims/1/print CHO; POST claims/1/delete O;
            GET customers/search OACHP; POST customers OACH; PUT customers/1 OACH; POST customers/1/anonymise O; GET customers/1/history CHO;
            GET customers/1/statement CHO; POST customers/1/payments CO; POST customers/1/loyalty/redeem-preview CO;
            POST backup/run O;
            GET stock-counts OHP; POST stock-counts OHP; PUT stock-counts/1/lines OHP; POST stock-counts/1/post O; POST stock-counts/1/cancel O";

        private static IEnumerable<(string Method, string Path, string Who)> Routes()
            => Table.Split(';').Select(e => e.Trim().Split(' ')).Select(p => (p[0], p[1], p[2]));

        [Fact] public void Each_role_is_refused_by_the_service_on_every_route_that_is_not_theirs()
        {
            var roles = new[] { ('O', "owner"), ('A', "assistant"), ('C', "cashier"), ('H', "pharmacist"), ('P', "preparer") };
            var wrong = new List<string>();
            foreach (var (letter, name) in roles.Skip(1))
            {
                var s = _t.Login(name, "T-" + name);
                foreach (var (method, path, who) in Routes())
                {
                    bool allowed = who.Contains(letter);
                    if (allowed && method != "GET") continue;       // writes by a permitted role are covered by the flow tests
                    // these two check the body before the role, so they need one that passes
                    object body = method == "GET" ? null
                        : path == "items" ? new { code = "X1", name = "X" }
                        : path == "credit-notes" ? new { reason = "r", lines = new[] { new { item_id = 1, qty = 1, unit_price_cents = 1 } } }
                        : (object)new { };
                    var r = s.Send(method, "/api/v1/" + path, body);
                    if (allowed ? r.Status == 401 || r.Status == 403 : r.Status != 403)
                        wrong.Add($"{name} {method} {path} -> {r.Status} (allowed: {who})");
                }
            }
            Assert.Empty(wrong);
        }

        [Fact] public void No_token_a_forged_one_and_a_signed_out_one_are_refused_everywhere()
        {
            var signedOut = _t.Login("owner");
            Assert.Equal(204, signedOut.Post("auth/logout").Status);
            var forged = _t.Anonymous();
            forged.Token = Convert.ToBase64String(new byte[32]);
            var wrong = new List<string>();
            foreach (var s in new[] { _t.Anonymous(), forged, signedOut })
                foreach (var (method, path, _) in Routes())
                {
                    var r = s.Send(method, "/api/v1/" + path, method == "GET" ? null : new { });
                    if (r.Status != 401) wrong.Add($"{method} {path} -> {r.Status}");
                }
            Assert.Empty(wrong);
        }

        // ── a removed product takes no stock ─────────────────────────────────
        private (Session Owner, (int Item, int Batch) Stock) Removed()
        {
            var x = _t.Stock(qty: 2);
            var owner = _t.Login("owner", "ADMIN");
            owner.Ok("stock-adjustments", new { lines = new[] { new { batch_id = x.Batch, counted_qty = 0, reason = "counted" } } });
            owner.Ok($"items/{x.Item}/deactivate");
            return (owner, x);
        }

        [Fact]
        public void A_receipt_saved_before_its_product_was_removed_is_not_confirmed_onto_it()
        {
            var x = _t.Stock(qty: 2);
            var owner = _t.Login("owner", "ADMIN");
            var saved = owner.Post("grns", Grn(x));
            Assert.Equal(201, saved.Status);
            // left over from before this rule: the product removed with a receipt still waiting
            _t.Sql($"UPDATE items SET active=0, removed_at='2027-01-01 10:00:00' WHERE id={x.Item}");
            long before = OnHand(x.Item);

            var refused = owner.Post($"grns/{saved.Body["id"]}/confirm");
            Assert.Equal(409, refused.Status);
            Assert.Equal("item_removed", refused.Code);
            Assert.Contains((string)owner.Get($"items/{x.Item}").Body["name"], (string)refused.Body["error"]);
            Assert.Equal(before, OnHand(x.Item));
            Assert.Equal(1, _t.Count("SELECT COUNT(*) FROM grns WHERE status='pending'"));
        }

        private object Grn((int Item, int Batch) x) => new
        {
            supplier_id = (int)_t.Count("SELECT id FROM suppliers LIMIT 1"), invoice_no = "AGAIN", invoice_date = TestService.Date(0),
            invoice_gross_cents = 2000, invoice_discount_cents = 0, invoice_total_cents = 2000,
            lines = new[] { new { item_id = x.Item, batch_no = "NEW", expiry_date = TestService.Date(90), ordered_qty = 1, received_qty = 1,
                                  free_qty = 0, unit_cost_cents = 2000, selling_price_cents = 2500, wholesale_price_cents = 2500 } }
        };

        private object Free((int Item, int Batch) x) => new
        {
            item_id = x.Item, supplier_id = (int)_t.Count("SELECT id FROM suppliers LIMIT 1"), batch_no = "FREE",
            expiry_date = TestService.Date(90), qty = 3
        };

        private static object Up((int Item, int Batch) x) => new { lines = new[] { new { batch_id = x.Batch, qty_change = 4, reason = "counted" } } };

        private long OnHand(int item) => _t.Count($"SELECT COALESCE(SUM(remaining_qty),0) FROM batches WHERE item_id={item}");

        [Theory]
        [InlineData("grns")]
        [InlineData("free-stock")]
        [InlineData("stock-adjustments")]
        public void A_removed_product_takes_no_stock_until_it_is_added_again(string route)
        {
            var (owner, x) = Removed();
            object body = route == "grns" ? Grn(x) : route == "free-stock" ? Free(x) : Up(x);

            var refused = owner.Post(route, body);
            Assert.Equal(409, refused.Status);
            Assert.Equal("item_removed", refused.Code);
            Assert.Equal(0, OnHand(x.Item));
            Assert.Equal(0, _t.Count("SELECT COUNT(*) FROM grns WHERE status='pending'"));

            var item = owner.Get($"items/{x.Item}").Body;
            owner.Ok("items", new { code = (string)item["code"], name = (string)item["name"] });
            Assert.Equal(201, owner.Post(route, body).Status);
        }

        [Fact] public void A_stock_count_cannot_put_units_on_a_removed_product()
        {
            var x = _t.Stock(qty: 2);
            var owner = _t.Login("owner", "ADMIN");
            int count = (int)owner.Ok("stock-counts", new { name = "Shelf", scope = "all" })["id"];
            owner.Ok("stock-adjustments", new { lines = new[] { new { batch_id = x.Batch, counted_qty = 0, reason = "counted" } } });
            string code = (string)owner.Get($"items/{x.Item}").Body["code"];
            var seen = (string)owner.Get($"stock-counts/{count}/batches?q={code}").Body["batches"][0]["seen"];
            Assert.Equal(200, owner.Send("PUT", $"/api/v1/stock-counts/{count}/lines",
                new { lines = new[] { new { batch_id = x.Batch, counted_qty = 5, seen } } }).Status);
            owner.Ok($"items/{x.Item}/deactivate");

            var review = owner.Get($"stock-counts/{count}?review=true").Body;
            var posted = owner.Ok($"stock-counts/{count}/post", new { revision = (string)review["revision"] });

            Assert.Equal(0, OnHand(x.Item));
            Assert.Equal("open", (string)posted["status"]);
            Assert.Equal(x.Batch, (int)posted["refused"][0]["batch_id"]);
        }
    }
}
