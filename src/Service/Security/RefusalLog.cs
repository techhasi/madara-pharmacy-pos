using System;
using System.Collections.Generic;
using System.Data.SQLite;

namespace Madara.Service
{
    /// <summary>
    /// How many refused requests may each add a row to the append-only audit log. In one minute the first 10 from an
    /// address are written one by one, 100 from all addresses together. The rest are only counted, and when the minute
    /// is over each address gets one row saying how many of its requests were left out, so a flood can be traced.
    /// A 403 to a signed-in user does not come here: it is always written. Counted by address, not by station name,
    /// which a sender can make up.
    /// </summary>
    internal static class RefusalLog
    {
        private const int PerAddress = 10, Overall = 100, Addresses = 100;
        private sealed class Count { public int Written, Suppressed; }
        private static readonly Dictionary<string, Count> Counts = new Dictionary<string, Count>();
        // counted in minutes now over, not yet written
        private static readonly Dictionary<string, int> Due = new Dictionary<string, int>();
        private static long _minute;
        private static int _all;   // rows allowed this minute; what is left out does not use up another address's share

        /// <summary>Called when the service starts: the counts are of one run.</summary>
        public static void Reset()
        {
            lock (Counts) { Counts.Clear(); Due.Clear(); _all = 0; }
        }

        /// <summary>True: write a row for this request. False: it is counted for the summary.</summary>
        public static bool Next(string from)
        {
            from = from ?? "";
            lock (Counts)
            {
                Turn(false);
                // past so many addresses in one minute the rest are counted together
                if (!Counts.ContainsKey(from) && Counts.Count >= Addresses) from = "other addresses";
                if (!Counts.TryGetValue(from, out var c)) Counts[from] = c = new Count();
                if (c.Written < PerAddress && _all < Overall) { c.Written++; _all++; return true; }
                c.Suppressed++;
                return false;
            }
        }

        /// <summary>Writes the summary rows that are due.</summary>
        /// <param name="now">The service is stopping: do not wait for the minute to end.</param>
        public static void Flush(SQLiteConnection conn, bool now = false)
        {
            List<KeyValuePair<string, int>> rows;
            lock (Counts)
            {
                Turn(now);
                if (Due.Count == 0) return;
                rows = new List<KeyValuePair<string, int>>(Due);
                Due.Clear();
            }
            foreach (var row in rows)
                Audit.Write(conn, null, "auth_suppressed", "auth", after: new
                {
                    note = $"{row.Value} refused requests from IP {row.Key} suppressed",
                    from = row.Key,
                    suppressed = row.Value
                }, station: row.Key);
        }

        private static void Turn(bool now)
        {
            long minute = DateTime.UtcNow.Ticks / TimeSpan.TicksPerMinute;
            if (!now && minute == _minute) return;
            foreach (var c in Counts)
                if (c.Value.Suppressed > 0)
                {
                    Due.TryGetValue(c.Key, out int before);
                    if (before > 0 || Due.Count < Addresses) Due[c.Key] = before + c.Value.Suppressed;
                }
            Counts.Clear();
            _all = 0;
            _minute = minute;
        }
    }
}
