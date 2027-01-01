using System;
using System.IO;
using System.Linq;
using Madara.Service;
using Madara.Service.Messaging;
using Newtonsoft.Json.Linq;
using Xunit;

namespace Madara.Tests
{
    public class SmsTests : StaffTestBase
    {
        private const string Token = "tok-SECRET-abc123";
        private readonly FakeBloomwire _api = new FakeBloomwire();

        public override void Dispose()
        {
            _api.Dispose();
            base.Dispose();
        }

        private static object Sms(bool enabled = true, string sender = "Madara", string promo = "", string token = Token)
            => new { enabled, sender_id = sender, promo_sender_id = promo, token };

        private Session Owner(object settings = null)
        {
            var owner = T.Login("owner", "O1");
            var r = Put(owner, "sms", settings ?? Sms());
            Assert.True(r.Status == 200, r.Body?.ToString());
            return owner;
        }

        private static int Queue(Session owner, string phone = "+94 77 123 4567", string body = "Your order is ready")
            => (int)owner.Ok("messages", new { channel = "sms", phone, body, kind = "message" })["id"];

        private static JToken Message(Session owner, int id)
            => owner.Get("messages").Body["messages"].Single(m => (int)m["id"] == id);

        [Fact]
        public void A_queued_message_is_posted_as_the_api_wants_it_and_marked_sent()
        {
            var owner = Owner();
            int id = Queue(owner);
            Assert.Equal(1, Outbox.ProcessDue());

            var call = Assert.Single(_api.Calls);
            Assert.Equal(("POST", "/v2/send", "Bearer " + Token), (call.Method, call.Path, call.Authorization));
            Assert.StartsWith("application/json", call.ContentType);
            Assert.True(JToken.DeepEquals(
                JObject.Parse("{\"channel\":\"sms\",\"from\":\"Madara\",\"to\":\"94771234567\",\"message\":\"Your order is ready\",\"priority\":2}"), call.Json), call.Body);
            Assert.Equal("sent", (string)Message(owner, id)["status"]);
            Assert.Equal("Bloomwire", (string)owner.Get("messages").Body["provider"]);
            Assert.True(InAudit("msg-1"));
        }

        [Theory]
        [InlineData("")]
        [InlineData("{\"status\":\"ok\",\"data\":\"queued\"}")]
        [InlineData("accepted")]
        public void A_success_reply_without_a_message_id_still_counts(string reply)
        {
            var owner = Owner();
            _api.Reply = reply;
            int id = Queue(owner);
            Assert.Equal(1, Outbox.ProcessDue());
            Assert.Equal("sent", (string)Message(owner, id)["status"]);
        }

        [Fact]
        public void Offers_use_the_promotional_sender_and_bulk_priority()
        {
            var owner = Owner(Sms(promo: "MadaraAds"));
            T.Sql(c => c.Insert("INSERT INTO customers(name_enc,phone_enc,consent_promo) VALUES(@n,@p,1)",
                ("@n", Crypto.Encrypt("Kamala Test")), ("@p", Crypto.Encrypt("0712223334"))));
            owner.Ok("messages", new { channel = "sms", phone = "0712223334", body = "Offer", kind = "promotion" });
            Queue(owner);
            Assert.Equal(2, Outbox.ProcessDue());
            Assert.Equal(("MadaraAds", 0), ((string)_api.Calls[0].Json["from"], (int)_api.Calls[0].Json["priority"]));
            Assert.Equal(("Madara", 2), ((string)_api.Calls[1].Json["from"], (int)_api.Calls[1].Json["priority"]));
        }

