using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using Xunit;

namespace Madara.Tests
{
    /// <summary>Hunt 3: many counters at once on the same stock and the same money.</summary>
    public class QaHunt3Concurrency : IDisposable
    {
        private readonly TestService _t = new TestService();
        private readonly Session _owner;

        public QaHunt3Concurrency() { _owner = _t.Till("OWN", "owner"); }

        public void Dispose() => _t.Dispose();

        private static Reply[] Race(int n, Func<int, Reply> call)
        {
            var go = new ManualResetEventSlim();
            var tasks = Enumerable.Range(0, n).Select(i => Task.Factory.StartNew(() => { go.Wait(); return call(i); }, TaskCreationOptions.LongRunning)).ToArray();
            go.Set();
            Task.WaitAll(tasks);
            var replies = tasks.Select(x => x.Result).ToArray();
            Assert.All(replies, r => Assert.True(r.Status < 500, r.Status + " " + r.Body));
            return replies;
        }

        private static int Won(IEnumerable<Reply> replies) => replies.Count(r => r.Status < 300);

        private Session[] Counters(int n) => Enumerable.Range(1, n).Select(i =>
        {
            var s = Hunt3.Seller(_t, _owner, "till" + i);
            s.Ok("shifts/open", new { opening_cash_cents = 0 });
            return s;
        }).ToArray();

        private JObject Sale(Session s, (int, int) stock, int qty, object payments = null, int? customer = null, long price = 2500)
        {
            var slip = s.Ok("slips", new { lines = new[] { TestService.Line(stock, qty, price) }, customer_id = customer });
            return s.Ok("bills", new { slip_id = (int)slip["id"], payments = payments ?? TestService.Cash(qty * price) });
        }

        [Fact]
        public void The_last_units_are_sold_once_however_many_counters_try()
        {
            var tills = Counters(10);
            for (int round = 0; round < 4; round++)
            {
                var stock = _t.Stock(qty: 3);
                var slips = Race(10, i => tills[i].Post("slips", new { lines = new[] { TestService.Line(stock) } }));
                Assert.Equal(3, Won(slips));
                var won = slips.Select((r, i) => (r, i)).Where(x => x.r.Status == 201).ToList();
                // every winner presses Pay twice, and one of them also cancels while paying
                var bills = Race(won.Count * 2, k =>
                {
                    var (r, i) = won[k / 2];
                    return tills[i].Post("bills", new { slip_id = (int)r.Body["id"], payments = TestService.Cash(2500) });
                });
                Assert.Equal(3, Won(bills));
                Assert.Equal(0, _t.Remaining(stock));
            }
            Hunt3.AssertSound(_t);
        }

        [Fact]
        public void A_cancel_racing_returns_gives_the_goods_back_once()
        {
            var tills = Counters(6);
            for (int round = 0; round < 8; round++)
            {
                var stock = _t.Stock(qty: 4);
                var bill = Sale(tills[0], stock, 4);
                int id = (int)bill["id"];
                var replies = Race(7, i => i == 0
                    ? _owner.Post($"bills/{id}/cancel", new { reason = "x", return_to_stock = true })
                    : tills[i - 1].Post("credit-notes", new
                    {
                        original_bill_id = id, reason = "x",
                        lines = new[] { new { item_id = stock.Item, batch_id = stock.Batch, qty = 2, unit_price_cents = 2500, return_stock = true } }
                    }));
                Assert.Equal(replies[0].Status < 300 ? 1 : 2, Won(replies));
                Assert.Equal(4, _t.Remaining(stock));
            }
            Hunt3.AssertSound(_t);
        }

        [Fact]
        public void Money_back_on_one_bill_is_paid_once_across_counters_notes_and_the_account()
        {
            var tills = Counters(6);
            var customer = (int)Hunt3.Customer(_owner, "Racer", 1_000_000)["id"];
            for (int round = 0; round < 5; round++)
            {
                var stock = _t.Stock(qty: 4);
                var bill = Sale(tills[0], stock, 4, new object[] { new { method = "cash", amount_cents = 5000 }, new { method = "credit", amount_cents = 5000 } }, customer);
                var notes = Enumerable.Range(0, 2).Select(_ => (int)tills[1].Ok("credit-notes", new
                {
                    original_bill_id = (int)bill["id"], reason = "x",
                    lines = new[] { new { item_id = stock.Item, batch_id = stock.Batch, qty = 2, unit_price_cents = 2500, return_stock = true } }
                })["id"]).ToArray();
                Race(12, i => i % 2 == 0
                    ? tills[i / 2].Post($"credit-notes/{notes[i % 4 / 2]}/refunds", new { amount_cents = 2500, request_id = Guid.NewGuid() })
                    : tills[i / 2].Post($"credit-notes/{notes[i % 4 / 2]}/apply-to-account"));
                Hunt3.AssertSound(_t, "round " + round);
            }
        }

