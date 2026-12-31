using System.Data;
using System.Data.SQLite;

namespace Madara.Service
{
    /// <summary>
    /// v13 (WP-C): cheque register, bank accounts and deposits. Runs at every start and only adds what is missing,
    /// so the packages' upgrades may be merged in any order.
    /// </summary>
    internal static class Upgrade13
    {
        internal static void Apply(SQLiteConnection conn)
        {
            using (var tx = conn.BeginTransaction(IsolationLevel.Serializable))
            {
                conn.Exec(@"CREATE TABLE IF NOT EXISTS bank_accounts (
                    id INTEGER PRIMARY KEY, bank TEXT NOT NULL, branch TEXT, account_name TEXT NOT NULL, account_no TEXT NOT NULL,
                    created_by INTEGER NOT NULL REFERENCES users(id),
                    created_at TEXT NOT NULL DEFAULT (strftime('%Y-%m-%dT%H:%M:%fZ','now')),
                    UNIQUE (bank, account_no))");
                conn.Exec(@"CREATE TABLE IF NOT EXISTS bank_deposits (
                    id INTEGER PRIMARY KEY, account_id INTEGER NOT NULL REFERENCES bank_accounts(id), deposit_date TEXT NOT NULL,
                    method TEXT NOT NULL CHECK (method IN ('cash','cheque')), amount_cents INTEGER NOT NULL CHECK (amount_cents > 0),
                    slip_no TEXT, note TEXT, created_by INTEGER NOT NULL REFERENCES users(id),
                    created_at TEXT NOT NULL DEFAULT (strftime('%Y-%m-%dT%H:%M:%fZ','now')))");
                conn.Exec(@"CREATE TABLE IF NOT EXISTS cheques (
                    id INTEGER PRIMARY KEY, direction TEXT NOT NULL CHECK (direction IN ('given','received')),
                    source_type TEXT NOT NULL CHECK (source_type IN ('supplier_payment','bill_payment','customer_payment','manual')),
                    source_id INTEGER, party_enc BLOB, cheque_no TEXT, bank TEXT, due_date TEXT,
                    amount_cents INTEGER NOT NULL CHECK (amount_cents > 0),
                    status TEXT NOT NULL DEFAULT 'pending' CHECK (status IN ('pending','deposited','cleared','bounced','cancelled')),
                    deposit_id INTEGER REFERENCES bank_deposits(id), note TEXT,
                    created_by INTEGER NOT NULL REFERENCES users(id),
                    created_at TEXT NOT NULL DEFAULT (strftime('%Y-%m-%dT%H:%M:%fZ','now')),
                    deposited_on TEXT, deposited_by INTEGER REFERENCES users(id),
                    closed_on TEXT, closed_by INTEGER REFERENCES users(id),
                    UNIQUE (source_type, source_id))");
                conn.Exec("CREATE INDEX IF NOT EXISTS idx_cheques_status ON cheques(status, due_date)");
                conn.Exec("CREATE INDEX IF NOT EXISTS idx_bank_deposits_account ON bank_deposits(account_id)");
                if (conn.Long("PRAGMA user_version") < 13) conn.Exec("PRAGMA user_version = 13");
                tx.Commit();
            }
        }
    }
}
