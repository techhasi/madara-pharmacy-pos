using System.Data;
using System.Data.SQLite;

namespace Madara.Service
{
    /// <summary>
    /// user_version 11 (WP-A): customers with consent, the pay later and loyalty ledgers, and the customer on slips and
    /// bills. Runs at every start and changes nothing when the database already has it.
    /// </summary>
    internal static class Upgrade11
    {
        internal static void Apply(SQLiteConnection conn)
        {
            using (var tx = conn.BeginTransaction(IsolationLevel.Serializable))
            {
                void Column(string table, string name, string type)
                {
                    if (conn.Long("SELECT COUNT(*) FROM pragma_table_info(@t) WHERE name=@c", ("@t", table), ("@c", name)) == 0)
                        conn.Exec($"ALTER TABLE {table} ADD COLUMN {name} {type}");
                }
                Column("customers", "phone_hash", "TEXT");
                Column("customers", "dob_enc", "BLOB");
                Column("customers", "address_enc", "BLOB");
                Column("customers", "active", "INTEGER NOT NULL DEFAULT 1 CHECK (active IN (0,1))");
                Column("customers", "credit_allowed", "INTEGER NOT NULL DEFAULT 0 CHECK (credit_allowed IN (0,1))");
                Column("customers", "credit_limit_cents", "INTEGER NOT NULL DEFAULT 0 CHECK (credit_limit_cents >= 0)");
                Column("customers", "consent_history_at", "TEXT");
                Column("customers", "consent_refill_at", "TEXT");
                Column("customers", "consent_promo_at", "TEXT");
                Column("customers", "consent_by", "INTEGER REFERENCES users(id)");
                Column("customers", "anonymised_at", "TEXT");
                conn.Exec("CREATE INDEX IF NOT EXISTS idx_customers_phone_hash ON customers(phone_hash)");
                Column("slips", "customer_id", "INTEGER REFERENCES customers(id)");
                Column("bills", "customer_id", "INTEGER REFERENCES customers(id)");
                conn.Exec("CREATE INDEX IF NOT EXISTS idx_bills_customer ON bills(customer_id)");
                conn.Exec(@"CREATE TABLE IF NOT EXISTS customer_payments (
                    id INTEGER PRIMARY KEY, customer_id INTEGER NOT NULL REFERENCES customers(id),
                    amount_cents INTEGER NOT NULL CHECK (amount_cents > 0),
                    method TEXT NOT NULL CHECK (method IN ('cash','card','cheque','transfer')),
                    cheque_no TEXT, cheque_date TEXT, bank TEXT, reference TEXT,
                    card_last4 TEXT CHECK (card_last4 IS NULL OR length(card_last4) = 4), card_company TEXT,
                    shift_id INTEGER REFERENCES shifts(id), received_by INTEGER NOT NULL REFERENCES users(id),
                    paid_at TEXT NOT NULL DEFAULT (strftime('%Y-%m-%dT%H:%M:%fZ','now')),
                    request_id TEXT UNIQUE)");
                conn.Exec("CREATE INDEX IF NOT EXISTS idx_customer_payments_customer ON customer_payments(customer_id)");
                // what the customer owes is the sum of these rows: bills add to it, everything else takes off
                conn.Exec(@"CREATE TABLE IF NOT EXISTS customer_ledger (
                    id INTEGER PRIMARY KEY, customer_id INTEGER NOT NULL REFERENCES customers(id),
                    type TEXT NOT NULL CHECK (type IN ('bill','payment','cancel','return')),
                    amount_cents INTEGER NOT NULL,
                    bill_id INTEGER REFERENCES bills(id), payment_id INTEGER REFERENCES customer_payments(id),
                    credit_note_id INTEGER REFERENCES credit_notes(id), by_user_id INTEGER NOT NULL REFERENCES users(id),
                    at TEXT NOT NULL DEFAULT (strftime('%Y-%m-%dT%H:%M:%fZ','now')))");
                conn.Exec("CREATE INDEX IF NOT EXISTS idx_customer_ledger_customer ON customer_ledger(customer_id)");
                conn.Exec("CREATE INDEX IF NOT EXISTS idx_customer_ledger_credit_note ON customer_ledger(credit_note_id)");
                conn.Exec(@"CREATE TABLE IF NOT EXISTS loyalty_ledger (
                    id INTEGER PRIMARY KEY, customer_id INTEGER NOT NULL REFERENCES customers(id),
                    type TEXT NOT NULL CHECK (type IN ('earn','redeem','earn_reversal','redeem_reversal')),
                    points INTEGER NOT NULL,
                    bill_id INTEGER REFERENCES bills(id), credit_note_id INTEGER REFERENCES credit_notes(id),
                    by_user_id INTEGER NOT NULL REFERENCES users(id),
                    at TEXT NOT NULL DEFAULT (strftime('%Y-%m-%dT%H:%M:%fZ','now')))");
                conn.Exec("CREATE INDEX IF NOT EXISTS idx_loyalty_ledger_customer ON loyalty_ledger(customer_id)");
                conn.Exec("CREATE INDEX IF NOT EXISTS idx_loyalty_ledger_bill ON loyalty_ledger(bill_id)");
                foreach (var key in new[] { "loyalty_cents_per_point", "loyalty_point_value_cents", "receipt_show_customer" })
                    conn.Exec("INSERT OR IGNORE INTO settings(key,value,updated_by) VALUES(@k,'0',NULL)", ("@k", key));
                if (conn.Long("PRAGMA user_version") < 11) conn.Exec("PRAGMA user_version = 11");
                tx.Commit();
            }
        }
    }
}