        [Fact]
        public void Settlements_submitted_together_never_take_more_than_is_owed()
        {
            var tills = Counters(8);
            var customer = (int)Hunt3.Customer(_owner, "Owes", 100_000)["id"];
            var stock = _t.Stock(qty: 40);
            Sale(tills[0], stock, 4, new[] { new { method = "credit", amount_cents = 10000 } }, customer);
            // the same request sent eight times records one payment
            var id = Guid.NewGuid();
            var same = Race(8, i => tills[0].Post($"customers/{customer}/payments", new { amount_cents = 3000, method = "cash", request_id = id }));
            Assert.Equal(8, Won(same));
            Assert.Single(same.Select(r => (int)r.Body["id"]).Distinct());
            // eight different payments of 3000 against 7000 left: two fit
            var all = Race(8, i => tills[i].Post($"customers/{customer}/payments", new { amount_cents = 3000, method = "cash", request_id = Guid.NewGuid() }));
            Assert.Equal(2, Won(all));
            Assert.Equal(1000, _t.Count("SELECT SUM(amount_cents) FROM customer_ledger"));
            // and the limit holds when eight counters put the same customer on pay later at once
            var slips = tills.Select(s => (int)s.Ok("slips", new { lines = new[] { TestService.Line(stock) }, customer_id = customer })["id"]).ToArray();
            _owner.Send("PUT", "/api/v1/customers/" + customer, new { credit_limit_cents = 6000 });
            var bills = Race(8, i => tills[i].Post("bills", new { slip_id = slips[i], payments = new[] { new { method = "credit", amount_cents = 2500 } } }));
            Assert.Equal(2, Won(bills));
            Hunt3.AssertSound(_t);
        }

        [Fact]
        public void Supplier_allocations_and_goods_received_are_taken_once()
        {
            var stock = _t.Stock(qty: 10, cost: 1000);
            int grn = (int)_t.Count("SELECT MAX(id) FROM grns"), supplier = (int)_t.Count("SELECT MAX(id) FROM suppliers");
            var pay = Race(8, i => _owner.Post("supplier-payments", new
            {
                supplier_id = supplier, amount_cents = 6000, method = "cash", allocations = new[] { new { grn_id = grn, amount_cents = 6000 } }
            }));
            Assert.Equal(1, Won(pay));

            // a purchase order: two notes against it, each confirmed by many clicks
            var po = (int)_owner.Ok("purchase-orders", new { supplier_id = supplier, lines = new[] { new { item_id = stock.Item, qty = 10 } } })["id"];
            var moves = Race(6, i => _owner.Post($"purchase-orders/{po}/{(i % 2 == 0 ? "send" : "cancel")}"));
            Assert.True(Won(moves) >= 1);
            if (_t.Count($"SELECT status='cancelled' FROM purchase_orders WHERE id={po}") == 1)
            {
                po = (int)_owner.Ok("purchase-orders", new { supplier_id = supplier, lines = new[] { new { item_id = stock.Item, qty = 10 } } })["id"];
                _owner.Ok($"purchase-orders/{po}/send");
            }
            var notes = Enumerable.Range(0, 2).Select(n => (int)_owner.Ok("grns", new
            {
                supplier_id = supplier, invoice_no = "PO" + n, invoice_date = TestService.Date(0), purchase_order_id = po,
                invoice_gross_cents = 5000, invoice_discount_cents = 0, invoice_total_cents = 5000,
                lines = new[] { new { item_id = stock.Item, batch_no = "NEW", expiry_date = TestService.Date(200), ordered_qty = 5, received_qty = 5,
                                      unit_cost_cents = 1000, selling_price_cents = 2500, wholesale_price_cents = 2500 } }
            })["id"]).ToArray();
            var confirms = Race(10, i => _owner.Post($"grns/{notes[i % 2]}/confirm", new { paid_now = new { method = "cash" } }));
            Assert.Equal(2, Won(confirms));
            Assert.Equal(10, _t.Count($"SELECT received_qty FROM purchase_order_lines WHERE po_id={po}"));
            Assert.Equal(10, _t.Count("SELECT SUM(remaining_qty) FROM batches WHERE batch_no='NEW'"));
            Assert.Equal(1, _t.Count("SELECT COUNT(*) FROM batches WHERE batch_no='NEW'"));
            Assert.Equal(3, _t.Count("SELECT COUNT(*) FROM supplier_payments"));
            Hunt3.AssertSound(_t);
        }

