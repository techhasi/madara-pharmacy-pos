using System;
using System.Collections.Generic;
using System.Linq;
using Madara.Service;
using Newtonsoft.Json.Linq;
using Xunit;
using Xunit.Abstractions;

namespace Madara.Tests
{
    /// <summary>
    /// Hunt 3: thousands of random operations, legal and not, then the database and every report must agree with what
    /// the counters were told. Seeds are fixed, so a failure can be run again.
    /// </summary>
    public class QaHunt3Random : IDisposable
    {
        private readonly TestService _t = new TestService();
        private readonly ITestOutputHelper _out;

        public QaHunt3Random(ITestOutputHelper output) { _out = output; }

        public void Dispose() => _t.Dispose();

        [Theory]
        [InlineData(1, 1100)]
        [InlineData(20270101, 1100)]
        public void Random_trading_keeps_stock_money_accounts_points_and_reports_in_step(int seed, int steps)
        {
            var rnd = new Random(seed);
            var owner = _t.Till("OWN", "owner");
            var cashier = _t.Till();
            var tills = new[] { owner, cashier };
            foreach (var (key, value) in new[] { ("loyalty_cents_per_point", "700"), ("loyalty_point_value_cents", "37"), ("max_discount_pct_bps", "5000") })
                Assert.Equal(200, owner.Send("PUT", "/api/v1/settings/" + key, new { value }).Status);

            var stock = new List<(int Item, int Batch, long Price)>();
            for (int i = 0; i < 8; i++)
            {
                long price = 333 + rnd.Next(1, 4000);
                var s = _t.Stock(qty: 200, price: price, cost: price / 2);
                stock.Add((s.Item, s.Batch, price));
            }
            var customers = Enumerable.Range(0, 4).Select(i => (int)Hunt3.Customer(owner, "Cust " + i, 500_000)["id"]).ToArray();
            int supplier = (int)_t.Count("SELECT MIN(id) FROM suppliers");

            // what the counters were told, kept apart from the database
            var bills = new List<(int Id, long Gross, long Net, long Change, bool Cancelled)>();
            var notes = new List<(int Id, int? Bill, long Total)>();
            long refunds = 0, supplierPaid = 0, supplierBack = 0;
            var done = new SortedDictionary<string, int>();

            Reply Try(string what, Func<Reply> call)
            {
                var r = call();
                Assert.True(r.Status < 500, $"seed {seed} {what}: {r.Status} {r.Body}");
                if (r.Status < 300) done[what] = done.TryGetValue(what, out var n) ? n + 1 : 1;
                return r;
            }

            object[] Payments(long net, bool mayOwe)
            {
                var list = new List<object>();
                long due = net;
                if (mayOwe && rnd.Next(4) == 0) { long part = 1 + rnd.Next((int)due); list.Add(new { method = "credit", amount_cents = part }); due -= part; }
                if (due > 0 && rnd.Next(4) == 0) { long part = 1 + rnd.Next((int)due); list.Add(new { method = "card", amount_cents = part, card_company = "Visa" }); due -= part; }
                if (due > 0 && rnd.Next(5) == 0) { long part = 1 + rnd.Next((int)due); list.Add(new { method = "lankaQR", amount_cents = part }); due -= part; }
                if (due > 0) list.Add(new { method = "cash", amount_cents = due + (rnd.Next(2) == 0 ? rnd.Next(5000) : 0) });
                return list.ToArray();
            }

            for (int step = 0; step < steps; step++)
            {
                var till = tills[rnd.Next(2)];
                int roll = rnd.Next(100);
                if (roll < 40)      // a sale
                {
                    var lines = Enumerable.Range(0, rnd.Next(1, 4)).Select(_ => stock[rnd.Next(stock.Count)])
                        .Select(s => (object)TestService.Line((s.Item, s.Batch), rnd.Next(1, 4), s.Price)).ToArray();
                    int? customer = rnd.Next(2) == 0 ? customers[rnd.Next(customers.Length)] : (int?)null;
                    var slip = Try("slip", () => till.Post("slips", new { lines, customer_id = customer }));
                    if (slip.Status != 201) continue;
                    if (rnd.Next(12) == 0) { Try("slip cancel", () => till.Post($"slips/{slip.Body["id"]}/cancel")); continue; }
                    long gross = slip.Body["lines"].Sum(l => (long)l["unit_price_cents"] * (int)l["qty"]);
                    string type = null;
                    int value = 0;
                    long discount = 0;
                    if (rnd.Next(4) == 0) { type = "percent"; value = rnd.Next(1, 3000); discount = gross * value / 10000; }
                    else if (rnd.Next(5) == 0) { type = "fixed"; value = rnd.Next(1, (int)(gross / 3) + 2); discount = value; }
                    else if (customer != null && rnd.Next(2) == 0)
                    {
                        long held = _t.Count($"SELECT COALESCE(SUM(points),0) FROM loyalty_ledger WHERE customer_id={customer}");
                        if (held > 0) { type = "loyalty"; value = (int)rnd.Next(1, (int)Math.Min(held, gross / 37) + 1); discount = value * 37L; }
                    }
                    if (discount >= gross) { type = null; value = 0; discount = 0; }
                    var bill = Try("bill", () => till.Post("bills", new
                    {
                        slip_id = (int)slip.Body["id"], discount_type = type, discount_value = value, payments = Payments(gross - discount, customer != null)
                    }));
                    if (bill.Status != 201) { Try("slip cancel", () => till.Post($"slips/{slip.Body["id"]}/cancel")); continue; }
                    Assert.Equal(gross - discount, (long)bill.Body["net_cents"]);
                    bills.Add(((int)bill.Body["id"], gross, (long)bill.Body["net_cents"], (long)bill.Body["change_cents"], false));
                }
                else if (roll < 55 && bills.Count > 0)   // a return, often more than may be taken back
                {
                    var bill = bills[rnd.Next(Math.Max(0, bills.Count - 40), bills.Count)];
                    var sold = owner.Get("bills/" + bill.Id).Body["lines"].ToList();
                    var lines = sold.Where(_ => rnd.Next(3) > 0).Select(l => (object)new
                    {
                        item_id = (int)l["item_id"], batch_id = (int)l["batch_id"], qty = rnd.Next(1, (int)l["qty"] + 1),
                        unit_price_cents = (long)l["unit_price_cents"], return_stock = rnd.Next(4) > 0
                    }).ToArray();
                    if (lines.Length == 0) continue;
                    var note = Try("return", () => till.Post("credit-notes", new { original_bill_id = bill.Id, reason = "r", lines }));
                    if (note.Status == 201) notes.Add(((int)note.Body["id"], bill.Id, (long)note.Body["total_cents"]));
                }
                else if (roll < 63 && notes.Count > 0)
                {
                    var note = notes[rnd.Next(Math.Max(0, notes.Count - 30), notes.Count)];
                    if (rnd.Next(2) == 0)
                    {
                        long amount = rnd.Next(3) == 0 ? note.Total : 1 + rnd.Next((int)Math.Max(1, note.Total));
                        var r = Try("refund", () => till.Post($"credit-notes/{note.Id}/refunds", new { amount_cents = amount, request_id = Guid.NewGuid() }));
                        if (r.Status == 201) refunds += amount;
                    }
                    else Try("apply to account", () => till.Post($"credit-notes/{note.Id}/apply-to-account"));
                }
                else if (roll < 68 && bills.Count > 0)
                {
                    int i = rnd.Next(Math.Max(0, bills.Count - 20), bills.Count);
                    var r = Try("cancel", () => owner.Post($"bills/{bills[i].Id}/cancel", new { reason = "r", return_to_stock = rnd.Next(3) > 0 }));
                    if (r.Status == 200)
                    {
                        bills[i] = (bills[i].Id, bills[i].Gross, bills[i].Net, bills[i].Change, true);
                        notes.Add(((int)r.Body["credit_note"]["id"], bills[i].Id, (long)r.Body["credit_note"]["total_cents"]));
                        Assert.Equal(bills[i].Net, notes.Last().Total);
                    }
                }
                else if (roll < 71 && bills.Count > 0)
                    Try("dispense", () => owner.Post($"bills/{bills[rnd.Next(bills.Count)].Id}/dispense"));
                else if (roll < 78)
                {
                    int customer = customers[rnd.Next(customers.Length)];
                    long owed = _t.Count($"SELECT COALESCE(SUM(amount_cents),0) FROM customer_ledger WHERE customer_id={customer}");
                    long amount = rnd.Next(3) == 0 ? owed + 1 : 1 + rnd.Next((int)Math.Max(1, owed));
                    var body = new { amount_cents = amount, method = rnd.Next(2) == 0 ? "cash" : "transfer", request_id = Guid.NewGuid() };
                    Try("settlement", () => till.Post($"customers/{customer}/payments", body));
                    Try("settlement again", () => till.Post($"customers/{customer}/payments", body));
                }
                else if (roll < 82)
                {
                    int shift = (int)_t.Count($"SELECT id FROM shifts WHERE closed_at IS NULL AND opened_by={till.UserId}");
                    Try("cash movement", () => till.Post($"shifts/{shift}/cash-movements",
                        new { type = new[] { "paid_in", "paid_out", "petty", "expense" }[rnd.Next(4)], amount_cents = 1 + rnd.Next(10000), reason = "r" }));
                }
                else if (roll < 84)
                {
                    int shift = (int)_t.Count($"SELECT id FROM shifts WHERE closed_at IS NULL AND opened_by={till.UserId}");
                    Try("shift close", () => till.Post($"shifts/{shift}/close", new { counted_cash_cents = rnd.Next(100000) }));
                    Try("shift open", () => till.Post("shifts/open", new { opening_cash_cents = rnd.Next(10000) }));
                }
                else if (roll < 87)
                {
                    var s = stock[rnd.Next(stock.Count)];
                    var r = Try("supplier return", () => owner.Post("supplier-returns", new { supplier_id = supplier, reason = "damaged", lines = new[] { new { batch_id = s.Batch, qty = rnd.Next(1, 4) } } }));
                    if (r.Status == 201) supplierBack += (long)r.Body["total_cents"];
                }
                else if (roll < 90)
                {
                    long amount = 1 + rnd.Next(5000);
                    var r = Try("supplier payment", () => owner.Post("supplier-payments", new { supplier_id = supplier, amount_cents = amount, method = "cash" }));
                    if (r.Status == 201) supplierPaid += amount;
                }
                else if (roll < 94)
                {
                    var s = stock[rnd.Next(stock.Count)];
                    Try("adjustment", () => owner.Post("stock-adjustments", new
                    {
                        lines = new[] { new { batch_id = s.Batch, qty_change = rnd.Next(2) == 0 ? rnd.Next(1, 20) : -rnd.Next(1, 4), reason = rnd.Next(2) == 0 ? "damaged" : "other", note = "n" } }
                    }));
                }
                else if (roll < 96)
                {
                    var s = stock[rnd.Next(stock.Count)];
                    Try("free stock", () => owner.Post("free-stock", new { item_id = s.Item, batch_no = "B" + (stock.IndexOf(s) + 1), expiry_date = TestService.Date(365), qty = rnd.Next(1, 5), supplier_id = supplier }));
                }
                else if (roll < 99)
                {
                    var s = stock[rnd.Next(stock.Count)];
                    var held = Try("hold", () => till.Post("slips", new { lines = new[] { TestService.Line((s.Item, s.Batch), 1, s.Price) }, hold = true }));
                    if (held.Status == 201 && rnd.Next(2) == 0) Try("discard", () => till.Post($"holds/{held.Body["id"]}/discard"));
                    else if (held.Status == 201)
                    {
                        _t.Sql($"UPDATE slips SET expires_at=datetime('now','-1 minute') WHERE id={held.Body["id"]}");
                        Try("expiry", () => _t.Anonymous().Send("POST", "/internal/slips/expire", new { }));
                    }
                }
                else Hunt3.AssertSound(_t, $"seed {seed} step {step}");
            }

            _out.WriteLine(string.Join(", ", done.Select(d => d.Key + "=" + d.Value)));
            foreach (var kind in new[] { "bill", "return", "refund", "cancel", "settlement", "apply to account", "supplier return", "supplier payment", "adjustment" })
                Assert.True(done.ContainsKey(kind), "the run never managed: " + kind);
            Hunt3.AssertSound(_t, "seed " + seed);

            // the reports say what the counters were told
            long gross0 = bills.Sum(b => b.Gross), net = bills.Sum(b => b.Net), returned = notes.Sum(n => n.Total);
            string today = TestService.Date(0);
            var daily = owner.Get("reports/daily-summary?date=" + today).Body;
            Assert.Equal(bills.Count, (int)daily["bills_count"]);
            Assert.Equal(gross0, (long)daily["gross_cents"]);
            Assert.Equal(net, (long)daily["net_cents"]);
            Assert.Equal(returned, (long)daily["returns_cents"]);
            Assert.Equal(net, daily["by_payment_method"].Sum(m => (long)m["amount_cents"]));

            var sales = owner.Get($"reports/sales?from={today}&to={today}").Body;
            Assert.Equal(net, (long)sales["totals"]["net_cents"]);
            Assert.Equal(returned, (long)sales["totals"]["returns_cents"]);
            Assert.Equal(net, sales["staff"].Sum(s => (long)s["net_cents"]));
            Assert.Equal(returned, sales["staff"].Sum(s => (long)s["returns_cents"]));
            Assert.Equal(net, sales["series"].Sum(s => (long)s["net_cents"]));
            Assert.Equal(net, sales["methods"].Sum(s => (long)s["amount_cents"]));

            var dashboard = owner.Get("reports/dashboard").Body;
            Assert.Equal(net, (long)dashboard["net_today_cents"]);
            Assert.Equal(returned, (long)dashboard["returns_today_cents"]);
            var commission = owner.Get($"commission?from={today}&to={today}").Body["staff"];
            Assert.Equal(net - returned, commission.Sum(s => (long)s["net_cents"]));

            var shifts = _t.Sql(c => c.Rows("SELECT id FROM shifts", r => r.Int(0)));
            long shiftNet = 0, shiftCash = 0, shiftRefunds = 0;
            foreach (int id in shifts)
            {
                var z = owner.Get("reports/cashier-summary?shift_id=" + id).Body;
                shiftNet += (long)z["net_cents"];
                shiftCash += (long)z["cash_in_cents"];
                shiftRefunds += (long)z["refunds_cents"];
            }
            Assert.Equal(net, shiftNet);
            Assert.Equal((long)daily["by_payment_method"].Where(m => (string)m["method"] == "cash").Sum(m => (long)m["amount_cents"]), shiftCash);
            Assert.Equal(refunds, shiftRefunds);

            foreach (var customer in customers)
            {
                var statement = owner.Get($"customers/{customer}/statement").Body;
                long balance = (long)statement["customer"]["balance_cents"];
                Assert.Equal(balance, (long)statement["closing_cents"]);
                Assert.Equal(balance, statement["entries"].Sum(e => (long)e["charge_cents"] - (long)e["paid_cents"]));
                Assert.Equal((long)statement["customer"]["points"], _t.Count($"SELECT loyalty_points FROM customers WHERE id={customer}"));
            }

            var account = owner.Get($"suppliers/{supplier}/statement").Body;
            long invoiced = _t.Count($"SELECT SUM(invoice_total_cents) FROM grns WHERE supplier_id={supplier}");
            long owedNow = invoiced - supplierBack - supplierPaid;
            Assert.Equal(owedNow, (long)account["supplier"]["outstanding_cents"]);
            Assert.Equal(owedNow, (long)account["entries"].Last["balance_cents"]);
        }
    }
}
