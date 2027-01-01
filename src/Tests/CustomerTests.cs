using System;
using System.Data.SQLite;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Madara.Service;
using Newtonsoft.Json.Linq;
using Xunit;
using static Madara.Tests.TestService;

namespace Madara.Tests
{
    /// <summary>US-20 to US-22: consent, encrypted storage, lookup, the customer on a bill and the purchase history.</summary>
    public sealed class CustomerTests : IDisposable
    {
        private readonly TestService _t = new TestService();
        public void Dispose() => _t.Dispose();

        /// <summary>A customer with history consent; credit_limit above zero also allows pay later.</summary>
        internal static int Customer(TestService t, string name = "Nimal Perera", string phone = "0771234567", long limit = 0)
        {
            var owner = t.Login("owner", "CUST");
            int id = (int)owner.Ok("customers", new { name, phone, consent_history = true })["id"];
            if (limit > 0) Assert.Equal(200, Put(owner, id, new { credit_allowed = true, credit_limit_cents = limit }).Status);
            return id;
        }

        internal static Reply Put(Session s, int id, object body) => s.Send("PUT", $"/api/v1/customers/{id}", body);

        internal static int Slip(TestService t, (int Item, int Batch) x, int qty = 1, int? customer = null, bool wholesale = false, long price = 2500)
            => (int)t.Login(wholesale ? "owner" : "assistant", wholesale ? "W1" : "A1").Ok("slips", new
            { lines = new[] { Line(x, qty, price) }, customer_id = customer, wholesale, buyer_name = wholesale ? "Clinic" : null })["id"];

        [Fact] public void A_customer_needs_a_name_and_a_consent_and_stores_who_and_when()
        {
            var cashier = _t.Login("cashier", "C1");
            Assert.Equal(400, cashier.Post("customers", new { phone = "0771234567", consent_history = true }).Status);
            var none = cashier.Post("customers", new { name = "Kamal", consent_history = false });
            Assert.Equal((400, "consent_required"), (none.Status, none.Code));
            var added = cashier.Ok("customers", new { name = "Kamal", consent_refill = true });
            Assert.False((bool)added["consent_history"]);
            Assert.Equal(1, _t.Count($"SELECT COUNT(*) FROM customers WHERE consent_refill=1 AND consent_refill_at IS NOT NULL AND consent_by={cashier.UserId} AND consent_history_at IS NULL"));

            // saved, but not put on a slip or a bill without history consent
            var x = _t.Stock();
            var slip = _t.Login("assistant", "A1").Post("slips", new { lines = new[] { Line(x) }, customer_id = (int)added["id"] });
            Assert.Equal((400, "no_consent"), (slip.Status, slip.Code));
            var bill = _t.Till("C2").Post("bills", new { slip_id = Slip(_t, x), customer_id = (int)added["id"], payments = Cash(2500) });
            Assert.Equal((400, "no_consent"), (bill.Status, bill.Code));
            Assert.Equal(0, _t.Count("SELECT COUNT(*) FROM bills"));
        }

