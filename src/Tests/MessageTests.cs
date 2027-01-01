using System;
using System.Collections.Generic;
using System.Data.SQLite;
using System.Linq;
using Madara.Service;
using Madara.Service.Messaging;
using Newtonsoft.Json.Linq;
using Xunit;

namespace Madara.Tests
{
    public class FakeProvider : IMessageProvider
    {
        public bool Fail;
        public readonly List<(string Channel, string Phone, string Body)> Sent = new List<(string, string, string)>();
        public string Name => "Test provider";
        public bool Blocked => false;
        public string Send(string channel, string kind, string phone, string body)
        {
            if (Fail) throw new InvalidOperationException("rejected for " + phone);
            Sent.Add((channel, phone, body));
            return null;
        }
    }

    public class MessageTests : StaffTestBase
    {
        private static object Message(string phone = "077 123 4567", string body = "Your order is ready", string kind = "message")
            => new { channel = "sms", phone, body, kind };

        private JToken First(Session owner) => owner.Get("messages").Body["messages"][0];

        private long Customer(string phone, bool promo = false, bool refill = false)
            => T.Sql(c => c.Insert("INSERT INTO customers(name_enc,phone_enc,consent_promo,consent_refill) VALUES(@n,@p,@pr,@r)",
                ("@n", Crypto.Encrypt("Kamala Test")), ("@p", Crypto.Encrypt(phone)), ("@pr", promo ? 1 : 0), ("@r", refill ? 1 : 0)));

        [Fact]
        public void Message_is_stored_encrypted_and_waits_while_no_provider_is_set()
        {
            var owner = T.Login("owner", "O1");
            owner.Ok("messages", Message("+94 77 123 4567", "Secret-medicine-note"));

            var list = owner.Get("messages").Body;
            Assert.Null((string)list["provider"]);
            Assert.Equal("0771234567", (string)list["messages"][0]["phone"]);
            Assert.Equal("Secret-medicine-note", (string)list["messages"][0]["body"]);
            Assert.Equal(0, Outbox.ProcessDue());
            Assert.Equal("queued", (string)First(owner)["status"]);
            Assert.False(InDatabaseFiles("0771234567"));
            Assert.False(InDatabaseFiles("Secret-medicine-note"));
            Assert.False(InAudit("0771234567"));
            Assert.False(InAudit("Secret-medicine"));
            Assert.Equal(1, T.Count("SELECT COUNT(*) FROM audit_log WHERE action='message_queued'"));
        }

        [Fact]
        public void Only_the_owner_uses_messages_and_bad_input_is_refused()
        {
            var cashier = T.Login("cashier", "C1");
            Assert.Equal(403, cashier.Get("messages").Status);
            Assert.Equal(403, cashier.Post("messages", Message()).Status);
            Assert.Equal(403, cashier.Get("reports/closing-message").Status);
            var owner = T.Login("owner", "O1");
            Assert.Equal(400, owner.Post("messages", Message("12ab")).Status);
            Assert.Equal(400, owner.Post("messages", Message(body: " ")).Status);
            Assert.Equal(400, owner.Post("messages", Message(body: new string('x', 1001))).Status);
            Assert.Equal(400, owner.Post("messages", Message(kind: "closing")).Status);
            Assert.Equal(400, owner.Post("messages", new { channel = "fax", phone = "0771234567", body = "x" }).Status);
            Assert.Equal(404, owner.Post("messages", new { customer_id = 999, body = "x" }).Status);
            Assert.Equal(404, owner.Post("messages/999/cancel").Status);
            Assert.Equal(0, T.Count("SELECT COUNT(*) FROM outbox_messages"));
        }

        [Fact]
        public void Fake_provider_sends_and_a_failure_is_retried_three_times_then_marked_failed()
        {
            var owner = T.Login("owner", "O1");
            var fake = new FakeProvider();
            Outbox.Provider = fake;
            owner.Ok("messages", Message());
            Assert.Equal(1, Outbox.ProcessDue());
            Assert.Equal(("sms", "0771234567", "Your order is ready"), fake.Sent.Single());
            Assert.Equal("sent", (string)First(owner)["status"]);
            Assert.NotNull((string)First(owner)["sent_at"]);
            Assert.Equal(0, Outbox.ProcessDue());           // not sent twice
            Assert.Equal("Test provider", (string)owner.Get("messages").Body["provider"]);

            fake.Fail = true;
            int id = (int)owner.Ok("messages", Message())["id"];
            var now = DateTime.UtcNow.AddSeconds(1);
            Outbox.ProcessDue(now);
            Assert.Equal("queued", (string)First(owner)["status"]);
            Assert.Equal(1, (int)First(owner)["attempts"]);
            Assert.DoesNotContain("0771234567", (string)First(owner)["last_error"]);
            Outbox.ProcessDue(now.AddMinutes(1));           // too soon: still one try
            Assert.Equal(1, (int)First(owner)["attempts"]);
            Outbox.ProcessDue(now.AddMinutes(6));
            Outbox.ProcessDue(now.AddHours(1));
            Outbox.ProcessDue(now.AddHours(2));
            Assert.Equal("failed", (string)First(owner)["status"]);
            Assert.Equal(3, (int)First(owner)["attempts"]);

            fake.Fail = false;
            owner.Ok($"messages/{id}/retry");
            Assert.Equal(1, Outbox.ProcessDue());
            Assert.Equal("sent", (string)First(owner)["status"]);
            Assert.Equal(409, owner.Post($"messages/{id}/retry").Status);
            Assert.Equal(409, owner.Post($"messages/{id}/cancel").Status);
        }

