using System.Linq;
using Newtonsoft.Json.Linq;
using Xunit;

namespace Madara.Tests
{
    public class ClaimTests : StaffTestBase
    {
        private int Insurer(string name = "Ceylinco") => (int)T.Login("owner", "O1").Ok("insurers", new { name })["id"];

        private static object Claim(object bill, int insurer, string member = "MEM-778899", string patient = "Sunil Perera")
            => new { bill_id = (int)((JObject)bill)["id"], insurer_id = insurer, member_no = member, patient_name = patient, doctor = "Dr Silva" };

        [Fact]
        public void A_claim_carries_the_bill_and_keeps_patient_details_encrypted()
        {
            int insurer = Insurer();
            var x = T.Stock(qty: 10);
            var till = T.Till("C1");
            var bill = Sell(till, x, 2);
            var claim = till.Ok("claims", Claim(bill, insurer));

            Assert.Equal("CL000001", (string)claim["claim_no"]);
            Assert.Equal("Ceylinco", (string)claim["insurer"]);
            Assert.Equal("MEM-778899", (string)claim["member_no"]);
            Assert.Equal("Sunil Perera", (string)claim["patient_name"]);
            Assert.Equal("Dr Silva", (string)claim["doctor"]);
            Assert.Equal((string)bill["bill_no"], (string)claim["bill_no"]);
            Assert.Equal(5000, (long)claim["net_cents"]);
            Assert.Equal(2, (int)claim["lines"].Single()["qty"]);

            foreach (var secret in new[] { "MEM-778899", "Sunil Perera", "Dr Silva" })
            {
                Assert.False(InDatabaseFiles(secret), secret);
                Assert.False(InAudit(secret), secret);
            }
            Assert.Equal(1, T.Count("SELECT COUNT(*) FROM audit_log WHERE action='claim_create'"));
            Assert.Equal(1, till.Get("claims?q=" + bill["bill_no"]).Body["claims"].Count());
            Assert.Equal("Sunil Perera", (string)till.Get("claims/" + claim["id"]).Body["patient_name"]);
        }

        [Fact]
        public void One_claim_per_bill_and_every_print_after_the_first_is_a_copy()
        {
            int insurer = Insurer();
            var x = T.Stock(qty: 10);
            var till = T.Till("C1");
            var first = Sell(till, x);
            var claim = till.Ok("claims", Claim(first, insurer));
            var twice = till.Post("claims", Claim(first, insurer));
            Assert.Equal(409, twice.Status);
            Assert.Contains("CL000001", twice.Body.ToString());
            Assert.Equal("CL000002", (string)till.Ok("claims", Claim(Sell(till, x), insurer))["claim_no"]);

            Assert.False((bool)till.Ok($"claims/{claim["id"]}/print")["copy"]);
            Assert.True((bool)till.Ok($"claims/{claim["id"]}/print")["copy"]);
            Assert.Equal(2, T.Count($"SELECT print_count FROM insurance_claims WHERE id={claim["id"]}"));

            T.Login("owner", "O1").Ok($"bills/{first["id"]}/cancel", new { reason = "no", return_to_stock = true });
            Assert.Equal(409, till.Post($"claims/{claim["id"]}/print").Status);
        }

        [Fact]
        public void Bad_claims_are_refused()
        {
            int insurer = Insurer();
            var x = T.Stock(qty: 10);
            var till = T.Till("C1");
            var bill = Sell(till, x);
            Assert.Equal(400, till.Post("claims", Claim(bill, insurer, member: " ")).Status);
            Assert.Equal(400, till.Post("claims", Claim(bill, insurer, patient: "")).Status);
            Assert.Equal(400, till.Post("claims", Claim(bill, insurer, patient: new string('a', 101))).Status);
            Assert.Equal(400, till.Post("claims", Claim(bill, 999)).Status);
            Assert.Equal(404, till.Post("claims", new { bill_no = "B999999", insurer_id = insurer, member_no = "m", patient_name = "p" }).Status);
            Assert.Equal(404, till.Get("claims/999").Status);
            T.Login("owner", "O1").Ok($"bills/{bill["id"]}/cancel", new { reason = "no", return_to_stock = true });
            Assert.Equal(409, till.Post("claims", Claim(bill, insurer)).Status);
            Assert.Equal(0, T.Count("SELECT COUNT(*) FROM insurance_claims"));

            var assistant = T.Login("assistant", "A1");
            Assert.Equal(403, assistant.Get("claims").Status);
            Assert.Equal(403, assistant.Post("claims", Claim(bill, insurer)).Status);
            Assert.Equal(403, assistant.Get("insurers").Status);
        }

        [Fact]
        public void The_owner_keeps_the_insurer_list_and_returns_are_shown_on_the_claim()
        {
            var owner = T.Login("owner", "O1");
            int insurer = Insurer();
            var x = T.Stock(qty: 10);
            var till = T.Till("C1");
            Assert.Equal(403, till.Post("insurers", new { name = "Other" }).Status);
            Assert.Equal(409, owner.Post("insurers", new { name = " ceylinco " }).Status);
            Assert.Equal(400, owner.Post("insurers", new { name = "" }).Status);
            var bill = Sell(till, x, 2);
            Assert.Equal(200, Put(owner, "insurers/" + insurer, new { name = "Ceylinco Life", active = false }).Status);
            Assert.False((bool)till.Get("insurers").Body["insurers"][0]["active"]);
            Assert.Equal(400, till.Post("claims", Claim(bill, insurer)).Status);       // switched off

            Put(owner, "insurers/" + insurer, new { name = "Ceylinco Life", active = true });
            Return(till, bill, x);
            var claim = till.Ok("claims", Claim(bill, insurer));
            Assert.Equal(5000, (long)claim["net_cents"]);
            Assert.Equal(2500, (long)claim["returns_cents"]);
        }
    }
}
