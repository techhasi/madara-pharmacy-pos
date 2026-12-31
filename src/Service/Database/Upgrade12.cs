using System.Data;
using System.Data.SQLite;

namespace Madara.Service
{
    /// <summary>WP-B (v12): purchase orders, their link from goods received and the reason of a price change.</summary>
    internal static class Upgrade12
    {
        internal static void Apply(SQLiteConnection conn)
        {
            using (var tx = conn.BeginTransaction(IsolationLevel.Serializable))
            {
                conn.Exec(@"CREATE TABLE IF NOT EXISTS purchase_orders (
                    id          INTEGER PRIMARY KEY,
                    supplier_id INTEGER NOT NULL REFERENCES suppliers(id),
                    status      TEXT    NOT NULL DEFAULT 'draft'
                                CHECK (status IN ('draft','sent','part_received','received','cancelled','closed')),
                    note        TEXT,
                    created_by  INTEGER NOT NULL REFERENCES users(id),
                    created_at  TEXT    NOT NULL DEFAULT (strftime('%Y-%m-%dT%H:%M:%fZ','now')),
                    sent_at     TEXT,
                    closed_at   TEXT)");
                conn.Exec(@"CREATE TABLE IF NOT EXISTS purchase_order_lines (
                    id              INTEGER PRIMARY KEY,
                    po_id           INTEGER NOT NULL REFERENCES purchase_orders(id),
                    item_id         INTEGER NOT NULL REFERENCES items(id),
                    qty             INTEGER NOT NULL CHECK (qty > 0),
                    pack_size       INTEGER NOT NULL DEFAULT 1 CHECK (pack_size > 0),
                    unit_cost_cents INTEGER NOT NULL DEFAULT 0 CHECK (unit_cost_cents >= 0),
                    received_qty    INTEGER NOT NULL DEFAULT 0 CHECK (received_qty >= 0),
                    UNIQUE (po_id, item_id))");
                conn.Exec("CREATE INDEX IF NOT EXISTS idx_purchase_orders_supplier ON purchase_orders(supplier_id, status)");
                conn.Exec("CREATE INDEX IF NOT EXISTS idx_purchase_order_lines_item ON purchase_order_lines(item_id)");

                void Column(string table, string name, string type)
                {
                    if (conn.Long($"SELECT COUNT(*) FROM pragma_table_info('{table}') WHERE name='{name}'") == 0)
                        conn.Exec($"ALTER TABLE {table} ADD COLUMN {name} {type}");
                }
                Column("grns", "purchase_order_id", "INTEGER REFERENCES purchase_orders(id)");
                Column("item_prices", "change_reason", "TEXT");

                conn.Exec("INSERT OR IGNORE INTO settings(key,value,updated_by) VALUES('reorder_sales_days','30',NULL)");
                conn.Exec("INSERT OR IGNORE INTO settings(key,value,updated_by) VALUES('reorder_cover_days','14',NULL)");

                if (conn.Long("PRAGMA user_version") < 12) conn.Exec("PRAGMA user_version = 12");
                tx.Commit();
            }
        }
    }
}