        [Theory]
        [InlineData(401, "{\"status\":\"error\",\"message\":\"Invalid token\",\"code\":401}")]
        [InlineData(200, "{\"status\":\"error\",\"message\":\"Invalid token\",\"code\":401}")]
        public void A_refused_token_is_tried_once_and_not_again_until_it_is_saved(int status, string reply)
        {
            var owner = Owner();
            _api.Status = status;
            _api.Reply = reply;
            int first = Queue(owner), second = Queue(owner, "0712223334");
            var now = DateTime.UtcNow.AddSeconds(1);
            for (int i = 0; i < 5; i++) Assert.Equal(0, Outbox.ProcessDue(now.AddHours(i)));

            Assert.Single(_api.Calls);
            foreach (int id in new[] { first, second })
                Assert.Equal(("queued", 0), ((string)Message(owner, id)["status"], (int)Message(owner, id)["attempts"]));
            Assert.Contains("refused", (string)owner.Get("messages").Body["provider"]);
            Assert.Equal("Bloomwire did not accept the API token (HTTP 401)", (string)Message(owner, first)["last_error"]);

            _api.Status = 200;
            _api.Reply = "{}";
            Assert.Equal(200, Put(owner, "sms", Sms(token: "tok-new-456")).Status);
            Assert.Equal(2, Outbox.ProcessDue(now.AddHours(9)));
            Assert.Equal("Bearer tok-new-456", _api.Calls.Last().Authorization);
        }

        [Theory]
        [InlineData(500)]
        [InlineData(503)]
        public void A_server_fault_is_tried_again_later_and_gives_up_after_three(int status)
        {
            var owner = Owner();
            _api.Status = status;
            _api.Reply = "<html>busy</html>";
            int id = Queue(owner);
            var now = DateTime.UtcNow.AddSeconds(1);
            Outbox.ProcessDue(now);
            Outbox.ProcessDue(now.AddMinutes(1));       // too soon
            Assert.Single(_api.Calls);
            Assert.Equal("queued", (string)Message(owner, id)["status"]);
            Outbox.ProcessDue(now.AddMinutes(6));
            Outbox.ProcessDue(now.AddHours(1));
            Outbox.ProcessDue(now.AddHours(2));
            Assert.Equal(3, _api.Calls.Length);
            Assert.Equal("failed", (string)Message(owner, id)["status"]);
        }

        [Theory]
        [InlineData(402, "credit")]
        [InlineData(403, "sender ID")]
        [InlineData(404, "did not find")]
        public void An_account_refusal_holds_the_whole_queue_until_a_test_or_a_save(int status, string reason)
        {
            var owner = Owner();
            _api.Status = status;
            _api.Reply = "{\"status\":\"error\",\"message\":\"no\"}";
            int first = Queue(owner), second = Queue(owner, "0712223334");
            var now = DateTime.UtcNow.AddSeconds(1);
            for (int i = 0; i < 4; i++) Outbox.ProcessDue(now.AddHours(i));
            T.Restart();                                    // a restart does not resume either
            Outbox.ProcessDue(now.AddHours(5));

            Assert.Single(_api.Calls);
            foreach (int id in new[] { first, second })
                Assert.Equal(("queued", 0), ((string)Message(owner = T.Login("owner", "O1"), id)["status"], (int)Message(owner, id)["attempts"]));
            Assert.Contains(reason, (string)owner.Get("sms").Body["problem"]);

            _api.Status = 200;
            _api.Reply = "{}";
            owner.Ok("sms/test");
            Assert.Null((string)owner.Get("sms").Body["problem"]);
            Assert.Equal(2, Outbox.ProcessDue(now.AddHours(6)));

            _api.Status = status;
            Queue(owner);
            Outbox.ProcessDue(now.AddHours(7));
            Assert.True(Outbox.Provider.Blocked);
            Assert.Equal(200, Put(owner, "sms", Sms(token: "")).Status);
            Assert.False(Outbox.Provider.Blocked);
        }

        [Fact]
        public void Too_many_requests_ends_the_run_without_using_a_try()
        {
            var owner = Owner();
            _api.Status = 429;
            int first = Queue(owner), second = Queue(owner, "0712223334");
            var now = DateTime.UtcNow.AddSeconds(1);
            for (int i = 1; i <= 5; i++)
            {
                Assert.Equal(0, Outbox.ProcessDue(now.AddMinutes(i)));
                Assert.Equal(i, _api.Calls.Length);
            }
            Assert.Equal(("queued", 0), ((string)Message(owner, first)["status"], (int)Message(owner, first)["attempts"]));
            _api.Status = 200;
            Assert.Equal(2, Outbox.ProcessDue(now.AddMinutes(6)));
            Assert.Equal("sent", (string)Message(owner, second)["status"]);
        }

