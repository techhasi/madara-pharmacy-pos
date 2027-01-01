using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace Madara.Tests
{
    /// <summary>Hunt 3 (database and data integrity): the defects found, each with its fix. See docs/qa/defects.md.</summary>
    public class QaHunt3Defects : IDisposable
    {
        private readonly TestService _t = new TestService();

        public void Dispose() => _t.Dispose();

        [Theory]
        [InlineData("UPDATE batches SET remaining_qty=-1", "CHECK")]
        [InlineData("UPDATE bills SET net_cents=-1", "CHECK")]
        [InlineData("INSERT INTO items(code,name) VALUES('IT1','x')", "UNIQUE")]
        [InlineData("INSERT INTO items(code) VALUES('N')", "NOT NULL")]
        [InlineData("INSERT INTO bill_lines(bill_id,item_id,batch_id,qty,unit_price_cents,line_total_cents) VALUES(999,1,1,1,1,1)", "FOREIGN KEY")]
        [InlineData("DELETE FROM items", "FOREIGN KEY")]
        [InlineData("DELETE FROM batches", "FOREIGN KEY")]
        [InlineData("DELETE FROM suppliers", "FOREIGN KEY")]
        [InlineData("DELETE FROM users", "FOREIGN KEY")]
        [InlineData("DELETE FROM bills", "FOREIGN KEY")]
        [InlineData("DELETE FROM audit_log", "append-only")]
        public void The_database_itself_refuses_bad_and_orphaning_writes(string sql, string refusal)
        {
            var stock = _t.Stock();
            var till = _t.Till();
            var slip = till.Ok("slips", new { lines = new[] { TestService.Line(stock) } });
            till.Ok("bills", new { slip_id = (int)slip["id"], payments = TestService.Cash(2500) });
            var refused = Assert.Throws<System.Data.SQLite.SQLiteException>(() => _t.Sql(sql));
            Assert.Contains(refusal, refused.Message);
        }

        private static void Same(Reply first, Reply again)
        {
            Assert.True(first.Status == 201 && again.Status == 201, $"{first.Status} {first.Body} / {again.Status} {again.Body}");
            Assert.Equal((long)first.Body["id"], (long)again.Body["id"]);
        }

        private static void Reused(Reply r)
        {
            Assert.Equal(409, r.Status);
            Assert.Equal("request_reused", r.Code);
        }

        [Fact]
        public void QD2_a_supplier_payment_sent_again_is_recorded_once()
        {
            _t.Stock(qty: 10, cost: 1000);
            int grn = (int)_t.Count("SELECT MAX(id) FROM grns"), supplier = (int)_t.Count("SELECT MAX(id) FROM suppliers");
            var owner = _t.Login("owner");
            var id = Guid.NewGuid();
            object Body(Guid request, long amount = 10000, string note = "n", string method = "cash", string chequeNo = null) => new
            {
                supplier_id = supplier, amount_cents = amount, method, note, cheque_no = chequeNo, cheque_date = TestService.Date(1),
                request_id = request, allocations = new[] { new { grn_id = grn, amount_cents = amount } }
            };
            var first = owner.Post("supplier-payments", Body(id));
            Assert.Null((DateTime?)first.Body["already_saved_at"]);
            // the invoice is now paid in full, and the retry must still be answered
            var again = owner.Post("supplier-payments", Body(id));
            Same(first, again);
            Assert.NotNull((DateTime?)again.Body["already_saved_at"]);
            owner.Ok("users", new { username = "partner", role = "owner", pin = "246810" });
            var partner = new Session(_t.Url, "P2");
            partner.Token = (string)partner.Ok("auth/login", new { username = "partner", pin = "246810", station = "P2" })["token"];
            Reused(partner.Post("supplier-payments", Body(id)));          // another person, the same words
            Assert.Equal(1, _t.Count($"SELECT COUNT(*) FROM audit_log WHERE request_id='{id:N}'"));
            Reused(owner.Post("supplier-payments", Body(id, amount: 9000)));
            Reused(owner.Post("supplier-payments", Body(id, note: "other")));
            Assert.Equal(1, _t.Count("SELECT COUNT(*) FROM supplier_payments"));
            Assert.Equal(400, owner.Post("supplier-payments", new { supplier_id = supplier, amount_cents = 1, method = "cash", request_id = "x" }).Status);
            Assert.Equal(403, _t.Login("cashier").Post("supplier-payments", Body(id)).Status);

            var cheque = new { supplier_id = supplier, amount_cents = 500, method = "cheque", cheque_no = "77", cheque_date = TestService.Date(1), request_id = Guid.NewGuid() };
            Same(owner.Post("supplier-payments", cheque), owner.Post("supplier-payments", cheque));
            Assert.Single(owner.Get("cheques").Body["cheques"]);

            // without an id, two payments are two payments, as before
            var plain = new { supplier_id = supplier, amount_cents = 100, method = "cash" };
            Assert.NotEqual((long)owner.Ok("supplier-payments", plain)["id"], (long)owner.Ok("supplier-payments", plain)["id"]);
            Assert.Equal(4, _t.Count("SELECT COUNT(*) FROM supplier_payments"));
        }

        [Fact]
        public void QD2_a_cash_movement_sent_again_is_recorded_once()
        {
            var cashier = _t.Till();
            var owner = _t.Till("OWN", "owner");
            int shift = (int)_t.Count($"SELECT id FROM shifts WHERE opened_by={cashier.UserId}");
            int other = (int)_t.Count($"SELECT id FROM shifts WHERE opened_by={owner.UserId}");
            var id = Guid.NewGuid();
            object Body(long amount = 500, string type = "petty", string reason = "tea") => new { type, amount_cents = amount, reason, request_id = id };
            string path = $"shifts/{shift}/cash-movements";
            var first = cashier.Post(path, Body());
            Same(first, cashier.Post(path, Body(reason: " tea ")));
            Reused(cashier.Post(path, Body(amount: 600)));
            Reused(cashier.Post(path, Body(type: "expense")));
            Reused(cashier.Post(path, Body(reason: "milk")));
            Reused(owner.Post(path, Body()));                               // another person
            Reused(owner.Post($"shifts/{other}/cash-movements", Body()));   // another drawer
            cashier.Ok($"shifts/{shift}/close", new { counted_cash_cents = 0 });
            Same(first, cashier.Post(path, Body()));                        // the shift has closed since
            Assert.Equal(1, _t.Count("SELECT COUNT(*) FROM cash_movements"));
            Assert.Equal(-500, _t.Count($"SELECT expected_cash_cents FROM shifts WHERE id={shift}"));
        }

        [Fact]
        public void QD2_the_same_request_arriving_many_times_at_once_records_once()
        {
            _t.Stock();
            int supplier = (int)_t.Count("SELECT MAX(id) FROM suppliers");
            var owner = _t.Till("OWN", "owner");
            int shift = (int)_t.Count("SELECT MAX(id) FROM shifts");

            Reply[] Together(Func<int, Reply> call)
            {
                var go = new ManualResetEventSlim();
                var tasks = Enumerable.Range(0, 8).Select(i => Task.Factory.StartNew(() => { go.Wait(); return call(i); }, TaskCreationOptions.LongRunning)).ToArray();
                go.Set();
                Task.WaitAll(tasks);
                return tasks.Select(t => t.Result).ToArray();
            }

            foreach (var (path, body) in new (string, Func<Guid, long, object>)[]
            {
                ("supplier-payments", (g, a) => new { supplier_id = supplier, amount_cents = a, method = "cash", request_id = g }),
                ($"shifts/{shift}/cash-movements", (g, a) => new { type = "paid_in", amount_cents = a, reason = "r", request_id = g })
            })
            {
                var id = Guid.NewGuid();
                var same = Together(i => owner.Post(path, body(id, 100)));
                Assert.All(same, r => Assert.Equal(201, r.Status));
                Assert.Single(same.Select(r => (long)r.Body["id"]).Distinct());
                // one id, eight different amounts: the first in wins and the rest are told
                var next = Guid.NewGuid();
                var mixed = Together(i => owner.Post(path, body(next, 200 + i)));
                Assert.Equal(1, mixed.Count(r => r.Status == 201));
                Assert.Equal(7, mixed.Count(r => r.Status == 409));
            }
            Assert.Equal(2, _t.Count("SELECT COUNT(*) FROM supplier_payments"));
            Assert.Equal(2, _t.Count("SELECT COUNT(*) FROM cash_movements"));
        }

        [Fact]
        public void QD1_usernames_differing_only_in_capitals_are_refused()
        {
            var owner = _t.Login("owner");
            owner.Ok("users", new { username = "Nimal", pin = "1234", role = "cashier" });
            var again = owner.Post("users", new { username = " nimal ", pin = "5678", role = "cashier" });
            Assert.Equal(409, again.Status);
            Assert.Equal(1, _t.Count("SELECT COUNT(*) FROM users WHERE username='nimal' COLLATE NOCASE"));
        }
    }
}
