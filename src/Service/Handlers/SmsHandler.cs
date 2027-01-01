using System;
using System.Data.SQLite;
using System.Text.RegularExpressions;
using Madara.Service.Messaging;
using Madara.Shared;

namespace Madara.Service.Handlers
{
    /// <summary>
    /// The owner's SMS (Bloomwire) settings (OQ-120). They are kept in the settings table under "sms_", which the
    /// general settings endpoints neither list nor change. The API token is stored encrypted and never sent back.
    /// </summary>
    public static class SmsHandler
    {
        internal const string KeyPrefix = "sms_";
        private const string TestBody = "This is a test SMS from Madara Pharmacy POS.";

        private sealed class Config
        {
            public bool Enabled;
            public string Sender, PromoSender, Token, Problem;
            public int Held;
            public bool Ready => Enabled && Sender != "" && Token != null;
        }

        private static Config Load(SQLiteConnection conn)
        {
            var c = new Config
            {
                Enabled = Db.GetSetting(conn, "sms_enabled") == "1",
                Sender = Db.GetSetting(conn, "sms_sender_id"),
                PromoSender = Db.GetSetting(conn, "sms_sender_id_promo"),
                Problem = Db.GetSetting(conn, "sms_problem"),
                Held = (int)conn.Long("SELECT COUNT(*) FROM outbox_messages WHERE status='queued' AND next_attempt_at=@h", ("@h", Outbox.Held))
            };
            string stored = Db.GetSetting(conn, "sms_token");
            if (stored != "")
            {
                try { c.Token = Crypto.Decrypt(Convert.FromBase64String(stored)); }
                catch (Exception ex) { Logger.Error("SMS token cannot be read; save it again in Settings: " + ex.GetType().Name); }
            }
            return c;
        }

        /// <summary>Sets or clears the outbox's provider to match the saved settings.</summary>
        internal static void ApplyProvider(SQLiteConnection conn)
        {
            var c = Load(conn);
            if (c.Ready) Outbox.Provider = new BloomwireSms(c.Token, c.Sender, c.PromoSender) { Problem = c.Problem };
            else if (Outbox.Provider is BloomwireSms) Outbox.Provider = null;
        }

        private static SmsSettingsDto Dto(Config c) => new SmsSettingsDto
        {
            Enabled = c.Enabled, SenderId = c.Sender, PromoSenderId = c.PromoSender, TokenSet = c.Token != null,
            Problem = c.Problem == "" ? null : c.Problem, HeldCount = c.Held
        };

        /// <summary>Why the account was refused; blank once the owner has saved or a test has succeeded.</summary>
        internal static void SaveProblem(SQLiteConnection conn, string problem, int? userId = null)
            => Save(conn, "sms_problem", problem, userId);

        // ── GET /api/v1/sms ──────────────────────────────────────────────────
        public static object Get(RequestContext rc)
        {
            rc.Auth("owner");
            using (var conn = Db.Open()) return Dto(Load(conn));
        }

        // ── PUT /api/v1/sms ──────────────────────────────────────────────────
        public static object Put(RequestContext rc)
        {
            var info = rc.Auth("owner");
            var req = rc.Required<SmsSettingsRequest>();
            string sender = (req.SenderId ?? "").Trim(), promo = (req.PromoSenderId ?? "").Trim(), token = (req.Token ?? "").Trim();
            if (!IsSenderId(sender) || !IsSenderId(promo))
                throw new HttpException(400, "a sender ID is up to 11 letters or numbers, with no spaces");
            // printable, no spaces: anything else cannot go into a request header
            if (token != "" && !Regex.IsMatch(token, @"^[!-~]{1,500}\z"))
                throw new HttpException(400, "the API token has spaces or characters a token cannot have");