        [Fact]
        public void Bloomwire_words_that_quote_part_of_a_message_are_not_stored()
        {
            var owner = Owner();
            _api.Status = 422;
            _api.Reply = "{\"status\":\"error\",\"message\":\"word Amoxicillin not allowed\"}";
            int id = Queue(owner, body: "Your Amoxicillin is ready");
            Outbox.ProcessDue();
            Assert.Equal("Bloomwire rejected the message (HTTP 422)", (string)Message(owner, id)["last_error"]);
            Assert.False(InDatabaseFiles("Amoxicillin"));
        }

        [Fact]
        public void Without_an_offers_sender_promotions_are_refused_and_queued_ones_wait()
        {
            var owner = Owner(Sms(promo: "MadaraAds"));
            T.Sql(c => c.Insert("INSERT INTO customers(name_enc,phone_enc,consent_promo) VALUES(@n,@p,1)",
                ("@n", Crypto.Encrypt("Kamala Test")), ("@p", Crypto.Encrypt("0712223334"))));
            var offer = new { channel = "sms", phone = "0712223334", body = "Offer", kind = "promotion" };
            int id = (int)owner.Ok("messages", offer)["id"];
            Assert.Equal(200, Put(owner, "sms", Sms()).Status);     // the offers sender is taken away

            var refused = owner.Post("messages", offer);
            Assert.Equal((400, "no_offers_sender"), (refused.Status, refused.Code));
            Queue(owner);
            Assert.Equal(1, Outbox.ProcessDue());
            Assert.Equal("Madara", (string)_api.Calls.Single().Json["from"]);
            Assert.Equal("queued", (string)Message(owner, id)["status"]);
        }

        [Theory]
        [InlineData("send")]
        [InlineData("discard")]
        public void Messages_from_before_SMS_was_first_switched_on_wait_for_the_owner(string choice)
        {
            var owner = T.Login("owner", "O1");
            int old = Queue(owner);
            Assert.Equal(200, Put(owner, "sms", Sms()).Status);
            int fresh = Queue(owner, "0712223334");
            Assert.Equal(1, Outbox.ProcessDue());
            Assert.Equal("94712223334", (string)_api.Calls.Single().Json["to"]);
            Assert.Equal(1, (int)owner.Get("sms").Body["held_count"]);

            // switching off and on again holds nothing new
            Put(owner, "sms", Sms(enabled: false));
            int whileOff = Queue(owner);
            Put(owner, "sms", Sms());
            Assert.Equal(1, (int)owner.Get("sms").Body["held_count"]);
            Assert.Equal(1, Outbox.ProcessDue());

            Assert.Equal(403, T.Login("cashier", "C1").Post("sms/held/" + choice).Status);
            Assert.Equal(0, (int)owner.Ok("sms/held/" + choice)["held_count"]);
            Assert.Equal(choice == "send" ? 1 : 0, Outbox.ProcessDue());
            Assert.Equal(choice == "send" ? "sent" : "cancelled", (string)Message(owner, old)["status"]);
            Assert.Equal(1, T.Count($"SELECT COUNT(*) FROM audit_log WHERE action='sms_held_{choice}'"));
        }

        [Fact]
        public void After_a_restore_waiting_and_half_sent_messages_are_held()
        {
            var owner = Owner();
            int waiting = Queue(owner), halfSent = Queue(owner, "0712223334");
            T.Sql($"UPDATE outbox_messages SET status='sending' WHERE id={halfSent}");
            string file = (string)owner.Ok("backup/run")["file"];
            T.Stop();
            Backup.Restore(T.DataDir, file);
            T.Restart();

            owner = T.Login("owner", "O1");
            Assert.Equal(0, Outbox.ProcessDue());
            Assert.Empty(_api.Calls);
            Assert.Equal(2, (int)owner.Get("sms").Body["held_count"]);
            foreach (int id in new[] { waiting, halfSent }) Assert.Equal("queued", (string)Message(owner, id)["status"]);
        }

        [Fact]
        public void A_row_left_sending_is_failed_at_start_and_never_resent()
        {
            var owner = Owner();
            int id = Queue(owner);
            T.Sql($"UPDATE outbox_messages SET status='sending' WHERE id={id}");
            T.Restart();
            owner = T.Login("owner", "O1");
            Assert.Equal(("failed", "interrupted, may have been sent"), ((string)Message(owner, id)["status"], (string)Message(owner, id)["last_error"]));
            Assert.Equal(0, Outbox.ProcessDue());
            Assert.Empty(_api.Calls);
        }