        [Fact] public void Name_phone_birth_date_and_address_are_never_stored_or_logged_in_clear()
        {
            var cashier = _t.Login("cashier", "C1");
            int id = (int)cashier.Ok("customers", new { name = "Zebediah Quillfeather", phone = "077 987 6543", dob = "1961-02-03", address = "17 Saffron Lane", consent_history = true })["id"];
            Assert.Equal(200, Put(cashier, id, new { name = "Zebediah Quillfeather Senior", consent_promo = true }).Status);
            var x = _t.Stock();
            _t.Till("C1").Ok("bills", new { slip_id = Slip(_t, x, customer: id), payments = Cash(2500) });

            _t.Sql("PRAGMA wal_checkpoint(TRUNCATE)");
            var bytes = new StringBuilder();
            foreach (var file in Directory.GetFiles(_t.DataDir, "madara.db*"))
                using (var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                using (var memory = new MemoryStream())
                {
                    stream.CopyTo(memory);
                    bytes.Append(Encoding.UTF8.GetString(memory.ToArray()));
                }
            var log = _t.Sql(c => string.Join("\n", c.Rows("SELECT COALESCE(old_json,'')||COALESCE(new_json,'') FROM audit_log", r => r.Str(0))));
            foreach (var secret in new[] { "Quillfeather", "Zebediah", "9876543", "987 6543", "1961-02-03", "Saffron" })
            {
                Assert.DoesNotContain(secret, bytes.ToString());
                Assert.DoesNotContain(secret, log);
            }
            Assert.Contains("customer_create", _t.Sql(c => c.Text("SELECT GROUP_CONCAT(action) FROM audit_log")));
            Assert.Equal("Zebediah Quillfeather Senior", (string)cashier.Get("customers/" + id).Body["name"]);
        }

        [Fact] public void A_phone_is_found_exactly_however_it_is_typed_and_a_name_by_any_part()
        {
            int id = Customer(_t, "Sunil Fernando", "+94 77 123 4567");
            Customer(_t, "Anoma Silva", "0712222222");
            var cashier = _t.Login("cashier", "C1");
            JArray Find(string q) => (JArray)cashier.Get("customers/search?q=" + Uri.EscapeDataString(q)).Body["customers"];
            foreach (var typed in new[] { "0771234567", "94771234567", "+94 77-123-4567" })
                Assert.Equal(id, (int)Assert.Single(Find(typed))["id"]);
            Assert.Empty(Find("0771234560"));
            Assert.Equal(id, (int)Assert.Single(Find("FERN"))["id"]);
            Assert.Equal(2, Find("").Count);
        }

        [Fact] public void Altered_ciphertext_is_refused()
        {
            int id = Customer(_t);
            var blob = _t.Sql(c => (byte[])c.Scalar("SELECT name_enc FROM customers WHERE id=@i", ("@i", id)));
            blob[20] ^= 1;
            Assert.Throws<CryptographicException>(() => Crypto.Decrypt(blob));
            _t.Sql(c => c.Exec("UPDATE customers SET name_enc=@b", ("@b", blob)));
            var r = _t.Login("cashier", "C1").Get("customers/" + id);
            Assert.Equal(500, r.Status);
            Assert.DoesNotContain("Nimal", r.Body?.ToString() ?? "");
        }

        [Fact] public void Only_the_owner_deactivates_or_removes_and_never_with_money_owed()
        {
            int id = Customer(_t, limit: 10000);
            var x = _t.Stock();
            var till = _t.Till("C1");
            till.Ok("bills", new { slip_id = Slip(_t, x, customer: id), payments = new[] { new { method = "credit", amount_cents = 2500 } } });
            var owner = _t.Login("owner", "O1");
            Assert.Equal(403, till.Post($"customers/{id}/anonymise").Status);
            Assert.Equal(403, Put(till, id, new { active = false }).Status);
            Assert.Equal(403, Put(till, id, new { credit_limit_cents = 999999 }).Status);
            var refused = owner.Post($"customers/{id}/anonymise");
            Assert.Equal((409, "balance_not_zero"), (refused.Status, refused.Code));

            till.Ok($"customers/{id}/payments", new { amount_cents = 2500, method = "cash", request_id = Guid.NewGuid() });
            var removed = owner.Ok($"customers/{id}/anonymise");
            Assert.Equal("Removed customer", (string)removed["name"]);
            Assert.Null((string)removed["phone"]);
            Assert.Equal(1, _t.Count("SELECT COUNT(*) FROM customers WHERE phone_enc IS NULL AND phone_hash IS NULL AND dob_enc IS NULL AND address_enc IS NULL AND active=0 AND consent_history=0"));
            Assert.Empty((JArray)till.Get("customers/search?q=0771234567").Body["customers"]);
            Assert.Equal(409, Put(owner, id, new { name = "Back again" }).Status);
            Assert.Equal(400, _t.Login("assistant", "A1").Post("slips", new { lines = new[] { Line(x) }, customer_id = id }).Status);

            int other = Customer(_t, "Deactivate Me", "0700000001");
            Assert.Equal(200, Put(owner, other, new { active = false }).Status);
            Assert.Empty((JArray)till.Get("customers/search?q=Deactivate").Body["customers"]);
            Assert.Single((JArray)owner.Get("customers/search?q=Deactivate&all=true").Body["customers"]);
        }

        [Fact] public void Removing_a_customer_clears_the_number_and_text_of_their_messages()
        {
            int id = Customer(_t, "Gone", "0771234567"), other = Customer(_t, "Stays", "0700000001");
            var owner = _t.Login("owner", "O1");
            owner.Ok("messages", new { customer_id = id, channel = "sms", kind = "message", body = "your medicine is ready" });
            owner.Ok("messages", new { phone = "+94 77 123 4567", channel = "sms", kind = "message", body = "typed by hand" });
            owner.Ok("messages", new { customer_id = other, channel = "sms", kind = "message", body = "not theirs" });

            owner.Ok($"customers/{id}/anonymise");

            var messages = owner.Get("messages").Body["messages"].OrderBy(m => (int)m["id"]).ToList();
            Assert.Equal("||cancelled,||cancelled,0700000001|not theirs|queued",
                string.Join(",", messages.Select(m => $"{m["phone"]}|{m["body"]}|{m["status"]}")));
        }

        [Fact] public void The_slip_carries_the_customer_and_the_cashier_can_change_or_clear_it()
        {
            int first = Customer(_t, "First", "0700000001"), second = Customer(_t, "Second", "0700000002");
            var x = _t.Stock();
            var till = _t.Till("C1");

            var slip = _t.Login("assistant", "A1").Ok("slips", new { lines = new[] { Line(x) }, customer_id = first });
            Assert.Equal((first, "First"), ((int)slip["customer_id"], (string)slip["customer_name"]));
            var kept = till.Ok("bills", new { slip_id = (int)slip["id"], payments = Cash(2500) });
            var changed = till.Ok("bills", new { slip_id = Slip(_t, x, customer: first), customer_id = second, payments = Cash(2500) });
            var cleared = till.Ok("bills", new { slip_id = Slip(_t, x, customer: first), customer_id = 0, payments = Cash(2500) });
            var added = till.Ok("bills", new { slip_id = Slip(_t, x), customer_id = second, payments = Cash(2500) });
            long Of(JObject bill) => _t.Count($"SELECT COALESCE(customer_id,0) FROM bills WHERE id={bill["id"]}");
            Assert.Equal(new long[] { first, second, 0, second }, new[] { Of(kept), Of(changed), Of(cleared), Of(added) });

            // the receipt names the customer only when the owner says so
            Assert.Null((string)till.Get("bills/" + kept["id"]).Body["customer_name"]);
            Assert.Equal(200, _t.Login("owner", "O1").Send("PUT", "/api/v1/settings/receipt_show_customer", new { value = "1" }).Status);
            Assert.Equal("First", (string)till.Get("bills/" + kept["id"]).Body["customer_name"]);
        }

        [Fact] public void History_is_newest_first_paged_without_cost_and_not_for_assistants_or_preparers()
        {
            int id = Customer(_t);
            var x = _t.Stock();
            var till = _t.Till("C1");
            for (int i = 1; i <= 3; i++)
                till.Ok("bills", new { slip_id = Slip(_t, x, i, id), payments = Cash(2500 * i) });
            var page = _t.Login("pharmacist", "P1").Get($"customers/{id}/history?limit=2").Body;
            Assert.Equal(3, (int)page["total"]);
            var bills = (JArray)page["bills"];
            Assert.Equal((2, 3, 7500L), (bills.Count, (int)bills[0]["qty"], (long)bills[0]["net_cents"]));
            Assert.Contains("x3", (string)bills[0]["items"]);
            Assert.DoesNotContain("cost", page.ToString());
            Assert.Single((JArray)till.Get($"customers/{id}/history?limit=2&offset=2").Body["bills"]);
            foreach (var role in new[] { "assistant", "preparer" })
                Assert.Equal(403, _t.Login(role, "S1").Get($"customers/{id}/history").Status);

            // figures are not shown to those who take no money
            var seen = _t.Login("assistant", "A1").Get("customers/" + id).Body;
            Assert.Equal((0L, 0L), ((long)seen["balance_cents"], (long)seen["points"]));
            Assert.Equal(403, _t.Login("preparer", "R1").Post("customers", new { name = "X", consent_history = true }).Status);

            Assert.Equal(200, Put(till, id, new { consent_history = false }).Status);
            Assert.Equal("no_consent", till.Get($"customers/{id}/history").Code);
        }

        [Fact] public void Five_thousand_customers_are_searched_in_under_300_ms()
        {
            _t.Sql(c =>
            {
                Db.WithImmediate(c, () =>
                {
                    for (int i = 0; i < 5000; i++)
                        c.Exec("INSERT INTO customers(name_enc,phone_enc,phone_hash,consent_history) VALUES(@n,@p,@h,1)",
                            ("@n", Crypto.Encrypt("Customer " + i)), ("@p", Crypto.Encrypt("07" + i.ToString("D8"))),
                            ("@h", Crypto.PhoneHash("07" + i.ToString("D8"))));
                });
                return 0;
            });
            var cashier = _t.Login("cashier", "C1");
            cashier.Get("customers/search?q=warm");
            foreach (var (q, total) in new[] { ("Customer 4999", 1), ("0700001234", 1) })
            {
                var watch = Stopwatch.StartNew();
                var r = cashier.Get("customers/search?q=" + Uri.EscapeDataString(q));
                watch.Stop();
                Assert.Equal(total, (int)r.Body["total"]);
                Assert.True(watch.ElapsedMilliseconds < 300, $"{q}: {watch.ElapsedMilliseconds} ms");
            }
        }

        // ── the upgrade ──────────────────────────────────────────────────────
        private static readonly string[] Tables = { "customers", "slips", "bills", "customer_payments", "customer_ledger", "loyalty_ledger" };

        private static string Columns(SQLiteConnection c) => string.Join("\n", Tables.Select(t => t + ": " + string.Join(", ",
            c.Rows($"SELECT name,type,\"notnull\",COALESCE(dflt_value,''),pk FROM pragma_table_info('{t}')",
                r => $"{r.Str(0)} {r.Str(1)} {r.Str(2)} {r.Str(3)} {r.Str(4)}").OrderBy(s => s))));

        [Fact] public void A_version_10_database_upgrades_to_the_same_columns_and_running_it_again_changes_nothing()
        {
            var fresh = _t.Sql(Columns);
            string schema;
            using (var reader = new StreamReader(typeof(ServiceHost).Assembly.GetManifestResourceStream("schema.sql")))
                schema = reader.ReadToEnd().Replace("\r\n", "\n");
            // the schema as it was: without this package's section and the columns it added to customers
            int from = schema.IndexOf("-- R2/R3 WP-A"), to = schema.IndexOf("-- R2/R3 ", from + 10);
            schema = schema.Remove(from, (to < 0 ? schema.Length : to) - from);
            int added = schema.IndexOf("    -- user_version 11"), end = schema.IndexOf("\n);", added);
            schema = schema.Remove(added, end - added);
            int comma = schema.LastIndexOf(",                   -- not used", StringComparison.Ordinal);
            int last = schema.LastIndexOf("(strftime('%Y-%m-%dT%H:%M:%fZ','now')),", added, StringComparison.Ordinal);
            schema = schema.Remove(last + "(strftime('%Y-%m-%dT%H:%M:%fZ','now'))".Length, 1);
            Assert.True(comma > 0);

            string dir = Path.Combine(Path.GetTempPath(), "madara-tests", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            string db = Path.Combine(dir, "madara.db");
            using (var c = new SQLiteConnection($"Data Source={db};Pooling=False"))
            {
                c.Open();
                c.Exec(schema);
                Assert.Equal(0, c.Long("SELECT COUNT(*) FROM pragma_table_info('bills') WHERE name='customer_id'"));
                c.Exec("PRAGMA user_version = 10");
            }
            string Snapshot()
            {
                using (var c = Db.Open())
                    return c.Long("PRAGMA user_version") + "\n" + string.Join("\n", c.Rows("SELECT sql FROM sqlite_master ORDER BY name", r => r.Str(0)))
                           + "\n" + c.Long("SELECT COUNT(*) FROM settings");
            }
            _t.Stop();
            try
            {
                Db.Init(db);
                Assert.Equal(fresh, _t.Sql(Columns));
                Assert.Equal(TestService.LatestSchema, _t.Count("PRAGMA user_version"));
                var once = Snapshot();
                Db.Init(db);
                Assert.Equal(once, Snapshot());
            }
            finally
            {
                SQLiteConnection.ClearAllPools();
                _t.Restart();
                try { Directory.Delete(dir, true); } catch (IOException) { }
            }
        }
    }
}