        [Fact]
        public void A_cancelled_message_is_never_sent_and_a_cut_off_send_is_left_to_the_owner()
        {
            var owner = T.Login("owner", "O1");
            int id = (int)owner.Ok("messages", Message())["id"];
            owner.Ok($"messages/{id}/cancel");
            var fake = new FakeProvider();
            Outbox.Provider = fake;
            Assert.Equal(0, Outbox.ProcessDue());
            Assert.Empty(fake.Sent);

            owner.Ok("messages", Message());
            T.Sql("UPDATE outbox_messages SET status='sending' WHERE status='queued'");
            Assert.Equal(0, Outbox.ProcessDue());           // it may have gone: never sent again by itself
            Assert.Empty(fake.Sent);
            Assert.Equal("failed", (string)First(owner)["status"]);
            Assert.Equal("interrupted, may have been sent", (string)First(owner)["last_error"]);
            owner.Ok($"messages/{(int)First(owner)["id"]}/retry");
            Assert.Equal(1, Outbox.ProcessDue());
        }

        [Fact]
        public void Promotions_and_refill_reminders_need_that_consent()
        {
            var owner = T.Login("owner", "O1");
            long none = Customer("0711111111"), promo = Customer("0722222222", promo: true), refill = Customer("0733333333", refill: true);
            object To(long customer, string kind) => new { customer_id = customer, kind, body = "Hello" };

            Assert.Equal(400, owner.Post("messages", To(none, "promotion")).Status);
            Assert.Equal(400, owner.Post("messages", To(promo, "refill")).Status);
            Assert.Equal(400, owner.Post("messages", To(refill, "promotion")).Status);
            Assert.Equal(400, owner.Post("messages", Message("0799999999", kind: "promotion")).Status);
            Assert.Equal(400, owner.Post("messages", Message("0711111111", kind: "refill")).Status);
            owner.Ok("messages", To(none, "message"));
            owner.Ok("messages", To(refill, "refill"));
            T.Sql("INSERT INTO settings(key,value) VALUES('sms_sender_id_promo','MadaraAds')");
            owner.Ok("messages", Message("072 222 2222", kind: "promotion"));
            Assert.Equal(promo, T.Count("SELECT customer_id FROM outbox_messages WHERE kind='promotion'"));

            // withdrawn before it went: not sent
            T.Sql($"UPDATE customers SET consent_promo=0 WHERE id={promo}");
            var fake = new FakeProvider();
            Outbox.Provider = fake;
            Outbox.ProcessDue();
            Assert.Equal(2, fake.Sent.Count);
            Assert.Equal(1, T.Count("SELECT COUNT(*) FROM outbox_messages WHERE kind='promotion' AND status='cancelled'"));
        }

        [Fact]
        public void Closing_the_last_shift_queues_the_day_summary_to_the_owner()
        {
            var owner = T.Login("owner", "O1");
            Assert.Equal(200, Put(owner, "settings/owner_phone", new { value = "077 000 1111" }).Status);
            Assert.Equal(400, Put(owner, "settings/owner_phone", new { value = "abc" }).Status);
            var x = T.Stock(qty: 20);
            var one = T.Till("C1");
            var two = T.Till("C2", "pharmacist");
            var first = Sell(one, x, 2);                        // 50.00 cash
            Sell(one, x, 1, method: "card");                    // 25.00 card
            var cancel = Sell(one, x, 1);                       // 25.00 cash, cancelled
            Return(one, first, x);                              // 25.00 returned
            owner.Ok($"bills/{cancel["id"]}/cancel", new { reason = "wrong", return_to_stock = true });

            int Shift(string user) => (int)T.Count($"SELECT s.id FROM shifts s JOIN users u ON u.id=s.opened_by WHERE u.username='{user}' AND s.closed_at IS NULL");
            owner.Ok($"shifts/{Shift("pharmacist")}/close", new { counted_cash_cents = 0 });
            Assert.Equal(0, T.Count("SELECT COUNT(*) FROM outbox_messages"));       // one shift is still open
            int shift = Shift("cashier");
            one.Ok($"shifts/{shift}/close", new { counted_cash_cents = 7000 });

            var message = First(owner);
            Assert.Equal("closing", (string)message["kind"]);
            Assert.Equal("0770001111", (string)message["phone"]);
            var summary = owner.Get("reports/closing-message").Body;
            Assert.Equal(3, (int)summary["bills"]);
            Assert.Equal(10000, (long)summary["sales_cents"]);
            Assert.Equal(5000, (long)summary["returns_cents"]);      // the return and the cancelled bill's credit note
            Assert.Equal(1, (int)summary["cancelled_bills"]);
            Assert.Equal(7500, (long)summary["expected_cash_cents"]);
            Assert.Equal(7000, (long)summary["counted_cash_cents"]);
            string body = (string)message["body"];
            Assert.Equal((string)summary["text"], body);
            Assert.Contains("Sales Rs 100.00 (3 bills)", body);
            Assert.Contains("card 25.00", body);
            Assert.Contains("Difference Rs -5.00", body);

            // the till reopened and closed again: the waiting message is brought up to date, not doubled
            var again = T.Till("C1");
            Sell(again, x, 1);
            again.Ok($"shifts/{Shift("cashier")}/close", new { counted_cash_cents = 2500 });
            Assert.Equal(1, T.Count("SELECT COUNT(*) FROM outbox_messages"));
            Assert.Contains("(4 bills)", (string)First(owner)["body"]);
            Assert.Equal(400, owner.Get("reports/closing-message?date=yesterday").Status);
        }