        [Fact]
        public void No_answer_in_time_is_tried_again()
        {
            var owner = Owner();
            BloomwireSms.Timeout = TimeSpan.FromMilliseconds(300);
            _api.DelayMs = 1500;
            int id = Queue(owner);
            var now = DateTime.UtcNow.AddSeconds(1);
            Outbox.ProcessDue(now);
            Assert.Equal(("queued", 1), ((string)Message(owner, id)["status"], (int)Message(owner, id)["attempts"]));
            Assert.Contains("did not answer", (string)Message(owner, id)["last_error"]);

            _api.DelayMs = 0;
            BloomwireSms.Timeout = TimeSpan.FromSeconds(15);
            Assert.Equal(1, Outbox.ProcessDue(now.AddMinutes(6)));
            Assert.Equal("sent", (string)Message(owner, id)["status"]);
        }

        [Fact]
        public void A_validation_error_is_not_retried_and_nothing_it_quotes_is_stored()
        {
            var owner = Owner();
            _api.Status = 422;
            _api.Reply = "{\"status\":\"error\",\"code\":422,\"message\":\"bad 94771234567 Secret-note " + Token + "\"}";
            int id = Queue(owner, body: "Secret-note");
            var now = DateTime.UtcNow.AddSeconds(1);
            for (int i = 0; i < 3; i++) Outbox.ProcessDue(now.AddHours(i));

            Assert.Single(_api.Calls);
            Assert.Equal("failed", (string)Message(owner, id)["status"]);
            string error = (string)Message(owner, id)["last_error"];
            Assert.Contains("422", error);
            Assert.DoesNotContain("771234567", error);
            Assert.DoesNotContain("Secret-note", error);
            Assert.DoesNotContain(Token, error);
        }

        [Theory]
        [InlineData("0112345678")]      // a land line
        [InlineData("+44 7700 900123")]
        [InlineData("077123456")]
        public void A_number_that_is_not_a_Sri_Lankan_mobile_is_never_sent(string phone)
        {
            var owner = Owner();
            int id = Queue(owner, phone);
            Assert.Equal(0, Outbox.ProcessDue());
            Assert.Empty(_api.Calls);
            Assert.Equal("failed", (string)Message(owner, id)["status"]);
            Assert.Contains("Sri Lankan mobile", (string)Message(owner, id)["last_error"]);
            Assert.Equal(400, owner.Post("sms/test-send", new { phone }).Status);
        }

        [Theory]
        [InlineData("0771234567", "94771234567")]
        [InlineData("+94 77 123 4567", "94771234567")]
        [InlineData("94771234567", "94771234567")]
        [InlineData("077-123-4567", "94771234567")]
        [InlineData("771234567", null)]
        [InlineData("0771234567x", null)]
        public void Numbers_are_written_with_the_country_code(string typed, string sent)
            => Assert.Equal(sent, BloomwireSms.Msisdn(typed));

        [Fact]
        public void Switched_off_or_without_a_token_messages_stay_queued()
        {
            var owner = T.Login("owner", "O1");
            int id = Queue(owner);
            Assert.Null(Outbox.Provider);
            Assert.Equal(400, Put(owner, "sms", Sms(token: "")).Status);
            Assert.Equal(400, Put(owner, "sms", Sms(sender: "")).Status);
            Assert.Equal(200, Put(owner, "sms", Sms(enabled: false)).Status);
            Assert.Null(Outbox.Provider);
            Assert.Equal(0, Outbox.ProcessDue());
            Assert.Equal("queued", (string)Message(owner, id)["status"]);
            Assert.Empty(_api.Calls);

            Assert.Equal(200, Put(owner, "sms", Sms(token: "")).Status);     // blank keeps the saved token
            Outbox.Provider = null;
            T.Restart();
            Assert.Equal(0, Outbox.ProcessDue());           // queued before SMS was first on: held
            Assert.Empty(_api.Calls);
            T.Login("owner", "O1").Ok("sms/held/send");
            Assert.Equal(1, Outbox.ProcessDue());
            Assert.Equal("Bearer " + Token, _api.Calls.Single().Authorization);
        }

