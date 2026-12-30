using System;
using System.Globalization;
using System.Linq;
using Newtonsoft.Json.Linq;
using Xunit;
using static Madara.Tests.TestService;

namespace Madara.Tests
{
    public sealed class MedicineReportTests : IDisposable
    {
        private readonly TestService _t = new TestService();
        public void Dispose() => _t.Dispose();

        private JObject Sell(Session till, string method, params ((int Item, int Batch) S, int Qty)[] lines)
        {
            var slip = _t.Login("assistant", "A1").Ok("slips", new { lines = lines.Select(l => Line(l.S, l.Qty)).ToArray() });
            long due = lines.Sum(l => 2500L * l.Qty);
            return till.Ok("bills", new { slip_id = (int)slip["id"], type = "retail", payments = new[] { new { method, amount_cents = due, card_company = method == "card" ? "Visa" : null } } });
        }

        private JObject Report(string query = "")
        {
            var r = _t.Login("owner").Get("reports/medicines" + query);
            Assert.True(r.Status == 200, r.Status + " " + r.Body);
            return r.Body;
        }

        private static string Items(JObject report) => string.Join(",", report["items"].Select(i => $"{i["code"]}:{i["qty"]}"));
        private static long N(JToken t, string key) => (long)t[key];

        private void Backdate(JObject bill, string localNoon)
        {
            var utc = DateTime.ParseExact(localNoon, "yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture).ToUniversalTime();
            _t.Sql($"UPDATE bills SET paid_at='{utc:yyyy-MM-dd HH:mm:ss}' WHERE id={bill["id"]}");
        }

        [Fact]
        public void Figures_match_the_bills()
        {
            var a = _t.Stock(qty: 50);
            var b = _t.Stock(qty: 50);
            _t.Stock(qty: 7);                                   // never sold
            _t.Stock(qty: 3, expiryDays: -1);                   // only expired stock
            var cashier = _t.Till("C1");
            Sell(cashier, "cash", (a, 4), (b, 1));
            Sell(cashier, "card", (a, 2));

            var r = Report($"?from={Date(-9)}&to={Date(0)}");
            Assert.Equal("IT1:6,IT2:1,IT3:0,IT4:0", Items(r));
            var first = r["items"][0];
            Assert.Equal(15000, N(first, "net_cents"));
            Assert.Equal(2, N(first, "bills"));
            Assert.Equal(0.6m, (decimal)first["avg_per_day"]);          // 6 over 10 days
            Assert.Equal(44, N(first, "on_hand_qty"));
            Assert.Equal(Date(0), (string)first["last_sold"]);
            Assert.Equal("Medicine 1", (string)first["name"]);
            Assert.Null((string)r["items"][2]["last_sold"]);         // never sold
            Assert.Equal(0, N(r["items"][3], "on_hand_qty"));
            var t = r["totals"];
            Assert.Equal("2:7:17500:2:0", $"{t["medicines_sold"]}:{t["qty"]}:{t["net_cents"]}:{t["bills"]}:{t["returned_qty"]}");
            Assert.Equal(10, r["series"].Count());
            Assert.Equal(7, N(r["series"].Last, "qty"));
            Assert.Equal(17500, N(r["series"].Last, "net_cents"));
            Assert.Equal(4, (int)r["total"]);
        }

        [Fact]
        public void Day_and_month_buckets_use_the_local_date_and_the_pivot_has_the_same_numbers()
        {
            var a = _t.Stock(qty: 50);
            var b = _t.Stock(qty: 50);
            var cashier = _t.Till("C1");
            Backdate(Sell(cashier, "cash", (a, 1)), "2026-03-01 00:30");
            Backdate(Sell(cashier, "cash", (a, 2), (b, 5)), "2026-04-10 23:30");
            Backdate(Sell(cashier, "cash", (a, 4)), "2026-04-11 12:00");      // after the range

            const string range = "?from=2026-02-28&to=2026-04-10";
            var days = Report(range)["series"];
            Assert.Equal(42, days.Count());
            Assert.Equal(1, N(days[1], "qty"));
            Assert.Equal(7, N(days.Last, "qty"));
            Assert.Equal("2026-02-01:0,2026-03-01:1,2026-04-01:7",
                string.Join(",", Report(range + "&group=month")["series"].Select(m => $"{m["start"]}:{m["qty"]}")));

            var pivot = Report(range + "&group=month&format=pivot");
            Assert.Equal("2026-02-01,2026-03-01,2026-04-01", string.Join(",", pivot["columns"].Select(c => (string)c)));
            Assert.Equal(2, (int)pivot["total"]);
            Assert.Equal("IT2=0|0|5=5,IT1=0|1|2=3", string.Join(",", pivot["rows"].Select(
                x => $"{x["code"]}={string.Join("|", x["values"].Select(v => (long)v))}={x["total"]}")));
            // last sold is not limited to the range
            Assert.Equal("2026-04-11", (string)Report(range)["items"].Single(i => (string)i["code"] == "IT1")["last_sold"]);
        }

        [Fact]
        public void Item_filters()
        {
            var a = _t.Stock(qty: 50, barcode: "4790001");
            var b = _t.Stock(qty: 50, schedule3: true);
            var c = _t.Stock(qty: 50);
            _t.Sql($"UPDATE items SET name='Panadol', generic_name='Paracetamol', manufacturer='GSK', rack_location='A1' WHERE id={a.Item}");
            _t.Sql($"UPDATE items SET name='Amoxil', manufacturer='SPMC', rack_location='B2' WHERE id={b.Item}");
            var owner = _t.Login("owner", "O2");
            int other = (int)owner.Ok("suppliers", new { name = "Second supplier" })["id"];
            var grn = owner.Ok("grns", new
            {
                supplier_id = other, invoice_no = "X1", invoice_date = Date(0),
                invoice_gross_cents = 100, invoice_discount_cents = 0, invoice_total_cents = 100,
                lines = new[] { new { item_id = c.Item, batch_no = "Z", expiry_date = Date(100), ordered_qty = 1, received_qty = 1,
                                      free_qty = 0, unit_cost_cents = 100, selling_price_cents = 2500, wholesale_price_cents = 2500 } }
            });
            string bySupplier = "?supplier_id=" + other;
            Assert.Empty(Report(bySupplier)["items"]);              // not confirmed, so not received yet
            owner.Ok($"grns/{grn["id"]}/confirm");
            Assert.Equal("IT3:0", Items(Report(bySupplier)));

            string Codes(string query) => string.Join(",", Report(query + "&sort=name")["items"].Select(i => (string)i["code"]));
            Assert.Equal("IT1", Codes("?q=pana"));
            Assert.Equal("IT1", Codes("?q=cetam"));
            Assert.Equal("IT1", Codes("?q=4790001"));
            Assert.Equal("IT3", Codes("?q=IT3"));
            Assert.Equal("", Codes("?q=%25"));                      // a per cent sign is only a character
            Assert.Equal("IT1", Codes("?manufacturer=GSK"));
            Assert.Equal("IT2", Codes("?rack=B2"));
            Assert.Equal("IT2", Codes("?schedule3=1"));
            Assert.Equal("IT2", Codes("?item_id=" + b.Item));
            Assert.Equal("", Codes("?manufacturer=GSK&rack=B2"));

            // the series and totals follow the item filters
            var cashier = _t.Till("C1");
            Sell(cashier, "cash", (a, 3), (c, 2));
            var one = Report("?item_id=" + a.Item);
            Assert.Equal(3, N(one["series"][0], "qty"));
            Assert.Equal(3, N(one["totals"], "qty"));
            Assert.Equal(1, N(one["totals"], "bills"));
            Assert.Equal(5, N(Report()["series"][0], "qty"));
            Assert.Equal(1, N(Report()["totals"], "bills"));

            var lists = _t.Login("owner").Get("reports/medicines/filters").Body;
            Assert.Equal("GSK,SPMC", string.Join(",", lists["manufacturers"].Select(x => (string)x)));
            Assert.Equal("A1,B2", string.Join(",", lists["racks"].Select(x => (string)x)));
            Assert.Equal("Second supplier,Supplier", string.Join(",", lists["suppliers"].Select(x => (string)x["name"])));
        }

        [Fact]
        public void Staff_and_payment_filters_cover_returns_too()
        {
            var a = _t.Stock(qty: 50);
            var cashier = _t.Till("C1");
            var owner = _t.Till("O2", "owner");
            Sell(cashier, "cash", (a, 2));
            var card = Sell(cashier, "card", (a, 3));
            Sell(owner, "card", (a, 1));
            owner.Ok("credit-notes", new
            {
                original_bill_id = (int)card["id"], reason = "back",
                lines = new[] { new { item_id = a.Item, batch_id = a.Batch, qty = 1, unit_price_cents = 2500, return_stock = true } }
            });

            string Figures(string query)
            {
                var t = Report(query)["totals"];
                return $"{t["qty"]}:{t["returned_qty"]}:{t["net_cents"]}";
            }
            Assert.Equal("6:1:12500", Figures(""));                         // the refund is taken off net, not units
            Assert.Equal("5:1:10000", Figures("?user_id=" + cashier.UserId));
            Assert.Equal("1:0:2500", Figures("?user_id=" + owner.UserId));  // the return belongs to the bill's cashier
            Assert.Equal("4:1:7500", Figures("?method=card"));
            Assert.Equal("2:0:5000", Figures("?method=cash"));
            // the assistant made every slip, but a sale counts for who took the payment (OQ-32)
            Assert.Equal("0:0:0", Figures("?user_id=" + _t.Login("assistant", "A1").UserId));
        }

        [Fact]
        public void Cancelled_bills_are_neither_sold_nor_returned()
        {
            var a = _t.Stock(qty: 50);
            var cashier = _t.Till("C1");
            Sell(cashier, "cash", (a, 2));
            var wrong = Sell(cashier, "cash", (a, 4));
            _t.Login("owner").Ok($"bills/{wrong["id"]}/cancel", new { reason = "wrong", return_to_stock = true });

            var row = Assert.Single(Report()["items"]);
            Assert.Equal("2:0:1:5000:48", $"{row["qty"]}:{row["returned_qty"]}:{row["bills"]}:{row["net_cents"]}:{row["on_hand_qty"]}");
        }

        [Fact]
        public void Selling_not_selling_sort_and_paging()
        {
            var a = _t.Stock(qty: 50);
            var b = _t.Stock(qty: 50);
            _t.Stock(qty: 50);
            var gone = _t.Stock(qty: 50);
            _t.Sql($"UPDATE items SET active=0 WHERE id={gone.Item}");
            var cashier = _t.Till("C1");
            Sell(cashier, "cash", (b, 3));
            Sell(cashier, "cash", (a, 1));

            Assert.Equal("IT2:3,IT1:1", Items(Report("?moving=selling")));
            Assert.Equal("IT3:0", Items(Report("?moving=not_selling")));        // an inactive item is not a slow mover
            Assert.Equal("IT2:3,IT1:1,IT3:0", Items(Report("?moving=all")));
            Assert.Equal("IT1:1,IT2:3,IT3:0", Items(Report("?sort=name")));
            Assert.Equal("IT2:3,IT1:1,IT3:0", Items(Report("?sort=net")));
            var page = Report("?limit=1&offset=1");
            Assert.Equal("IT1:1", Items(page));
            Assert.Equal(3, (int)page["total"]);
            Assert.Equal(4, N(page["totals"], "qty"));                  // totals cover every page
            Assert.Equal(500, (int)Report("?limit=9999")["limit"]);

            // sold yesterday only: not selling today, and the last sale is still shown
            _t.Sql($"UPDATE bills SET paid_at=datetime('now','-1 day')");
            var slow = Report("?moving=not_selling&sort=name")["items"];
            Assert.Equal(3, slow.Count());
            Assert.Equal(Date(-1), (string)slow[0]["last_sold"]);
        }

        [Theory]
        [InlineData("from=2026-02-02&to=2026-02-01")]
        [InlineData("from=2025-01-01&to=2026-02-05")]       // 401 days
        [InlineData("from=x")]
        [InlineData("group=year")]
        [InlineData("user_id=0")]
        [InlineData("method=bitcoin")]
        [InlineData("supplier_id=abc")]
        [InlineData("item_id=-1")]
        [InlineData("schedule3=yes")]
        [InlineData("moving=fast")]
        [InlineData("sort=price")]
        [InlineData("format=xml")]
        [InlineData("limit=0")]
        [InlineData("offset=-1")]
        public void Bad_parameters_are_refused(string query)
            => Assert.Equal(400, _t.Login("owner").Get("reports/medicines?" + query).Status);

        [Theory]
        [InlineData("assistant")]
        [InlineData("preparer")]
        [InlineData("cashier")]
        [InlineData("pharmacist")]
        public void Only_the_owner_sees_the_report(string role)
        {
            var s = _t.Login(role);
            Assert.Equal(403, s.Get("reports/medicines").Status);
            Assert.Equal(403, s.Get("reports/medicines/filters").Status);
        }
    }
}
