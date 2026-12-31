using System.Linq;
using Xunit;
using static Madara.Tests.TestService;

namespace Madara.Tests
{
    /// <summary>Second QA hunt: the defects found (docs/qa/defects.md, "Hunt 2").</summary>
    public sealed class QaHunt2Defects : QaHunt2Base
    {
        [Fact]
        public void Writing_off_damaged_stock_shows_what_was_lost()
        {
            var x = _t.Stock(qty: 10, cost: 2000);
            var owner = Owner();
            owner.Ok("stock-adjustments", new { lines = new[] { new { batch_id = x.Batch, qty_change = -2, reason = "damaged" } } });
            owner.Ok("stock-adjustments", new { lines = new[] { new { batch_id = x.Batch, qty_change = -2, reason = "damaged", from_damaged = true } } });

            var rows = Get(owner, "reports/exceptions?type=stock_adjustment")["rows"];
            var writeOff = rows.Single(r => ((string)r["details"]).Contains("damaged -2"));
            Assert.Equal(-4000, (long)writeOff["amount_cents"]);
        }

        [Fact]
        public void A_reprinted_claim_bill_is_listed_under_reprints()
        {
            var x = _t.Stock();
            var till = _t.Till("C1");
            int claim = Claim(till, Sell(till, x));
            till.Ok($"claims/{claim}/print");
            Assert.True((bool)till.Ok($"claims/{claim}/print")["copy"]);       // the second page is a reprint

            Assert.Single(Get(Owner(), "reports/exceptions?type=reprint")["rows"]);
        }

        [Fact]
        public void A_bulk_price_off_the_printed_retail_is_listed()
        {
            var x = _t.Stock(price: 2500);
            _t.Sql("UPDATE grn_lines SET retail_price_cents=2500, retail_per_unit=1");
            var owner = Owner();
            Assert.Empty(Get(owner, "reports/exceptions?type=off_mrp")["rows"]);
            var preview = owner.Ok("prices/bulk-preview", new { q = Code(x), mode = "percent", selling_bps = 1000 });
            Assert.True((bool)preview["rows"][0]["off_retail"]);
            owner.Ok("prices/bulk-apply", new { q = Code(x), mode = "percent", selling_bps = 1000, token = (string)preview["token"] });

            var row = Assert.Single(Get(owner, "reports/exceptions?type=off_mrp")["rows"]);
            Assert.Equal(250, (long)row["amount_cents"]);
        }

        [Fact]
        public void Each_day_gets_its_closing_message_when_the_last_shift_closes()
        {
            var owner = Owner();
            Assert.Equal(200, Put(owner, "settings/owner_phone", new { value = "0770001111" }).Status);
            var x = _t.Stock(qty: 20);
            var night = _t.Till("C1");                              // opened yesterday evening, still open
            _t.Sql($"UPDATE shifts SET opened_at=strftime('%Y-%m-%dT%H:%M:%fZ','{Date(-1)} 20:00','utc')");
            var day = _t.Till("C2", "owner");                       // opened today
            Sell(day, x, 2);

            int Shift(string user) => (int)_t.Count($"SELECT s.id FROM shifts s JOIN users u ON u.id=s.opened_by WHERE u.username='{user}' AND s.closed_at IS NULL");
            day.Ok($"shifts/{Shift("owner")}/close", new { counted_cash_cents = 5000 });
            night.Ok($"shifts/{Shift("cashier")}/close", new { counted_cash_cents = 0 });    // now no shift is open

            Assert.Equal(1, _t.Count($"SELECT COUNT(*) FROM outbox_messages WHERE kind='closing' AND for_date='{Date(0)}'"));
        }

        [Fact]
        public void A_count_by_supplier_takes_every_batch_that_supplier_delivered()
        {
            var x = _t.Stock(qty: 10);
            var owner = Owner();
            string batchNo = _t.Sql(c => Madara.Service.Db.Text(c, $"SELECT batch_no FROM batches WHERE id={x.Batch}"));
            int second = (int)owner.Ok("suppliers", new { name = "Second" })["id"];
            owner.Ok($"grns/{SaveGrn(owner, second, x.Item, batchNo, 5)}/confirm");
            Assert.Equal(15, _t.Remaining(x));                      // one batch, from both

            int count = NewCount(owner, second);
            Assert.NotNull(Listed(owner, count, x));
        }

        [Fact]
        public void A_phone_number_with_a_digit_that_would_be_dropped_is_refused()
        {
            // U+FF17 is a full width seven: the message would go to 077123456, another number
            var r = Owner().Post("messages", new { phone = "077123456７", body = "Hello" });
            Assert.Equal(400, r.Status);
        }
    }
}
