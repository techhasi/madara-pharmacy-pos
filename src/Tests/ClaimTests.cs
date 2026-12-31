using System.Linq;
using Madara.Service;
using Newtonsoft.Json.Linq;
using Xunit;

namespace Madara.Tests
{
    public class ClaimTests : StaffTestBase
    {
        private static object Claim(object bill, string patient = "Sunil Perera", object age = null, string doctor = "Dr Silva")
            => new { bill_id = (int)((JObject)bill)["id"], patient_name = patient, patient_age = age ?? 57, doctor };

        [Fact]
        public void A_claim_carries_the_bill_and_keeps_patient_details_encrypted()
        {
            var x = T.Stock(qty: 10);
            var till = T.Till("C1");
            var bill = Sell(till, x, 2);
            var claim = till.Ok("claims", Claim(bill));

            Assert.Equal("CL000001", (string)claim["claim_no"]);
            Assert.Equal("Sunil Perera", (string)claim["patient_name"]);
            Assert.Equal(57, (int)claim["patient_age"]);
            Assert.Equal("Dr Silva", (string)claim["doctor"]);
            Assert.Null(claim["insurer"]);
            Assert.Null(claim["member_no"]);
            Assert.Equal((string)bill["bill_no"], (string)claim["bill_no"]);
            Assert.Equal(5000, (long)claim["net_cents"]);
            Assert.Equal(2, (int)claim["lines"].Single()["qty"]);

            foreach (var secret in new[] { "Sunil Perera", "Dr Silva" })
            {
                Assert.False(InDatabaseFiles(secret), secret);
                Assert.False(InAudit(secret), secret);
            }
            // the age is too short to search the files for: the stored bytes must be the encrypted form
            byte[] age = T.Sql(c => (byte[])c.Scalar("SELECT age_enc FROM insurance_claims"));
            Assert.True(age.Length > 2);
            Assert.Equal("57", Crypto.Decrypt(age));
            Assert.False(InAudit("patient_age"));
            Assert.Equal(1, T.Count("SELECT COUNT(*) FROM audit_log WHERE action='claim_create'"));
            Assert.Equal(1, till.Get("claims?q=" + bill["bill_no"]).Body["claims"].Count());
            Assert.Equal("Sunil Perera", (string)till.Get("claims/" + claim["id"]).Body["patient_name"]);
        }

        [Fact]
        public void One_claim_per_bill_and_every_print_after_the_first_is_a_copy()
        {
            var x = T.Stock(qty: 10);
            var till = T.Till("C1");
            var first = Sell(till, x);
            var claim = till.Ok("claims", Claim(first));
            var twice = till.Post("claims", Claim(first));
            Assert.Equal(409, twice.Status);
            Assert.Contains("CL000001", twice.Body.ToString());
            Assert.Equal("CL000002", (string)till.Ok("claims", Claim(Sell(till, x)))["claim_no"]);

            Assert.False((bool)till.Ok($"claims/{claim["id"]}/print")["copy"]);
            Assert.True((bool)till.Ok($"claims/{claim["id"]}/print")["copy"]);
            Assert.Equal(2, T.Count($"SELECT print_count FROM insurance_claims WHERE id={claim["id"]}"));

            T.Login("owner", "O1").Ok($"bills/{first["id"]}/cancel", new { reason = "no", return_to_stock = true });
            Assert.Equal(409, till.Post($"claims/{claim["id"]}/print").Status);
        }

        [Fact]
        public void Patient_name_age_and_doctor_are_required()
        {
            var x = T.Stock(qty: 10);
            var till = T.Till("C1");
            var bill = Sell(till, x);
            int id = (int)bill["id"];
            Assert.Equal(400, till.Post("claims", Claim(bill, patient: "")).Status);
            Assert.Equal(400, till.Post("claims", Claim(bill, patient: new string('a', 101))).Status);
            Assert.Equal(400, till.Post("claims", Claim(bill, doctor: " ")).Status);
            Assert.Equal(400, till.Post("claims", new { bill_id = id, patient_name = "P", doctor = "D" }).Status);
            Assert.Equal(400, till.Post("claims", Claim(bill, age: -1)).Status);
            Assert.Equal(400, till.Post("claims", Claim(bill, age: 131)).Status);
            Assert.Equal(400, till.Post("claims", Claim(bill, age: "old")).Status);
            Assert.Equal(404, till.Post("claims", new { bill_no = "B999999", patient_name = "p", patient_age = 1, doctor = "d" }).Status);
            Assert.Equal(404, till.Get("claims/999").Status);
            Assert.Equal(0, T.Count("SELECT COUNT(*) FROM insurance_claims"));
            Assert.Equal(0, (int)till.Ok("claims", Claim(bill, age: 0))["patient_age"]);
            Assert.Equal(130, (int)till.Ok("claims", Claim(Sell(till, x), age: 130))["patient_age"]);

            var cancelled = Sell(till, x);
            T.Login("owner", "O1").Ok($"bills/{cancelled["id"]}/cancel", new { reason = "no", return_to_stock = true });
            Assert.Equal(409, till.Post("claims", Claim(cancelled)).Status);

            var assistant = T.Login("assistant", "A1");
            Assert.Equal(403, assistant.Get("claims").Status);
            Assert.Equal(403, assistant.Post("claims", Claim(bill)).Status);
        }