            using (var conn = Db.Open())
            {
                Config after = null;
                Db.WithImmediate(conn, () =>
                {
                    var before = Load(conn);
                    if (req.Enabled && (sender == "" || token == "" && before.Token == null))
                        throw new HttpException(400, "enter the sender ID and the API token before switching SMS on");
                    // what piled up before SMS was first switched on is not sent without the owner's word
                    if (req.Enabled && Db.GetSetting(conn, "sms_switched_on") == "")
                    {
                        Outbox.HoldWaiting(conn);
                        Save(conn, "sms_switched_on", "1", info.UserId);
                    }
                    SaveProblem(conn, "", info.UserId);
                    Save(conn, "sms_enabled", req.Enabled ? "1" : "0", info.UserId);
                    Save(conn, "sms_sender_id", sender, info.UserId);
                    Save(conn, "sms_sender_id_promo", promo, info.UserId);
                    if (token != "") Save(conn, "sms_token", Convert.ToBase64String(Crypto.Encrypt(token)), info.UserId);
                    after = Load(conn);
                    Audit.Write(conn, info.UserId, "sms_settings_put", "settings",
                        before: new { enabled = before.Enabled, sender_id = before.Sender, promo_sender_id = before.PromoSender },
                        after: new { enabled = after.Enabled, sender_id = after.Sender, promo_sender_id = after.PromoSender, token_changed = token != "" });
                });
                // a new provider each time, so a refused account is tried again once the owner has saved
                ApplyProvider(conn);
                return Dto(after);
            }
        }

        private static bool IsSenderId(string id) => Regex.IsMatch(id, @"^[A-Za-z0-9]{0,11}\z");

        private static void Save(SQLiteConnection conn, string key, string value, int? userId)
            => conn.Exec(@"INSERT OR REPLACE INTO settings(key,value,updated_at,updated_by) VALUES(@k,@v,datetime('now'),@u)",
                ("@k", key), ("@v", value), ("@u", userId));

        // ── POST /api/v1/sms/held/send and /discard ──────────────────────────
        public static object SendHeld(RequestContext rc)
            => Held(rc, "UPDATE outbox_messages SET next_attempt_at=NULL", "sms_held_send");

        public static object DiscardHeld(RequestContext rc)
            => Held(rc, "UPDATE outbox_messages SET status='cancelled', next_attempt_at=NULL, last_error='not sent: too old, owner''s choice'",
                "sms_held_discard");

        private static object Held(RequestContext rc, string update, string action)
        {
            var info = rc.Auth("owner");
            using (var conn = Db.Open())
            {
                Db.WithImmediate(conn, () =>
                {
                    int count = conn.Exec(update + " WHERE status='queued' AND next_attempt_at=@h", ("@h", Outbox.Held));
                    Audit.Write(conn, info.UserId, action, "message", after: new { count });
                });
                return Dto(Load(conn));
            }
        }

        // ── POST /api/v1/sms/test ────────────────────────────────────────────
        public static object TestConnection(RequestContext rc)
        {
            var info = rc.Auth("owner");
            using (var conn = Db.Open())
            {
                var c = Load(conn);
                if (c.Token == null) throw new HttpException(409, "save the API token first");
                string balance = null;
                Call(conn, info.UserId, "sms_test_connection", () => balance = new BloomwireSms(c.Token, c.Sender, c.PromoSender).Balance());
                SaveProblem(conn, "", info.UserId);
                ApplyProvider(conn);        // the account answers, so messages stopped by a refusal can go again
                return new SmsTestResult { Message = balance == null ? "Connected. The reply gave no balance." : "Connected. Balance: " + balance };
            }
        }

        // ── POST /api/v1/sms/test-send ───────────────────────────────────────
        public static object TestSend(RequestContext rc)
        {
            var info = rc.Auth("owner");
            string phone = rc.Required<SmsTestSendRequest>().Phone;
            if (BloomwireSms.Msisdn(phone) == null) throw new HttpException(400, "enter a Sri Lankan mobile number, such as 0771234567");
            using (var conn = Db.Open())
            {
                var c = Load(conn);
                if (c.Token == null || c.Sender == "") throw new HttpException(409, "save the sender ID and the API token first");
                Call(conn, info.UserId, "sms_test_send", () => new BloomwireSms(c.Token, c.Sender, c.PromoSender).Send("sms", "message", phone, TestBody));
                return new SmsTestResult { Message = "Bloomwire accepted the test message. Check the phone." };
            }
        }

        /// <summary>One call made while the owner waits, audited without the token or the number.</summary>
        private static void Call(SQLiteConnection conn, int userId, string action, Action call)
        {
            string error = null;
            try { call(); }
            catch (Exception ex) when (ex is MessageRejectedException || ex is ProviderRefusedException || ex is InvalidOperationException)
            {
                string said = ex.Data["said"] as string;
                error = string.IsNullOrEmpty(said) ? ex.Message : ex.Message + ": " + said;
            }
            Audit.Write(conn, userId, action, "settings", after: new { ok = error == null });
            if (error != null) throw new HttpException(502, error, "sms_failed");
        }
    }
}
