using System.Data;
using System.Data.SQLite;

namespace Madara.Service
{
    /// <summary>
    /// The columns behind supplier bills paid in cash from the drawer (owner, 2027-01-02). No user_version of its own:
    /// runs at every start and changes nothing the second time. Kept the same as docs/schema.sql.
    /// </summary>
    internal static class CashierBills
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
                Column("grns", "pay_at_cashier", "INTEGER NOT NULL DEFAULT 0");
                // set only when a cashier paid from the drawer: that shift is expected to hold that much less
                Column("supplier_payments", "shift_id", "INTEGER REFERENCES shifts(id)");
                conn.Exec("CREATE INDEX IF NOT EXISTS idx_supplier_payments_shift ON supplier_payments(shift_id) WHERE shift_id IS NOT NULL");
                conn.Exec("CREATE INDEX IF NOT EXISTS idx_grns_pay_at_cashier ON grns(supplier_id) WHERE pay_at_cashier=1");
                tx.Commit();
            }
        }
    }
}
