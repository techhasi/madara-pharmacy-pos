using System;
using System.Linq;
using Newtonsoft.Json.Linq;
using Xunit;

namespace Madara.Tests
{
    public sealed class PriceTests : IDisposable
    {
        private readonly TestService _t = new TestService();
        public void Dispose() => _t.Dispose();

        private long Selling((int Item, int Batch) s)
            => _t.Count($"SELECT selling_price_cents FROM item_prices WHERE item_id={s.Item} ORDER BY id DESC LIMIT 1");

        private static JObject Change(string mode, int bps, int? wholesale = null, int round = 0, string q = null, bool all = true, string manufacturer = null)
            => JObject.FromObject(new { mode, selling_bps = bps, wholesale_bps = wholesale, round_to_cents = round, q, all, manufacturer });

        private static JObject Apply(Session s, JObject request)
        {
            var preview = s.Ok("prices/bulk-preview", request);
            request["token"] = preview["token"];
            return s.Ok("prices/bulk-apply", request);
        }

        [Fact]
        public void Preview_saves_nothing_and_flags_below_cost_and_printed_retail()
        {
            var a = _t.Stock(price: 2500, cost: 2000);
            _t.Sql("UPDATE grn_lines SET retail_price_cents=2500, retail_per_unit=1");
            var owner = _t.Login("owner", "O1");
            var row = owner.Ok("prices/bulk-preview", Change("percent", -3000, -1000))["rows"].Single();
            Assert.Equal(2500, (long)row["old_selling_cents"]);
            Assert.Equal(1750, (long)row["new_selling_cents"]);
            Assert.Equal(2250, (long)row["new_wholesale_cents"]);
            Assert.True((bool)row["below_cost"]);
            Assert.True((bool)row["off_retail"]);
            Assert.Equal(2500, (long)row["retail_cents"]);
            Assert.Equal(2500, Selling(a));
            Assert.Equal(0, _t.Count("SELECT COUNT(*) FROM audit_log WHERE action='price_bulk'"));
        }

        [Fact]
        public void Apply_writes_a_bulk_price_row_each_and_one_audit_entry()
        {
            var a = _t.Stock(price: 2500, cost: 2000);
            var b = _t.Stock(price: 3333, cost: 1000);
            var owner = _t.Login("owner", "O1");
            Assert.Equal(2, (int)Apply(owner, Change("percent", 500, round: 100))["changed"]);
            Assert.Equal(2700, Selling(a));      // 2625 rounded up to the rupee
            Assert.Equal(3500, Selling(b));      // 3499.65 -> 3500
            Assert.Equal(2500, _t.Count($"SELECT wholesale_price_cents FROM item_prices WHERE item_id={a.Item} ORDER BY id DESC LIMIT 1"));
            Assert.Equal(2, _t.Count("SELECT COUNT(*) FROM item_prices WHERE change_reason='bulk'"));
            Assert.Equal(1, _t.Count("SELECT COUNT(*) FROM audit_log WHERE action='price_bulk'"));

            Apply(owner, Change("margin", 2500, q: "Medicine 2", all: false));
            Assert.Equal(1250, Selling(b));
            Assert.Equal(2700, Selling(a));
        }

