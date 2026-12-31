using System;
using System.Data.SQLite;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;

namespace Madara.Service.Messaging
{
    /// <summary>
    /// Sends one SMS or WhatsApp message. No real provider exists yet (OQ-120); one is plugged in by setting
    /// <see cref="Outbox.Provider"/>. Throw when the message was not accepted.
    /// </summary>
    public interface IMessageProvider
    {
        string Name { get; }
        void Send(string channel, string phone, string body);
    }

    /// <summary>The queue of messages. Without a provider they stay queued.</summary>
    public static class Outbox
    {
        public const int MaxAttempts = 3;

        public static IMessageProvider Provider;

        private static readonly object Gate = new object();

        /// <summary>A failed send waits this long times the number of tries so far.</summary>
        private static readonly TimeSpan RetryDelay = TimeSpan.FromMinutes(5);

        private static string Iso(DateTime utc) => utc.ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture);

        /// <summary>Sends what is due and returns how many were sent. Does nothing while no provider is set.</summary>
        public static int ProcessDue(DateTime? nowUtc = null)
        {
            var provider = Provider;
            if (provider == null) return 0;
            if (!Monitor.TryEnter(Gate)) return 0;      // the last run is still talking to the provider
            try
            {
                string now = Iso(nowUtc ?? DateTime.UtcNow);
                int sent = 0;
                using (var conn = Db.Open())
                {
                    // no send is running, so anything still marked as sending was cut off by a restart
                    conn.Exec(@"UPDATE outbox_messages SET attempts=attempts+1, last_error='interrupted',
                                  status=CASE WHEN attempts+1 >= @max THEN 'failed' ELSE 'queued' END WHERE status='sending'", ("@max", MaxAttempts));
                    var due = conn.Rows(@"SELECT id FROM outbox_messages WHERE status='queued'
                                            AND (next_attempt_at IS NULL OR next_attempt_at<=@now) ORDER BY id LIMIT 50",
                        r => r.Int(0), ("@now", now));
                    foreach (int id in due)
                        if (SendOne(conn, provider, id, nowUtc ?? DateTime.UtcNow)) sent++;
                }
                return sent;
            }
            finally { Monitor.Exit(Gate); }
        }

        private static bool SendOne(SQLiteConnection conn, IMessageProvider provider, int id, DateTime nowUtc)
        {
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
            try
            {
                provider.Send(m.Channel, Crypto.Decrypt(m.Phone), Crypto.Decrypt(m.Body));
            }
            catch (Exception ex)
            {
                int attempts = m.Attempts + 1;
                // a provider may quote the number back; it must not be stored in clear
                string error = Regex.Replace(ex.Message ?? "send failed", @"\+?\d[\d \-]{4,}\d", "#");
                if (error.Length > 200) error = error.Substring(0, 200);
                bool last = attempts >= MaxAttempts;
                Finish(conn, id, last ? "failed" : "queued", attempts, error,
                    last ? null : Iso(nowUtc + TimeSpan.FromTicks(RetryDelay.Ticks * attempts)), last ? "message_failed" : null);
                return false;
            }
            Finish(conn, id, "sent", m.Attempts + 1, null, null, "message_sent");
            return true;
        }

        private static void Finish(SQLiteConnection conn, int id, string status, int attempts, string error, string next, string audit)
            => Db.WithImmediate(conn, () =>
            {
                conn.Exec(@"UPDATE outbox_messages SET status=@s, attempts=@a, last_error=@e, next_attempt_at=@n,
                              sent_at=CASE WHEN @s='sent' THEN strftime('%Y-%m-%dT%H:%M:%fZ','now') END WHERE id=@id",
                    ("@s", status), ("@a", attempts), ("@e", error), ("@n", next), ("@id", id));
                if (audit != null) Audit.Write(conn, null, audit, "message", id, after: new { status, attempts });
            });
    }
}