        [Fact]
        public void The_owner_keeps_the_insurer_list()
        {
            var owner = T.Login("owner", "O1");
            int insurer = (int)owner.Ok("insurers", new { name = "Ceylinco" })["id"];
            var till = T.Till("C1");
            Assert.Equal(403, till.Post("insurers", new { name = "Other" }).Status);
            Assert.Equal(409, owner.Post("insurers", new { name = " ceylinco " }).Status);
            Assert.Equal(400, owner.Post("insurers", new { name = "" }).Status);
            Assert.Equal(200, Put(owner, "insurers/" + insurer, new { name = "Ceylinco Life", active = false }).Status);
            Assert.False((bool)till.Get("insurers").Body["insurers"][0]["active"]);
            Put(owner, "insurers/" + insurer, new { name = "Ceylinco Life", active = true });
            Assert.True((bool)till.Get("insurers").Body["insurers"][0]["active"]);
            Assert.Equal(403, T.Login("assistant", "A1").Get("insurers").Status);
        }

        [Fact]
        public void Returns_are_shown_on_the_claim()
        {
            var x = T.Stock(qty: 10);
            var till = T.Till("C1");
            var bill = Sell(till, x, 2);
            Return(till, bill, x);
            var claim = till.Ok("claims", Claim(bill));
            Assert.Equal(5000, (long)claim["net_cents"]);
            Assert.Equal(2500, (long)claim["returns_cents"]);
        }

        [Fact]
        public void Claims_made_before_the_age_was_asked_for_survive_the_upgrade()
        {
            var x = T.Stock(qty: 10);
            var till = T.Till("C1");
            var bill = Sell(till, x);
            // the table as user_version 15 made it, holding one claim
            T.Sql("DROP TABLE insurance_claims");
            T.Sql(@"CREATE TABLE insurance_claims (id INTEGER PRIMARY KEY, claim_no TEXT NOT NULL UNIQUE,
                    bill_id INTEGER NOT NULL UNIQUE REFERENCES bills(id), insurer_id INTEGER NOT NULL REFERENCES insurers(id),
                    member_no_enc BLOB NOT NULL, patient_enc BLOB NOT NULL, doctor_enc BLOB, print_count INTEGER NOT NULL DEFAULT 0,
                    created_by INTEGER NOT NULL REFERENCES users(id),
                    created_at TEXT NOT NULL DEFAULT (strftime('%Y-%m-%dT%H:%M:%fZ','now')))");
            T.Sql("INSERT INTO insurers(name) VALUES('Ceylinco')");
            T.Sql(c => c.Exec(@"INSERT INTO insurance_claims(claim_no,bill_id,insurer_id,member_no_enc,patient_enc,print_count,created_by)
                                VALUES('CL000001',@b,1,@m,@p,1,1)",
                ("@b", (int)bill["id"]), ("@m", Crypto.Encrypt("MEM-1")), ("@p", Crypto.Encrypt("Old Patient"))));
            T.Sql("PRAGMA user_version = 15");
            T.Restart();
            T.Restart();        // running it again does no harm

            Assert.Equal(TestService.LatestSchema, T.Count("PRAGMA user_version"));
            Assert.Equal(1, T.Count("SELECT COUNT(*) FROM insurance_claims WHERE insurer_id=1 AND member_no_enc IS NOT NULL AND print_count=1"));
            Assert.Equal(1, T.Count("SELECT COUNT(*) FROM insurers"));
            till = T.Till("C1");
            var old = till.Get("claims/1").Body;
            Assert.Equal("Old Patient", (string)old["patient_name"]);
            Assert.Equal(JTokenType.Null, old["patient_age"]?.Type ?? JTokenType.Null);
            Assert.Equal("CL000002", (string)till.Ok("claims", Claim(Sell(till, x)))["claim_no"]);
        }
    }
}