        [Fact]
        public void A_stale_preview_and_a_failure_half_way_change_nothing()
        {
            var a = _t.Stock(price: 2500);
            var b = _t.Stock(price: 2500);
            var owner = _t.Login("owner", "O1");
            var request = Change("percent", 1000);
            request["token"] = owner.Ok("prices/bulk-preview", request)["token"];
            _t.Sql($@"INSERT INTO item_prices(item_id,cost_cents,selling_price_cents,wholesale_price_cents)
                      VALUES({a.Item},2000,2600,2600)");
            var stale = owner.Post("prices/bulk-apply", request);
            Assert.Equal(409, stale.Status);
            Assert.Equal("preview_stale", stale.Code);
            Assert.Equal(2500, Selling(b));

            request["token"] = owner.Ok("prices/bulk-preview", request)["token"];
            _t.Sql($"CREATE TRIGGER t_fail BEFORE INSERT ON item_prices WHEN NEW.item_id={b.Item} BEGIN SELECT RAISE(ABORT,'no'); END");
            Assert.Equal(500, owner.Post("prices/bulk-apply", request).Status);
            Assert.Equal(2600, Selling(a));
            Assert.Equal(2500, Selling(b));
            Assert.Equal(0, _t.Count("SELECT COUNT(*) FROM audit_log WHERE action='price_bulk'"));
        }

        [Fact]
        public void A_new_cost_or_printed_retail_after_the_preview_refuses_the_apply()
        {
            var a = _t.Stock(price: 2500, cost: 2000);
            _t.Sql("UPDATE grn_lines SET retail_price_cents=2500, retail_per_unit=1");
            var owner = _t.Login("owner", "O1");
            var request = Change("percent", 1000);
            void Refused()
            {
                var r = owner.Post("prices/bulk-apply", request);
                Assert.Equal(409, r.Status);
                Assert.Equal("preview_stale", r.Code);
                Assert.Equal(2500, Selling(a));
                request["token"] = owner.Ok("prices/bulk-preview", request)["token"];
            }
            request["token"] = owner.Ok("prices/bulk-preview", request)["token"];
            // goods received at a new cost, the selling price unchanged
            _t.Sql($@"INSERT INTO item_prices(item_id,cost_cents,selling_price_cents,wholesale_price_cents)
                      VALUES({a.Item},2900,2500,2500)");
            Refused();
            _t.Sql("UPDATE grn_lines SET retail_price_cents=2600");
            Refused();
            Assert.Equal(1, (int)owner.Ok("prices/bulk-apply", request)["changed"]);
        }

        [Fact]
        public void A_slip_saved_before_keeps_its_price()
        {
            var a = _t.Stock(price: 2500);
            var till = _t.Till();
            int slip = (int)till.Ok("slips", new { lines = new[] { TestService.Line(a, 2) } })["id"];
            Apply(_t.Login("owner", "O1"), Change("percent", 1000));
            var bill = till.Ok("bills", new { slip_id = slip, type = "retail", payments = TestService.Cash(5000) });
            Assert.Equal(5000, (long)bill["net_cents"]);
            Assert.Equal(2500, _t.Count("SELECT unit_price_cents FROM bill_lines"));
        }

        [Fact]
        public void Choosing_items_and_refusals()
        {
            var a = _t.Stock();
            var b = _t.Stock();
            _t.Sql($"UPDATE items SET manufacturer='Acme' WHERE id={a.Item}");
            var owner = _t.Login("owner", "O1");
            Assert.Single(owner.Ok("prices/bulk-preview", Change("percent", 100, all: false, manufacturer: "acme"))["rows"]);
            Assert.Equal(400, owner.Post("prices/bulk-preview", Change("percent", 100, all: false)).Status);
            Assert.Equal(400, owner.Post("prices/bulk-preview", Change("percent", -10000)).Status);
            Assert.Equal(400, owner.Post("prices/bulk-preview", Change("other", 1)).Status);
            Assert.Equal(400, owner.Post("prices/bulk-preview", Change("percent", 1, round: 7)).Status);
            Assert.Equal(400, owner.Post("prices/bulk-apply", Change("percent", 100)).Status);      // no preview
            Assert.Equal("Acme", (string)owner.Get("prices/bulk-filters").Body["manufacturers"].Single());

            var preparer = _t.Login("preparer", "P1");
            Assert.Equal(403, preparer.Post("prices/bulk-preview", Change("percent", 100)).Status);
            Assert.Equal(403, preparer.Post("prices/bulk-apply", Change("percent", 100)).Status);
            Assert.Equal(403, preparer.Get("prices/bulk-filters").Status);
            Assert.Equal(403, preparer.Get("reports/price-comparison").Status);
            _t.Sql("UPDATE users SET can_manage_stock=1 WHERE username='preparer'");
            Assert.Equal(200, preparer.Post("prices/bulk-preview", Change("percent", 100)).Status);
        }

        [Fact]
        public void Comparison_shows_each_suppliers_last_cost_and_marks_the_cheapest()
        {
            var a = _t.Stock(price: 2500, cost: 2000);
            var owner = _t.Login("owner", "O1");
            int cheap = (int)owner.Ok("suppliers", new { name = "Cheap" })["id"];
            void Receive(int supplier, long cost, string invoice, int daysAgo)
            {
                int id = (int)owner.Ok("grns", new
                {
                    supplier_id = supplier, invoice_no = invoice, invoice_date = TestService.Date(-daysAgo),
                    invoice_gross_cents = cost, invoice_discount_cents = 0, invoice_total_cents = cost,
                    lines = new[] { new { item_id = a.Item, batch_no = invoice, expiry_date = TestService.Date(300), received_qty = 1,
                                          unit_cost_cents = cost, selling_price_cents = 2500, wholesale_price_cents = 2500 } }
                })["id"];
                owner.Ok($"grns/{id}/confirm");
            }
            Receive(cheap, 900, "OLD", 400);       // more than 12 months old: ignored
            Receive(cheap, 1500, "C1", 20);
            Receive(cheap, 1800, "C2", 10);        // the latest from this supplier counts
            var rows = owner.Get("reports/price-comparison").Body["rows"];
            Assert.Equal(2, rows.Count());
            Assert.Equal("Cheap", (string)rows[0]["supplier"]);
            Assert.Equal(1800, (long)rows[0]["cost_cents"]);
            Assert.True((bool)rows[0]["cheapest"]);
            Assert.False((bool)rows[1]["cheapest"]);
            Assert.Equal(2800, (long)rows[0]["margin_bps"]);     // (2500-1800)/2500
            Assert.Empty(owner.Get("reports/price-comparison?q=nothing").Body["rows"]);
        }
    }
}
