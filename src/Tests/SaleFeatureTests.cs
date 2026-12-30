using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Madara.Service.Handlers;
using Newtonsoft.Json.Linq;
using Xunit;
using static Madara.Tests.TestService;

namespace Madara.Tests
{
    /// <summary>Held sales, quotations, wholesale, batch choice, same-generic alternatives and favourites.</summary>
    public sealed class SaleFeatureTests : IDisposable
    {
        private readonly TestService _t = new TestService();
        public void Dispose() => _t.Dispose();

        private static object Held(string name, params object[] lines) => new { lines, hold = true, hold_name = name };

        private long Available(Session s, (int Item, int Batch) x)
            => (long)s.Get($"items/{x.Item}/batches").Body["batches"].Single(b => (int)b["id"] == x.Batch)["available_qty"];

        // ── held sales ───────────────────────────────────────────────────────
        [Fact] public void A_held_sale_keeps_its_stock_and_is_not_offered_for_payment()
        {
            var x = _t.Stock(qty: 10);
            var a = _t.Login("assistant", "A1");
            var held = a.Ok("slips", Held("Kumari", Line(x, 4)));
            Assert.Equal(6, Available(a, x));

            var cashier = _t.Till("C1");
            Assert.Empty(cashier.Get("slips?status=open").Body["slips"]);
            Assert.Empty(cashier.Get("slips?slip_no=" + held["slip_no"]).Body["slips"]);
            var paid = cashier.Post("bills", new { slip_id = (int)held["id"], payments = Cash(10000) });
            Assert.Equal(409, paid.Status);
            Assert.Equal("slip_held", paid.Code);
            Assert.Equal(10, _t.Remaining(x));
            Assert.Equal(0, (int)_t.Login("owner").Get("reports/dashboard").Body["open_slips"]);

            var row = Assert.Single(_t.Login("preparer", "P2").Get("holds").Body["holds"]);
            Assert.Equal("Kumari", (string)row["name"]);
            Assert.Equal(10000, (long)row["total_cents"]);
        }

        [Fact] public void Another_counter_resumes_a_held_sale_once_and_its_stock_stays_reserved()
        {
            var x = _t.Stock(qty: 10);
            var held = _t.Login("assistant", "A1").Ok("slips", Held("", Line(x, 4)));
            var other = _t.Login("cashier", "C2");
            Assert.Equal((string)held["slip_no"], (string)other.Get("holds").Body["holds"][0]["name"]);   // no name: the slip number

            var back = other.Ok($"holds/{held["id"]}/resume");
            Assert.Equal(4, (int)back["lines"][0]["qty"]);
            Assert.Equal(x.Batch, (int)back["lines"][0]["batch_id"]);
            Assert.Equal(6, Available(other, x));
            Assert.Empty(other.Get("holds").Body["holds"]);
            Assert.Equal(409, _t.Login("assistant", "A3").Post($"holds/{held["id"]}/resume").Status);
        }

        [Fact] public void A_resumed_sale_cannot_lose_its_last_units_to_another_counter()
        {
            var x = _t.Stock(qty: 4);
            var a = _t.Login("assistant", "A1");
            var b = _t.Login("assistant", "A2");
            var held = a.Ok("slips", Held("Kumari", Line(x, 4)));
            _t.Sql($"UPDATE slips SET expires_at=datetime('now','+1 minute') WHERE id={held["id"]}");
            a.Ok($"holds/{held["id"]}/resume");

            // the time limit starts again, so the hold does not lapse while the sale is being edited
            Assert.Equal(1, _t.Count($"SELECT COUNT(*) FROM slips WHERE id={held["id"]} AND expires_at > datetime('now','+20 minutes')"));
            Assert.Equal(409, b.Post("slips", new { lines = new[] { Line(x) } }).Status);
            var cashier = _t.Till("C1");
            Assert.Equal("slip_held", cashier.Post("bills", new { slip_id = (int)held["id"], payments = Cash(10000) }).Code);

            // saving more than there is leaves the reservation as it was
            Assert.Equal(409, a.Post("slips", new { lines = new[] { Line(x, 5) }, resumed_slip_id = (int)held["id"] }).Status);
            Assert.Equal(0, Available(a, x));

            var body = new { lines = new[] { Line(x, 3) }, resumed_slip_id = (int)held["id"] };
            a.Ok("slips", body);
            Assert.Equal(1, Available(a, x));
            Assert.Equal("hold_gone", a.Post("slips", body).Code);      // one resumed sale makes one slip
            Assert.Equal(1, Available(a, x));
        }

        [Fact] public void Chosen_staff_may_sell_wholesale()
        {
            var x = _t.Stock();
            var body = new { lines = new[] { Line(x) }, wholesale = true, buyer_name = "City Clinic" };
            var a = _t.Login("assistant", "A1");
            Assert.Equal("wholesale_not_allowed", a.Post("slips", body).Code);
            _t.Sql("UPDATE users SET can_manage_stock=1 WHERE username='assistant'");
            Assert.NotEqual(403, a.Post("slips", body).Status);
        }

