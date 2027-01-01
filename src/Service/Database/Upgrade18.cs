using System.Data;
using System.Data.SQLite;

namespace Madara.Service
{
    /// <summary>
    /// Indexes for a database holding years of sales (user_version 18, docs/qa/performance.md). Runs at every start
    /// and changes nothing the second time. Any earlier upgrade must be applied before this one.
    /// </summary>
    internal static class Upgrade18
    {
        internal static void Apply(SQLiteConnection conn)
        {
            using (var tx = conn.BeginTransaction(IsolationLevel.Serializable))
            {
                // QP-2: per-item sales read bill_id from the index instead of fetching each of the item's lines
                conn.Exec("CREATE INDEX IF NOT EXISTS idx_bill_lines_item_bill ON bill_lines(item_id, bill_id)");
                // QP-4: released reservations are kept for ever; only the open ones matter when stock is shown
                conn.Exec("CREATE INDEX IF NOT EXISTS idx_stock_reservations_open ON stock_reservations(batch_id) WHERE released_at IS NULL");
                // QP-6: a slip number typed at the cashier is matched without regard to case, which the UNIQUE index cannot do
                conn.Exec("CREATE INDEX IF NOT EXISTS idx_slips_no_nocase ON slips(slip_no COLLATE NOCASE)");
                if (conn.Long("PRAGMA user_version") < 18) conn.Exec("PRAGMA user_version = 18");
                tx.Commit();
            }
        }

        /// <summary>
        /// QP-3: without row counts SQLite reads three years of bill lines to find the last 90 days of sales. The
        /// sample limit keeps this short on a large database. A failure only leaves the old figures in place.
        /// </summary>
        internal static void RefreshStatistics(SQLiteConnection conn)
        {
            try
            {
                conn.Exec("PRAGMA analysis_limit=1000");
                conn.Exec("ANALYZE");
            }
            catch (SQLiteException ex) { Logger.Warn("statistics not refreshed: " + ex.Message); }
        }
    }
}
