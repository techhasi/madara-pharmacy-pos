using System;
using System.IO;
using System.Linq;
using System.Text;
using Newtonsoft.Json.Linq;
using Xunit;
using static Madara.Tests.TestService;

namespace Madara.Tests
{
    /// <summary>US-30: the cheque register and banking.</summary>
    public sealed class ChequeTests : IDisposable
    {
        private readonly TestService _t = new TestService();
        public void Dispose() => _t.Dispose();

        private JObject List(string query = "")
        {
            var r = _t.Login("owner").Get("cheques" + query);
            Assert.True(r.Status == 200, r.Status + " " + r.Body);
            return r.Body;
        }

        private static JToken Numbered(JObject list, string number) => list["cheques"].Single(c => (string)c["cheque_no"] == number);

        /// <summary>A cheque paid to the supplier, one taken on a bill and one entered by hand.</summary>
        private (int Supplier, JObject Bill) ThreeCheques()
        {
            var x = _t.Stock(qty: 10, price: 2500, cost: 2000);
            var owner = _t.Login("owner");
            int supplier = (int)owner.Get("suppliers").Body["suppliers"][0]["id"];
            owner.Ok("supplier-payments", new { supplier_id = supplier, amount_cents = 12000, method = "cheque", cheque_no = "GIVEN1", cheque_date = Date(3) });
            var till = _t.Till("C1");
            var slip = _t.Login("assistant", "A1").Ok("slips", new { lines = new[] { Line(x, 2) } });
            var bill = till.Ok("bills", new { slip_id = (int)slip["id"], type = "retail", payments = new[] { new { method = "cheque", amount_cents = 5000, reference = "BILL1" } } });
            owner.Ok("cheques", new { party = "Kamala Perera", cheque_no = "HAND1", bank = "BOC", due_date = Date(30), amount_cents = 7500 });
            return (supplier, bill);
        }

        [Fact]
        public void Cheques_of_payments_appear_once_and_the_name_is_stored_encrypted()
        {
            var (_, bill) = ThreeCheques();
            var list = List();
            Assert.Equal(3, list["cheques"].Count());
            Assert.Equal(3, List()["cheques"].Count());          // reading again adds nothing
            Assert.Equal(3, _t.Count("SELECT COUNT(*) FROM cheques"));
            Assert.Equal((12500L, 12000L), ((long)list["received_cents"], (long)list["given_cents"]));

            var given = Numbered(list, "GIVEN1");
            Assert.Equal(("given", "Supplier", Date(3), "pending"), ((string)given["direction"], (string)given["party"], (string)given["due_date"], (string)given["status"]));
            var onBill = Numbered(list, "BILL1");
            Assert.Equal("received", (string)onBill["direction"]);
            Assert.Null((string)onBill["due_date"]);
            Assert.Equal("Bill " + bill["bill_no"], (string)onBill["details"]);
            Assert.Equal("Kamala Perera", (string)Numbered(list, "HAND1")["party"]);

            Assert.Equal(0, _t.Count("SELECT COUNT(*) FROM audit_log WHERE COALESCE(new_json,'') LIKE '%Kamala%' OR COALESCE(old_json,'') LIKE '%Kamala%'"));
            _t.Stop();
            foreach (var file in Directory.GetFiles(_t.DataDir, "madara.db*"))
                Assert.DoesNotContain("Kamala", Encoding.UTF8.GetString(File.ReadAllBytes(file)));
        }

        [Fact]
        public void Due_filter_and_direction_and_status_narrow_the_list()
        {
            ThreeCheques();
            string Numbers(string query) => string.Join(",", List(query)["cheques"].Select(c => (string)c["cheque_no"]).OrderBy(n => n));
            Assert.Equal("BILL1,GIVEN1", Numbers("?due_days=7"));       // no date recorded counts as due now
            Assert.Equal("BILL1", Numbers("?due_days=0"));
            Assert.Equal("BILL1,GIVEN1,HAND1", Numbers("?due_days=30"));
            Assert.Equal("GIVEN1", Numbers("?direction=given"));
            Assert.Equal("BILL1,HAND1", Numbers("?direction=received&status=pending"));
            Assert.Equal("", Numbers("?status=cleared"));
            var owner = _t.Login("owner");
            foreach (var bad in new[] { "direction=in", "status=lost", "due_days=-1", "due_days=x" })
                Assert.Equal(400, owner.Get("cheques?" + bad).Status);
        }