        [Fact] public void Held_sales_are_discarded_or_expire_like_slips()
        {
            var x = _t.Stock(qty: 10);
            var a = _t.Login("assistant", "A1");
            var first = a.Ok("slips", Held("one", Line(x, 3)));
            var second = a.Ok("slips", Held("two", Line(x, 2)));
            a.Ok($"holds/{first["id"]}/discard");
            Assert.Equal(8, Available(a, x));

            _t.Sql($"UPDATE slips SET expires_at=datetime('now','-1 minute') WHERE id={second["id"]}");
            Assert.Equal(409, a.Post($"holds/{second["id"]}/resume").Status);     // before the sweep has run
            Assert.Equal(1, SlipHandler.ExpireDue());
            Assert.Equal(10, Available(a, x));
            Assert.Empty(a.Get("holds").Body["holds"]);

            var slip = a.Ok("slips", new { lines = new[] { Line(x) } });
            Assert.Equal(404, a.Post($"holds/{slip["id"]}/resume").Status);       // an ordinary slip is not a held sale
        }

        [Fact] public void A_hold_and_a_slip_cannot_both_take_the_last_unit()
        {
            var x = _t.Stock(qty: 1);
            var counters = new[] { _t.Login("assistant", "A1"), _t.Login("assistant", "A2") };
            var gate = new Barrier(2);
            var results = counters.Select((s, i) => Task.Factory.StartNew(() =>
            {
                gate.SignalAndWait();
                return s.Post("slips", i == 0 ? Held("last", Line(x)) : (object)new { lines = new[] { Line(x) } }).Status;
            }, TaskCreationOptions.LongRunning)).ToArray();
            Task.WaitAll(results);
            Assert.Equal(new[] { 201, 409 }, results.Select(r => r.Result).OrderBy(r => r));
        }

        // ── quotations ───────────────────────────────────────────────────────
        [Fact] public void A_quotation_prices_the_lines_without_reserving_stock()
        {
            var x = _t.Stock(qty: 3, price: 2500);
            var a = _t.Login("assistant", "A1");
            var quote = a.Ok("quotations", new { lines = new[] { new { item_id = x.Item, qty = 3, unit_price_cents = 1 } } });
            Assert.Equal("QT000001", (string)quote["quote_no"]);
            Assert.Equal(7500, (long)quote["total_cents"]);              // the shop's price, not the counter's
            Assert.Equal(Date(7), (string)quote["valid_until"]);
            Assert.Equal(3, Available(a, x));
            Assert.Equal(0, _t.Count("SELECT COUNT(*) FROM slips") + _t.Count("SELECT COUNT(*) FROM stock_reservations"));

            var owner = _t.Login("owner");
            Assert.Equal(400, owner.Send("PUT", "/api/v1/settings/quote_valid_days", new { value = "0" }).Status);
            Assert.Equal(200, owner.Send("PUT", "/api/v1/settings/quote_valid_days", new { value = "14" }).Status);
            Assert.Equal(Date(14), (string)a.Ok("quotations", new { lines = new[] { new { item_id = x.Item, qty = 1 } } })["valid_until"]);

            Assert.Equal(2, a.Get("quotations").Body["quotations"].Count());
            Assert.Equal("Medicine 1", (string)a.Get("quotations/" + quote["id"]).Body["lines"][0]["name"]);
            Assert.Equal(403, _t.Login("pharmacist").Get("quotations").Status);
        }

        // ── wholesale ────────────────────────────────────────────────────────
        [Fact] public void Only_the_owner_sells_wholesale_at_the_wholesale_price_to_a_named_buyer()
        {
            var x = _t.Stock(qty: 10, price: 2500);
            _t.Sql("UPDATE item_prices SET wholesale_price_cents=2000");
            var lines = new[] { Line(x, 2, 2000) };
            var owner = _t.Login("owner", "O1");

            foreach (var role in new[] { "assistant", "preparer", "cashier" })
                Assert.Equal(403, _t.Login(role, "W1").Post("slips", new { lines, wholesale = true, buyer_name = "City Clinic" }).Status);
            Assert.Equal(403, _t.Login("cashier", "W1").Post("quotations", new { lines = new[] { new { item_id = x.Item, qty = 1 } }, wholesale = true, buyer_name = "x" }).Status);
            Assert.Equal(400, owner.Post("slips", new { lines, wholesale = true, buyer_name = " " }).Status);
            Assert.Equal("price_mismatch", owner.Post("slips", new { lines = new[] { Line(x, 2, 2500) }, wholesale = true, buyer_name = "City Clinic" }).Code);
            Assert.Equal("price_mismatch", owner.Post("slips", new { lines }).Code);       // the wholesale price is not for retail

            var slip = owner.Ok("slips", new { lines, wholesale = true, buyer_name = "City Clinic" });
            var cashier = _t.Till("C1");
            var bill = cashier.Ok("bills", new { slip_id = (int)slip["id"], type = "retail", payments = Cash(4000) });
            var detail = cashier.Get("bills/" + bill["id"]).Body;
            Assert.Equal("wholesale", (string)detail["type"]);
            Assert.Equal("City Clinic", (string)detail["buyer_name"]);

            var retail = owner.Ok("slips", new { lines = new[] { Line(x, 1, 2500) } });
            Assert.Equal(422, cashier.Post("bills", new { slip_id = (int)retail["id"], type = "wholesale", payments = Cash(2500) }).Status);
            cashier.Ok("bills", new { slip_id = (int)retail["id"], payments = Cash(2500) });
            Assert.Equal(new[] { "normal", "wholesale" }, cashier.Get("bills").Body["bills"].Select(b => (string)b["type"]));
        }