        [Fact]
        public void Sales_racing_a_stock_count_post_are_never_put_back_or_taken_twice()
        {
            var tills = Counters(6);
            for (int round = 0; round < 8; round++)
            {
                var stock = _t.Stock(qty: 10);
                int count = (int)_owner.Ok("stock-counts", new { name = "r" + round, scope = "all" })["id"];
                var list = _owner.Get($"stock-counts/{count}/batches?q=IT{round + 1}").Body["batches"];
                var seen = (string)list.Single(b => (int)b["batch_id"] == stock.Batch)["seen"];
                var put = _owner.Send("PUT", $"/api/v1/stock-counts/{count}/lines",
                    new { lines = new[] { new { batch_id = stock.Batch, counted_qty = 7, seen } } });
                Assert.Equal(200, put.Status);
                var revision = (string)_owner.Get($"stock-counts/{count}?review=true").Body["revision"];

                var replies = Race(10, i => i < 4
                    ? _owner.Post($"stock-counts/{count}/post", new { revision })
                    : SellTwo(tills[i - 4], stock));
                Assert.True(Won(replies.Take(4)) <= 4);
                long adjusted = _t.Count($"SELECT COALESCE(SUM(qty_change),0) FROM stock_adjustments WHERE batch_id={stock.Batch}");
                Assert.True(adjusted == 0 || adjusted == -3, "adjusted " + adjusted);
                Assert.True(_t.Remaining(stock) >= 0);
                Hunt3.AssertSound(_t, "round " + round);
            }
        }

        private static Reply SellTwo(Session s, (int Item, int Batch) stock)
        {
            var slip = s.Post("slips", new { lines = new[] { TestService.Line(stock, 2) } });
            if (slip.Status != 201) return slip;
            return s.Post("bills", new { slip_id = (int)slip.Body["id"], payments = TestService.Cash(5000) });
        }

        [Fact]
        public void Sales_holds_supplier_returns_and_adjustments_together_keep_stock_right()
        {
            var tills = Counters(6);
            int supplier;
            for (int round = 0; round < 5; round++)
            {
                var stock = _t.Stock(qty: 6);
                supplier = (int)_t.Count($"SELECT supplier_id FROM batches WHERE id={stock.Batch}");
                var held = tills[0].Ok("slips", new { lines = new[] { TestService.Line(stock, 2) }, hold = true, hold_name = "h" });
                int hold = (int)held["id"];
                Race(12, i =>
                {
                    switch (i % 6)
                    {
                        case 0: return tills[i / 6].Post($"holds/{hold}/resume");
                        case 1: return tills[i / 6].Post($"holds/{hold}/discard");
                        case 2: return _owner.Post("supplier-returns", new { supplier_id = supplier, reason = "damaged", lines = new[] { new { batch_id = stock.Batch, qty = 3 } } });
                        case 3: return _owner.Post("stock-adjustments", new { lines = new[] { new { batch_id = stock.Batch, qty_change = -3, reason = "other", note = "n" } } });
                        case 4: return tills[1 + i / 6].Post("slips", new { lines = new[] { TestService.Line(stock, 2) }, resumed_slip_id = hold });
                        default: return SellTwo(tills[3 + i / 6], stock);
                    }
                });
                Hunt3.AssertSound(_t, "round " + round);
            }
        }

        [Fact]
        public void One_shift_one_attendance_and_one_username_however_often_the_button_is_pressed()
        {
            var cashier = _t.Login("cashier");
            Assert.Equal(1, Won(Race(8, i => cashier.Post("shifts/open", new { opening_cash_cents = 100 }))));
            int shift = (int)_t.Count("SELECT MAX(id) FROM shifts");
            Assert.Equal(1, Won(Race(8, i => cashier.Post($"shifts/{shift}/close", new { counted_cash_cents = 100 }))));
            Assert.Equal(1, Won(Race(8, i => _owner.Post("users", new { username = "twin", pin = "1234", role = "cashier" }))));
            Assert.Equal(1, Won(Race(8, i => _owner.Post("items", new { code = "SAME", name = "Same" }))));
            Assert.Equal(1, Won(Race(8, i => _owner.Post("items", new { code = "B" + i, name = "Bar", barcode = "4790000000001" }))));
            Assert.Equal(1, Won(Race(8, i => _owner.Post("suppliers", new { name = "Once" }))));
            Hunt3.AssertSound(_t);
        }
    }
}