        [Fact]
        public void Statuses_move_forward_only_and_only_a_bounce_changes_a_balance()
        {
            var (supplier, bill) = ThreeCheques();
            var owner = _t.Login("owner");
            int Id(string number) => (int)Numbered(List(), number)["id"];
            Reply Mark(string number, string status, string date = null) => owner.Post($"cheques/{Id(number)}/status", new { status, date, note = "test" });
            long Owed() => (long)owner.Get("supplier-accounts").Body["suppliers"].Single(s => (int)s["id"] == supplier)["outstanding_cents"];

            Assert.Equal(409, Mark("GIVEN1", "cleared").Status);       // not deposited yet
            Assert.Equal(200, Mark("GIVEN1", "deposited", Date(-1)).Status);
            Assert.Equal(409, Mark("GIVEN1", "cancelled").Status);
            long owed = Owed();
            Assert.Equal(200, Mark("GIVEN1", "bounced").Status);
            Assert.Equal(owed + 12000, Owed());       // not paid, so owed again (OQ-151)
            Assert.Equal(409, Mark("GIVEN1", "cleared").Status);       // final
            Assert.Equal(200, Mark("BILL1", "bounced").Status);
            Assert.Equal("paid", (string)owner.Get("bills/" + bill["id"]).Body["status"]);
            Assert.Equal(200, Mark("HAND1", "cancelled").Status);

            var row = Numbered(List(), "GIVEN1");
            Assert.Equal(("bounced", Date(0), "owner"), ((string)row["status"], (string)row["status_date"], (string)row["status_by"]));
            Assert.Equal(1, _t.Count($"SELECT COUNT(*) FROM cheques WHERE cheque_no='GIVEN1' AND deposited_on='{Date(-1)}'"));
            Assert.Equal(4, _t.Count("SELECT COUNT(*) FROM audit_log WHERE action='cheque_status'"));
            Assert.Equal((0L, 0L), ((long)List()["received_cents"], (long)List()["given_cents"]));

            Assert.Equal(400, Mark("HAND1", "pending").Status);
            Assert.Equal(400, Mark("HAND1", "deposited", Date(1)).Status);
            Assert.Equal(404, owner.Post("cheques/999/status", new { status = "cleared" }).Status);
        }

        [Fact]
        public void Deposits_of_cash_and_cheques_go_to_a_bank_account()
        {
            ThreeCheques();
            var owner = _t.Login("owner");
            var account = new { bank = "BOC", branch = "Kurunegala", account_name = "Madara Pharmacy", account_no = "123-456" };
            int id = (int)owner.Ok("bank-accounts", account)["id"];
            Assert.Equal(409, owner.Post("bank-accounts", account).Status);
            Assert.Equal(400, owner.Post("bank-accounts", new { bank = "BOC" }).Status);

            owner.Ok("bank-deposits", new { account_id = id, method = "cash", amount_cents = 100000, slip_no = "D1" });
            var cheques = List("?direction=received")["cheques"].Select(c => (int)c["id"]).ToArray();
            var done = owner.Ok("bank-deposits", new { account_id = id, method = "cheque", cheque_ids = cheques });
            Assert.Equal(12500, (long)done["amount_cents"]);
            Assert.All(List("?direction=received")["cheques"], c => Assert.Equal("deposited", (string)c["status"]));

            var deposits = owner.Get("bank-deposits").Body["deposits"];
            Assert.Equal("cheque:12500:2,cash:100000:0", string.Join(",", deposits.Select(d => $"{d["method"]}:{d["amount_cents"]}:{d["cheques"]}")));
            Assert.Equal(112500, (long)owner.Get("bank-accounts").Body["accounts"][0]["deposited_cents"]);

            // a cheque goes in once, only received ones, and nothing is saved when one is refused
            Assert.Equal(409, owner.Post("bank-deposits", new { account_id = id, method = "cheque", cheque_ids = cheques }).Status);
            int given = (int)Numbered(List(), "GIVEN1")["id"];
            Assert.Equal(422, owner.Post("bank-deposits", new { account_id = id, method = "cheque", cheque_ids = new[] { given } }).Status);
            Assert.Equal(422, owner.Post("bank-deposits", new { account_id = 99, method = "cash", amount_cents = 1 }).Status);
            Assert.Equal(400, owner.Post("bank-deposits", new { account_id = id, method = "cash", amount_cents = 0 }).Status);
            Assert.Equal(400, owner.Post("bank-deposits", new { account_id = id, method = "cash", amount_cents = 5, date = Date(1) }).Status);
            Assert.Equal(400, owner.Post("bank-deposits", new { account_id = id, method = "cheque" }).Status);
            Assert.Equal(2, _t.Count("SELECT COUNT(*) FROM bank_deposits"));
        }

        private int Account() => (int)_t.Login("owner").Ok("bank-accounts",
            new { bank = "BOC", account_name = "Madara Pharmacy", account_no = "123-456" })["id"];

        private int IdOf(string number) => (int)Numbered(List(), number)["id"];