        [Fact]
        public void A_shift_closed_after_midnight_reports_all_its_sales_and_returns_for_the_day_it_opened()
        {
            var owner = T.Login("owner", "O1");
            Put(owner, "settings/owner_phone", new { value = "0770001111" });
            var x = T.Stock(qty: 20);
            var till = T.Till("C1");
            var before = Sell(till, x, 2);                       // 50.00, before midnight
            Sell(till, x, 1);                                    // 25.00, after it
            Return(till, before, x);                             // 25.00, after it
            string day = TestService.Date(-1);
            string At(string time) => $"strftime('%Y-%m-%dT%H:%M:%fZ','{day} {time}','utc')";
            T.Sql($"UPDATE shifts SET opened_at={At("20:00")}");
            T.Sql($"UPDATE bills SET paid_at={At("23:00")} WHERE id={before["id"]}");
            till.Ok($"shifts/{T.Count("SELECT id FROM shifts")}/close", new { counted_cash_cents = 7500 });

            var summary = owner.Get("reports/closing-message?date=" + day).Body;
            Assert.Equal(2, (int)summary["bills"]);
            Assert.Equal(7500, (long)summary["sales_cents"]);
            Assert.Equal(2500, (long)summary["returns_cents"]);
            Assert.Equal(7500, (long)summary["methods"][0]["value"]);
            Assert.Equal(7500, (long)summary["expected_cash_cents"]);
            Assert.Equal((string)summary["text"], (string)First(owner)["body"]);
            var today = owner.Get("reports/closing-message").Body;       // none of it is counted twice
            Assert.Equal(0, (int)today["bills"]);
            Assert.Equal(0, (long)today["returns_cents"]);
        }

        [Fact]
        public void Without_an_owner_number_the_shift_closes_and_nothing_is_queued()
        {
            var till = T.Till("C1");
            var owner = T.Login("owner", "O1");
            Assert.Equal(409, owner.Post("reports/closing-message/send").Status);
            till.Ok($"shifts/{T.Count("SELECT id FROM shifts")}/close", new { counted_cash_cents = 0 });
            Assert.Equal(0, T.Count("SELECT COUNT(*) FROM outbox_messages"));
            Put(owner, "settings/owner_phone", new { value = "0770001111" });
            owner.Ok("reports/closing-message/send");
            Assert.Equal(1, T.Count("SELECT COUNT(*) FROM outbox_messages WHERE kind='closing'"));
        }

        [Fact]
        public void A_version_10_database_upgrades_to_the_same_columns_as_a_new_one()
        {
            var tables = new[] { "outbox_messages", "attendance", "staff_commission", "sales_targets", "insurers", "insurance_claims" };
            string Shape() => T.Sql(c => string.Join("|", tables.Select(t => t + ":" + string.Join(",",
                c.Rows($"SELECT name, type, \"notnull\", pk FROM pragma_table_info('{t}')", r => $"{r.GetValue(0)} {r.GetValue(1)} {r.GetValue(2)} {r.GetValue(3)}")))));
            string fresh = Shape();
            foreach (var t in tables.Reverse()) T.Sql("DROP TABLE " + t);
            T.Sql("DELETE FROM settings WHERE key IN ('owner_phone','non_moving_days')");
            T.Sql("PRAGMA user_version = 10");
            T.Restart();
            Assert.Equal(TestService.LatestSchema, T.Count("PRAGMA user_version"));
            Assert.Equal(fresh, Shape());
            T.Sql("UPDATE settings SET value='30' WHERE key='non_moving_days'");
            long objects = T.Count("SELECT COUNT(*) FROM sqlite_master");
            T.Restart();                                            // runs again on an upgraded database
            Assert.Equal(objects, T.Count("SELECT COUNT(*) FROM sqlite_master"));
            Assert.Equal(30, T.Count("SELECT value FROM settings WHERE key='non_moving_days'"));
            Assert.Equal(fresh, Shape());
        }
    }
}
