using System.Data;
using System.Data.SQLite;
using Madara.Service.Handlers;

namespace Madara.Service
{
    /// <summary>
    /// Removing records (user_version 17): bank accounts can be taken off the list, money entered by mistake is reversed
    /// by a record of its own, and a prescription can be erased. Runs at every start and changes nothing the second time.
    /// </summary>
    internal static class Upgrade17
    {
        /// <summary>
        /// Cheques marked bounced before "Not paid" (OQ-151) get the balance effect now. One that already has its
        /// reversal record is left out, so this runs once for each.
        /// </summary>
        private static void TakeBackBounced(SQLiteConnection conn)
        {
            var rows = conn.Rows(@"SELECT id, COALESCE(closed_by, created_by) FROM cheques c WHERE status='bounced' AND source_type<>'manual'
                    AND NOT EXISTS(SELECT 1 FROM reversals v WHERE v.kind=CASE c.source_type WHEN 'bill_payment' THEN 'cheque' ELSE c.source_type END
                                   AND v.source_id=CASE c.source_type WHEN 'bill_payment' THEN c.id ELSE c.source_id END)",
                r => new { Id = r.Num(0), User = r.Int(1) });
            foreach (var c in rows) ReversalHandler.NotPaid(conn, c.User, c.Id, "marked bounced before");
        }

        internal static void Apply(SQLiteConnection conn)
        {
            using (var tx = conn.BeginTransaction(IsolationLevel.Serializable))
            {
                void Column(string table, string column, string type)
                {
                    if (conn.Long("SELECT COUNT(*) FROM pragma_table_info(@t) WHERE name=@c", ("@t", table), ("@c", column)) == 0)
                        conn.Exec($"ALTER TABLE {table} ADD COLUMN {column} {type}");
                }
                Column("bank_accounts", "active", "INTEGER NOT NULL DEFAULT 1 CHECK (active IN (0,1))");
                Column("prescriptions", "deleted_at", "TEXT");
                Column("prescriptions", "deleted_by", "INTEGER REFERENCES users(id)");
                // the same table as docs/schema.sql
                conn.Exec(@"CREATE TABLE IF NOT EXISTS reversals (
                    id          INTEGER PRIMARY KEY,
                    kind        TEXT    NOT NULL CHECK (kind IN ('supplier_payment','customer_payment','bank_deposit','cheque')),
                    source_id   INTEGER NOT NULL,
                    reason      TEXT    NOT NULL,
                    reversed_by INTEGER NOT NULL REFERENCES users(id),
                    reversed_at TEXT    NOT NULL DEFAULT (strftime('%Y-%m-%dT%H:%M:%fZ','now')),
                    UNIQUE (kind, source_id))");
                TakeBackBounced(conn);
                if (conn.Long("PRAGMA user_version") < 17) conn.Exec("PRAGMA user_version = 17");
                tx.Commit();
            }
        }
    }
}