        [Fact]
        public void A_bounced_cheque_comes_out_of_the_deposit_and_the_account_total()
        {
            ThreeCheques();
            var owner = _t.Login("owner");
            int account = Account();
            owner.Ok("bank-deposits", new { account_id = account, method = "cash", amount_cents = 1000 });
            owner.Ok("bank-deposits", new { account_id = account, method = "cheque", cheque_ids = new[] { IdOf("BILL1"), IdOf("HAND1") } });
            string Deposits() => string.Join(",", owner.Get("bank-deposits").Body["deposits"].Select(d => $"{d["method"]}:{d["amount_cents"]}"));
            long Total() => (long)owner.Get("bank-accounts").Body["accounts"][0]["deposited_cents"];
            Assert.Equal(("cheque:12500,cash:1000", 13500L), (Deposits(), Total()));

            owner.Ok($"cheques/{IdOf("HAND1")}/status", new { status = "bounced", note = "no funds" });
            Assert.Equal(("cheque:5000,cash:1000", 6000L), (Deposits(), Total()));
            owner.Ok($"cheques/{IdOf("BILL1")}/status", new { status = "bounced", note = "no funds" });
            Assert.Equal(("cheque:0,cash:1000", 1000L), (Deposits(), Total()));
        }

        [Fact]
        public void Marking_a_received_cheque_deposited_needs_an_account_and_records_the_deposit()
        {
            ThreeCheques();
            var owner = _t.Login("owner");
            string path = $"cheques/{IdOf("HAND1")}/status";
            Assert.Equal(400, owner.Post(path, new { status = "deposited" }).Status);
            Assert.Equal(422, owner.Post(path, new { status = "deposited", account_id = 99 }).Status);
            Assert.Equal(0, _t.Count("SELECT COUNT(*) FROM bank_deposits"));
            Assert.Equal("pending", (string)Numbered(List(), "HAND1")["status"]);

            int account = Account();
            owner.Ok(path, new { status = "deposited", account_id = account, date = Date(-1) });
            var deposit = Assert.Single(owner.Get("bank-deposits").Body["deposits"]);
            Assert.Equal(("cheque", 7500L, 1, Date(-1)), ((string)deposit["method"], (long)deposit["amount_cents"], (int)deposit["cheques"], (string)deposit["date"]));
            Assert.Equal(1, _t.Count("SELECT COUNT(*) FROM audit_log WHERE action='bank_deposit_create'"));
            // again is refused and leaves no second deposit
            Assert.Equal(409, owner.Post(path, new { status = "deposited", account_id = account }).Status);
            Assert.Equal(1, _t.Count("SELECT COUNT(*) FROM bank_deposits"));

            // neither cleared nor bounced before it reached the bank
            Assert.Equal(400, owner.Post(path, new { status = "cleared", date = Date(-2) }).Status);
            Assert.Equal(400, owner.Post(path, new { status = "bounced", note = "no funds", date = Date(-2) }).Status);
            owner.Ok(path, new { status = "cleared", date = Date(-1) });
            // a given cheque needs no account of ours
            owner.Ok($"cheques/{IdOf("GIVEN1")}/status", new { status = "deposited" });
            Assert.Equal(1, _t.Count("SELECT COUNT(*) FROM bank_deposits"));
        }

        [Fact]
        public void The_cheque_of_a_cancelled_bill_is_not_counted_or_deposited()
        {
            var (_, bill) = ThreeCheques();
            var owner = _t.Login("owner");
            Assert.Equal(12500, (long)List()["received_cents"]);
            owner.Ok($"bills/{bill["id"]}/cancel", new { reason = "mistake", return_to_stock = true });

            var list = List();
            Assert.Equal(7500, (long)list["received_cents"]);
            Assert.True((bool)Numbered(list, "BILL1")["bill_cancelled"]);
            Assert.EndsWith("(cancelled)", (string)Numbered(list, "BILL1")["details"]);
            int account = Account();
            var refused = owner.Post("bank-deposits", new { account_id = account, method = "cheque", cheque_ids = new[] { IdOf("HAND1"), IdOf("BILL1") } });
            Assert.Equal((422, "bill_cancelled"), (refused.Status, refused.Code));
            Assert.Equal(422, owner.Post($"cheques/{IdOf("BILL1")}/status", new { status = "deposited", account_id = account }).Status);
            Assert.Equal(0, _t.Count("SELECT COUNT(*) FROM bank_deposits"));
            Assert.Equal("pending", (string)Numbered(List(), "HAND1")["status"]);
        }

