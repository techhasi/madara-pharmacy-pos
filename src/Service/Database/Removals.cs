using System.Data;
using System.Data.SQLite;

namespace Madara.Service
{
    /// <summary>
    /// The columns behind "remove a product or quotation" and "reverse a paid in / out". No user_version of its own: runs at
    /// every start and changes nothing the second time. Kept the same as docs/schema.sql.
    /// </summary>
    internal static class Removals
    {
        internal static void Apply(SQLiteConnection conn)
        {
            using (var tx = conn.BeginTransaction(IsolationLevel.Serializable))
            {
                void Column(string table, string name, string type)
                {
                    if (conn.Long($"SELECT COUNT(*) FROM pragma_table_info('{table}') WHERE name='{name}'") == 0)
                        conn.Exec($"ALTER TABLE {table} ADD COLUMN {name} {type}");
                }
                Column("quotations", "removed_at", "TEXT");
                Column("quotations", "removed_by", "INTEGER REFERENCES users(id)");
                // set only by the Remove button; a product merely unticked "Active" has none and stays off
                Column("items", "removed_at", "TEXT");
                Column("cash_movements", "reverses_id", "INTEGER REFERENCES cash_movements(id)");
                // one reversal for one entry, whatever happens at the counters
                conn.Exec("CREATE UNIQUE INDEX IF NOT EXISTS idx_cash_movements_reverses ON cash_movements(reverses_id) WHERE reverses_id IS NOT NULL");
                tx.Commit();
            }
        }
    }
}