        [Fact]
        public void Bad_sender_ids_and_tokens_are_refused()
        {
            var owner = T.Login("owner", "O1");
            Assert.Equal(400, Put(owner, "sms", Sms(sender: "Madara Pharm")).Status);
            Assert.Equal(400, Put(owner, "sms", Sms(sender: "TwelveLetter")).Status);
            Assert.Equal(400, Put(owner, "sms", Sms(promo: "a-b")).Status);
            Assert.Equal(400, Put(owner, "sms", Sms(token: "two words")).Status);
            Assert.Equal(0, T.Count("SELECT COUNT(*) FROM settings WHERE key LIKE 'sms%'"));
        }

        [Fact]
        public void Only_the_owner_reaches_the_sms_settings()
        {
            Owner();
            foreach (var role in new[] { "cashier", "assistant", "preparer", "pharmacist" })
            {
                var staff = T.Login(role, "X-" + role);
                Assert.Equal(403, staff.Get("sms").Status);
                Assert.Equal(403, Put(staff, "sms", Sms()).Status);
                Assert.Equal(403, staff.Post("sms/test").Status);
                Assert.Equal(403, staff.Post("sms/test-send", new { phone = "0771234567" }).Status);
            }
            Assert.Empty(_api.Calls);
        }

        [Fact]
        public void Test_connection_and_test_send_report_what_Bloomwire_says()
        {
            var owner = T.Login("owner", "O1");
            Assert.Equal(409, owner.Post("sms/test").Status);
            Assert.Equal(409, owner.Post("sms/test-send", new { phone = "0771234567" }).Status);
            Assert.Equal(200, Put(owner, "sms", Sms(enabled: false)).Status);    // can be tried before switching on

            _api.Reply = "{\"data\":{\"balance\":1234.50,\"currency\":\"LKR\"}}";
            Assert.Equal("Connected. Balance: LKR 1234.50", (string)owner.Ok("sms/test")["message"]);
            Assert.Equal(("GET", "/v2/account/balance"), (_api.Calls[0].Method, _api.Calls[0].Path));
            Assert.Null(Outbox.Provider);

            _api.Reply = "{}";
            owner.Ok("sms/test-send", new { phone = "0771234567" });
            Assert.Equal("94771234567", (string)_api.Calls[1].Json["to"]);

            _api.Status = 401;
            _api.Reply = "{\"status\":\"error\",\"message\":\"Invalid token\",\"code\":401}";
            var refused = owner.Post("sms/test");
            Assert.Equal(502, refused.Status);
            Assert.Contains("Invalid token", refused.Body.ToString());
            Assert.Equal(1, T.Count("SELECT COUNT(*) FROM audit_log WHERE action='sms_test_send'"));
            Assert.False(InAudit("771234567"));
        }

        [Fact]
        public void The_token_never_leaves_the_service_in_any_reply_audit_log_or_clear_text()
        {
            var owner = Owner();
            string replies = Put(owner, "sms", Sms()).Body.ToString();
            _api.Status = 500;
            _api.Reply = "{\"status\":\"error\",\"message\":\"token " + Token + " failed\",\"code\":500}";
            Queue(owner);
            Outbox.ProcessDue();
            replies += owner.Post("sms/test").Body.ToString();
            replies += owner.Post("sms/test-send", new { phone = "0771234567" }).Body.ToString();
            replies += owner.Get("sms").Body.ToString() + owner.Get("messages").Body + owner.Get("settings").Body;

            Assert.DoesNotContain(Token, replies);
            Assert.DoesNotContain("sms_", owner.Get("settings").Body.ToString());
            Assert.True((bool)owner.Get("sms").Body["token_set"]);
            Assert.Equal(404, Put(owner, "settings/sms_token", new { value = "x" }).Status);
            Assert.False(InAudit(Token));
            Assert.False(InDatabaseFiles(Token));
            using (var log = new StreamReader(new FileStream(Path.Combine(T.DataDir, "service.log"), FileMode.Open, FileAccess.Read, FileShare.ReadWrite)))
            {
                string text = log.ReadToEnd();
                Assert.DoesNotContain(Token, text);
                Assert.DoesNotContain("771234567", text);
            }
        }
    }
}
