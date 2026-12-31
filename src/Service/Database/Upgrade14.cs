using System.Data;
using System.Data.SQLite;

namespace Madara.Service
{
    /// <summary>WP-D: stock count sessions and the phone pages setting. Safe to run on every start.</summary>
    internal static class Upgrade14
    {
        internal static void Apply(SQLiteConnection conn)
        {
            using (var tx = conn.BeginTransaction(IsolationLevel.Serializable))
            {
                conn.Exec(@"CREATE TABLE IF NOT EXISTS stock_counts (
                    id          INTEGER PRIMARY KEY,
                    name        TEXT    NOT NULL,
                    scope       TEXT    NOT NULL CHECK (scope IN ('all','rack','supplier')),
                    rack        TEXT,
                    supplier_id INTEGER REFERENCES suppliers(id),
                    status      TEXT    NOT NULL DEFAULT 'open' CHECK (status IN ('open','posted','cancelled')),
                    created_by  INTEGER NOT NULL REFERENCES users(id),
                    created_at  TEXT    NOT NULL DEFAULT (strftime('%Y-%m-%dT%H:%M:%fZ','now')),
                    closed_by   INTEGER REFERENCES users(id),
                    closed_at   TEXT)");
                conn.Exec(@"CREATE TABLE IF NOT EXISTS stock_count_lines (
                    id                 INTEGER PRIMARY KEY,
                    count_id           INTEGER NOT NULL REFERENCES stock_counts(id),
                    batch_id           INTEGER REFERENCES batches(id),   -- NULL: found on the shelf, not in the system
                    note               TEXT,
                    counted_qty        INTEGER NOT NULL CHECK (counted_qty >= 0),
                    expected_qty       INTEGER NOT NULL DEFAULT 0,       -- sellable units in the system when counted
                    held_qty           INTEGER NOT NULL DEFAULT 0,       -- held by unpaid slips when counted
                    last_adjustment_id INTEGER NOT NULL DEFAULT 0,       -- newest adjustment of the batch when counted
                    counted_by         INTEGER NOT NULL REFERENCES users(id),
                    counted_at         TEXT    NOT NULL DEFAULT (strftime('%Y-%m-%dT%H:%M:%fZ','now')),
                    applied_at         TEXT,
                    adjustment_id      INTEGER REFERENCES stock_adjustments(id),
                    UNIQUE (count_id, batch_id))");
                conn.Exec("INSERT OR IGNORE INTO settings(key,value,updated_by) VALUES('phone_access_enabled','0',NULL)");
                if (conn.Long("PRAGMA user_version") < 14) conn.Exec("PRAGMA user_version = 14");
                tx.Commit();
            }
        }
    }
}
