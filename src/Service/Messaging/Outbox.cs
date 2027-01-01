using System;
using System.Data.SQLite;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;

namespace Madara.Service.Messaging
{
    /// <summary>
    /// Sends one SMS or WhatsApp message; <see cref="BloomwireSms"/> is the real one (OQ-120), plugged in by setting
    /// <see cref="Outbox.Provider"/>. The kind is the outbox's: "promotion" is promotional, the others transactional.
    /// Returns the provider's message id, or null. Throw when the message was not accepted:
    /// <see cref="MessageRejectedException"/> when trying again is no use, <see cref="ProviderRefusedException"/>
    /// when nothing at all can be sent, anything else to try again.
    /// </summary>
    public interface IMessageProvider
    {
        string Name { get; }
        /// <summary>True while nothing can be sent; messages wait and the provider is not called.</summary>
        bool Blocked { get; }
        string Send(string channel, string kind, string phone, string body);
    }

    /// <summary>The queue of messages. Without a working provider they stay queued.</summary>
    public static class Outbox
    {
        public const int MaxAttempts = 3;

        public static IMessageProvider Provider;

        /// <summary>
        /// In next_attempt_at of a queued message: it waits until the owner says whether to send it, as it was written
        /// before SMS was first switched on or before a restore.
        /// </summary>
        internal const string Held = "held";

        internal static void HoldWaiting(SQLiteConnection conn)
            => conn.Exec("UPDATE outbox_messages SET next_attempt_at=@h WHERE status='queued'", ("@h", Held));

        private static readonly object Gate = new object();

        /// <summary>A failed send waits this long times the number of tries so far.</summary>
        private static readonly TimeSpan RetryDelay = TimeSpan.FromMinutes(5);

        private static string Iso(DateTime utc) => utc.ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture);

        /// <summary>
        /// A message still marked as sending while nothing is being sent was cut off (power cut, service stop, the result
        /// not saved). It may have gone, so only the owner may send it again.
        /// </summary>
        internal static void FailInterrupted()
        {
            if (!Monitor.TryEnter(Gate)) return;
            try { using (var conn = Db.Open()) FailInterrupted(conn); }
            finally { Monitor.Exit(Gate); }
        }

        private static void FailInterrupted(SQLiteConnection conn)
        {
            if (conn.Long("SELECT COUNT(*) FROM outbox_messages WHERE status='sending'") == 0) return;
            Db.WithImmediate(conn, () =>
            {
                foreach (int id in conn.Rows("SELECT id FROM outbox_messages WHERE status='sending'", r => r.Int(0)))
                {
                    conn.Exec(@"UPDATE outbox_messages SET status='failed', attempts=attempts+1, next_attempt_at=NULL,
                                  last_error='interrupted, may have been sent' WHERE id=@id", ("@id", id));
                    Audit.Write(conn, null, "message_failed", "message", id, after: new { status = "failed", reason = "interrupted" });
                }
            });
        }

        /// <summary>Sends what is due and returns how many were sent. Sends nothing while no provider is set.</summary>
        public static int ProcessDue(DateTime? nowUtc = null)
        {
            if (!Monitor.TryEnter(Gate)) return 0;      // the last run is still talking to the provider
            try
            {
                string now = Iso(nowUtc ?? DateTime.UtcNow);
                int sent = 0;
                using (var conn = Db.Open())
                {
                    FailInterrupted(conn);
                    var provider = Provider;
                    if (provider == null || provider.Blocked) return 0;
                    // offers wait while there is no sender ID for them
                    bool offers = !(provider is BloomwireSms sms) || sms.SendsOffers;
                    var due = conn.Rows(@"SELECT id FROM outbox_messages WHERE status='queued'
                                            AND (next_attempt_at IS NULL OR next_attempt_at<=@now)
                                            AND (@offers=1 OR kind<>'promotion' OR channel<>'sms') ORDER BY id LIMIT 50",
                        r => r.Int(0), ("@now", now), ("@offers", offers ? 1 : 0));
                    foreach (int id in due)
                    {
                        if (SendOne(conn, provider, id, nowUtc ?? DateTime.UtcNow, out bool stop)) sent++;
                        if (stop) break;
                    }
                }
                return sent;
            }
            finally { Monitor.Exit(Gate); }
        }

        private static bool SendOne(SQLiteConnection conn, IMessageProvider provider, int id, DateTime nowUtc, out bool stop)
        {
            stop = false;
            bool claimed = false;
            Db.WithImmediate(conn, () =>
                claimed = conn.Exec("UPDATE outbox_messages SET status='sending' WHERE id=@id AND status='queued'", ("@id", id)) == 1);
            if (!claimed) return false;                 // cancelled meanwhile

            var m = conn.Rows("SELECT channel, kind, customer_id, phone_enc, body_enc, attempts FROM outbox_messages WHERE id=@id",
                r => new
                {
                    Channel = r.Str(0), Kind = r.Str(1), Customer = r.IsDBNull(2) ? (int?)null : r.Int(2),
                    Phone = (byte[])r.GetValue(3), Body = (byte[])r.GetValue(4), Attempts = r.Int(5)
                }, ("@id", id)).First();

            // consent may have been withdrawn since the message was written
            if (m.Customer != null && !Handlers.MessageHandler.Consents(conn, m.Customer.Value, m.Kind))
            {
                Finish(conn, id, "cancelled", m.Attempts, "the customer no longer agrees to this", null, "message_cancelled");
                return false;
            }
            string providerId;
            try
            {
                providerId = provider.Send(m.Channel, m.Kind, Crypto.Decrypt(m.Phone), Crypto.Decrypt(m.Body));
            }
            catch (ProviderRefusedException ex)
            {
                // not this message's fault, so it does not use up a try
                Finish(conn, id, "queued", m.Attempts, ex.Message, null, "message_provider_refused");
                if (provider is BloomwireSms && Provider == provider) Handlers.SmsHandler.SaveProblem(conn, ex.Message);
                stop = true;
                return false;
            }
            catch (ProviderBusyException ex)
            {
                // the rest of the batch would be told the same; the next run tries again
                Finish(conn, id, "queued", m.Attempts, ex.Message, null, null);
                stop = true;
                return false;
            }
            catch (Exception ex)
            {
                int attempts = m.Attempts + 1;
                // a provider may quote the number back; it must not be stored in clear
                string error = Regex.Replace(ex.Message ?? "send failed", @"\+?\d[\d \-]{4,}\d", "#");
                if (error.Length > 200) error = error.Substring(0, 200);
                bool last = ex is MessageRejectedException || attempts >= MaxAttempts;
                Finish(conn, id, last ? "failed" : "queued", attempts, error,
                    last ? null : Iso(nowUtc + TimeSpan.FromTicks(RetryDelay.Ticks * attempts)), last ? "message_failed" : null);
                return false;
            }
            Finish(conn, id, "sent", m.Attempts + 1, null, null, "message_sent", providerId);
            return true;
        }

        private static void Finish(SQLiteConnection conn, int id, string status, int attempts, string error, string next, string audit,
            string providerId = null)
            => Db.WithImmediate(conn, () =>
            {
                conn.Exec(@"UPDATE outbox_messages SET status=@s, attempts=@a, last_error=@e, next_attempt_at=@n,
                              sent_at=CASE WHEN @s='sent' THEN strftime('%Y-%m-%dT%H:%M:%fZ','now') END WHERE id=@id",
                    ("@s", status), ("@a", attempts), ("@e", error), ("@n", next), ("@id", id));
                if (audit != null) Audit.Write(conn, null, audit, "message", id, after: new { status, attempts, provider_message_id = providerId });
            });
    }
}