        [Fact] public void Resuming_a_held_wholesale_sale_is_for_the_owner()
        {
            var x = _t.Stock();
            var held = _t.Login("owner", "O1").Ok("slips", new { lines = new[] { Line(x) }, hold = true, wholesale = true, buyer_name = "City Clinic" });
            Assert.Equal(403, _t.Login("assistant", "A1").Post($"holds/{held["id"]}/resume").Status);
            Assert.Equal("City Clinic", (string)_t.Login("owner", "O1").Ok($"holds/{held["id"]}/resume")["buyer_name"]);
        }

        // ── batch choice ─────────────────────────────────────────────────────
        [Fact] public void A_slip_may_take_a_later_batch_and_reserves_that_batch_only()
        {
            var x = _t.Stock(qty: 5, expiryDays: 30);
            _t.Sql($@"INSERT INTO batches(item_id,batch_no,expiry_date,received_qty,remaining_qty,cost_cents)
                      SELECT item_id,'LATER','{Date(300)}',5,5,cost_cents FROM batches WHERE id={x.Batch}");
            var later = (x.Item, (int)_t.Count("SELECT id FROM batches WHERE batch_no='LATER'"));
            var a = _t.Login("assistant", "A1");

            a.Ok("slips", new { lines = new[] { Line(later, 5) } });
            Assert.Equal(0, Available(a, later));
            Assert.Equal(5, Available(a, x));
            Assert.Equal(409, a.Post("slips", new { lines = new[] { Line(later) } }).Status);
        }

        // ── alternatives ─────────────────────────────────────────────────────
        [Fact] public void Alternatives_share_the_generic_name_and_come_cheapest_first()
        {
            var brand = _t.Stock(price: 3000);
            var dear = _t.Stock(price: 3500);
            var cheap = _t.Stock(qty: 4, price: 1500);
            var other = _t.Stock(price: 100);
            var gone = _t.Stock(price: 200);
            _t.Sql($"UPDATE items SET generic_name='Paracetamol 500mg' WHERE id IN ({brand.Item},{dear.Item},{gone.Item})");
            _t.Sql($"UPDATE items SET generic_name=' paracetamol 500MG ' WHERE id={cheap.Item}");
            _t.Sql($"UPDATE items SET generic_name='Ibuprofen' WHERE id={other.Item}");
            _t.Sql($"UPDATE items SET active=0 WHERE id={gone.Item}");

            var found = _t.Login("assistant").Get($"items/{brand.Item}/alternatives").Body["items"];
            Assert.Equal(new[] { cheap.Item, dear.Item }, found.Select(i => (int)i["id"]));
            Assert.Equal(4, (int)found[0]["available_qty"]);
            Assert.All(found, i => Assert.Null((long?)i["cost_cents"]));

            var none = _t.Stock();
            Assert.Empty(_t.Login("assistant").Get($"items/{none.Item}/alternatives").Body["items"]);
            Assert.Equal(404, _t.Login("assistant").Get("items/999/alternatives").Status);
        }

        // ── favourites ───────────────────────────────────────────────────────
        [Fact] public void The_owner_sets_up_to_twelve_favourites_in_order()
        {
            var items = Enumerable.Range(0, 13).Select(_ => _t.Stock().Item).ToArray();
            var owner = _t.Login("owner");
            var assistant = _t.Login("assistant");
            Reply Put(Session s, params int[] ids) => s.Send("PUT", "/api/v1/favourites", new { item_ids = ids });

            Assert.Equal(403, Put(assistant, items[0]).Status);
            Assert.Equal(422, Put(owner, items).Status);
            Assert.Equal(400, Put(owner, items[0], items[0]).Status);
            Assert.Equal(200, Put(owner, items[2], items[0]).Status);
            Assert.Equal(422, Put(owner, items[1], 999).Status);        // and nothing changes
            Assert.Equal(new[] { items[2], items[0] }, assistant.Get("favourites").Body["items"].Select(i => (int)i["id"]));
        }
    }
}
