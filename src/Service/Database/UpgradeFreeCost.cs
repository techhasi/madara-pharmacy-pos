using System.Data;
using System.Data.SQLite;
using System.Text.RegularExpressions;

namespace Madara.Service
{
    /// <summary>
    /// Free units cost nothing (OQ-221): sales, returns, damaged stock and supplier returns record the free units and
    /// the cost. Runs at every start and changes nothing the second time, so it raises no user_version.
    /// </summary>
    internal static class UpgradeFreeCost
    {
        internal static void Apply(SQLiteConnection conn, string schema)
        {
            using (var tx = conn.BeginTransaction(IsolationLevel.Serializable))
            {
                bool Add(string table, string column, string type)
                {
                    if (conn.Long("SELECT COUNT(*) FROM pragma_table_info(@t) WHERE name=@c", ("@t", table), ("@c", column)) != 0) return false;
                    conn.Exec($"ALTER TABLE {table} ADD COLUMN {column} {type}");
                    return true;
                }

                const string number = "INTEGER NOT NULL DEFAULT 0";
                Add("batches", "damaged_free_qty", number + " CHECK (damaged_free_qty >= 0)");
                Add("bill_lines", "free_qty", number);
                Add("credit_note_lines", "free_qty", number);
                Add("supplier_return_lines", "free_qty", number);
                Add("stock_adjustments", "value_cents", "INTEGER");
                Add("stock_adjustments", "free_change", number);
                // lines already saved keep the cost the reports have shown for them
                foreach (var table in new[] { "bill_lines", "credit_note_lines" })
                    if (Add(table, "cost_cents", "INTEGER"))
                        conn.Exec($"UPDATE {table} SET cost_cents = qty * (SELECT cost_cents FROM batches WHERE batches.id={table}.batch_id)");

                // the triggers are the ones written in docs/schema.sql
                foreach (Match trigger in Regex.Matches(schema, @"CREATE TRIGGER IF NOT EXISTS trg_(bill_lines|credit_note_lines)\w*.*?END;",
                             RegexOptions.Singleline))
                    conn.Exec(trigger.Value);
                tx.Commit();
            }
        }
    }
}