        [Fact]
        public void A_settlement_cheque_keeps_who_took_it_and_when()
        {
            _t.Sql(@"CREATE TABLE IF NOT EXISTS customer_payments (id INTEGER PRIMARY KEY, customer_id INTEGER, method TEXT,
                     amount_cents INTEGER, cheque_no TEXT, cheque_date TEXT, bank TEXT, shift_id INTEGER, received_by INTEGER, paid_at TEXT)");
            foreach (var missing in new[] { "received_by INTEGER", "paid_at TEXT" })       // in case the real table lacks them
                if (_t.Count($"SELECT COUNT(*) FROM pragma_table_info('customer_payments') WHERE name='{missing.Split(' ')[0]}'") == 0)
                    _t.Sql("ALTER TABLE customer_payments ADD COLUMN " + missing);
            long cashier = _t.Count("SELECT id FROM users WHERE username='cashier'");
            long customer = (int)_t.Login("owner", "O1").Ok("customers", new { name = "Kamal", consent_history = true })["id"];   // customer_payments.customer_id is required (WP-A)
            _t.Sql($@"INSERT INTO customer_payments(customer_id,method,amount_cents,cheque_no,received_by,paid_at)
                      VALUES({customer},'cheque',3000,'SET1',{cashier},'2026-01-05 10:00:00')");
            Assert.Single(List()["cheques"]);
            Assert.Equal(1, _t.Count($"SELECT COUNT(*) FROM cheques WHERE created_by={cashier} AND created_at='2026-01-05 10:00:00'"));
        }

        [Fact]
        public void Pay_later_settlements_by_cheque_are_listed_when_that_table_exists()
        {
            // the columns the customers package is to create
            _t.Sql(@"CREATE TABLE IF NOT EXISTS customer_payments (id INTEGER PRIMARY KEY, customer_id INTEGER, method TEXT,
                     amount_cents INTEGER, cheque_no TEXT, cheque_date TEXT, bank TEXT, shift_id INTEGER)");
            long customer = (int)_t.Login("owner", "O1").Ok("customers", new { name = "Kamal", consent_history = true })["id"];   // customer_payments.customer_id and received_by are required (WP-A)
            long cashier = _t.Count("SELECT id FROM users WHERE username='cashier'");
            _t.Sql($"INSERT INTO customer_payments(customer_id,received_by,method,amount_cents,cheque_no,cheque_date,bank) VALUES({customer},{cashier},'cheque',3000,'SET1','{Date(2)}','HNB'),({customer},{cashier},'cash',100,NULL,NULL,NULL)");
            var row = Assert.Single(List()["cheques"]);
            Assert.Equal(("received", "SET1", "HNB", Date(2), 3000L),
                ((string)row["direction"], (string)row["cheque_no"], (string)row["bank"], (string)row["due_date"], (long)row["amount_cents"]));
            Assert.Single(List()["cheques"]);
        }

        [Fact]
        public void Only_the_owner_may_use_cheques_and_banking_and_entries_are_checked()
        {
            foreach (var role in new[] { "cashier", "pharmacist", "assistant", "preparer" })
            {
                var s = _t.Login(role, "X1");
                foreach (var path in new[] { "cheques", "bank-accounts", "bank-deposits" })
                {
                    // a preparer may list the cheques, to mark one not paid (OQ-151)
                    Assert.Equal(role == "preparer" && path == "cheques" ? 200 : 403, s.Get(path).Status);
                    Assert.Equal(403, s.Post(path).Status);
                }
                Assert.Equal(403, s.Post("cheques/1/status", new { status = "cleared" }).Status);
            }
            var owner = _t.Login("owner");
            Assert.Equal(400, owner.Post("cheques", new { cheque_no = "1", due_date = Date(0), amount_cents = 1 }).Status);
            Assert.Equal(400, owner.Post("cheques", new { party = "A", cheque_no = "1", due_date = "soon", amount_cents = 1 }).Status);
            Assert.Equal(400, owner.Post("cheques", new { party = "A", cheque_no = "1", due_date = Date(0), amount_cents = 0 }).Status);
        }

        [Fact]
        public void A_version_10_database_gets_the_tables_and_running_again_changes_nothing()
        {
            string Shape() => _t.Sql(c => string.Join(";", new[] { "cheques", "bank_accounts", "bank_deposits" }.Select(table =>
                table + ":" + string.Join(",", Madara.Service.Db.Rows(c, "SELECT name, type, \"notnull\", pk FROM pragma_table_info('" + table + "')",
                    r => $"{r.GetValue(0)} {r.GetValue(1)} {r.GetValue(2)} {r.GetValue(3)}")))));
            string fresh = Shape();       // from schema.sql
            foreach (var table in new[] { "cheques", "bank_deposits", "bank_accounts" }) _t.Sql("DROP TABLE " + table);
            _t.Sql("PRAGMA user_version = 10");
            _t.Restart();
            Assert.Equal(TestService.LatestSchema, _t.Count("PRAGMA user_version"));
            Assert.Equal(fresh, Shape());
            ThreeCheques();
            List();
            _t.Restart();
            Assert.Equal(fresh, Shape());
            Assert.Equal(3, _t.Count("SELECT COUNT(*) FROM cheques"));
        }
    }
}
