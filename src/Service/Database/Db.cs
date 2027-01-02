using System;
using System.Collections.Generic;
using System.Data;
using System.Data.SQLite;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Text;

namespace Madara.Service
{
    /// <summary>Connection factory, migration runner and small query helpers.</summary>
    public static class Db
    {
        private static string _connStr;

        public static void Init(string dbPath)
        {
            _connStr = new SQLiteConnectionStringBuilder
            {
                DataSource = dbPath, ForeignKeys = true, DefaultTimeout = 5, BusyTimeout = 5000,
                JournalMode = SQLiteJournalModeEnum.Wal, SyncMode = SynchronizationModes.Full,
                // QP-1: the 2 MB default made reports over a few years of sales re-read the same pages (15 s and more).
                // Taken up only as pages are read, and given back when the connection closes.
                CacheSize = -32000
            }.ToString();
            Migrate();
        }

        public static SQLiteConnection Open()
        {
            // opening runs pragmas that can meet another counter's lock, and no transaction retry covers them
            for (int attempt = 0; ; attempt++)
            {
                var conn = new SQLiteConnection(_connStr);
                try
                {
                    conn.Open();
                    return conn;
                }
                catch (SQLiteException ex) when (ex.ResultCode == SQLiteErrorCode.Busy || ex.ResultCode == SQLiteErrorCode.Locked)
                {
                    conn.Dispose();
                    if (attempt >= 100) throw new HttpException(409, "database busy, try again", "busy");
                    System.Threading.Thread.Sleep(50);
                }
            }
        }

        /// <summary>
        /// Runs body inside BEGIN IMMEDIATE (System.Data.SQLite maps Serializable to an immediate lock).
        /// Retries 3 times when the database is busy, then reports 409. Any exception rolls back.
        /// </summary>
        public static void WithImmediate(SQLiteConnection conn, Action body)
        {
            const int maxRetries = 3;
            for (int attempt = 0; ; attempt++)
            {
                try
                {
                    using (var tx = conn.BeginTransaction(IsolationLevel.Serializable))
                    {
                        body();
                        tx.Commit();
                        return;
                    }
                }
                catch (SQLiteException ex) when (ex.ResultCode == SQLiteErrorCode.Busy || ex.ResultCode == SQLiteErrorCode.Locked)
                {
                    if (attempt >= maxRetries) throw new HttpException(409, "database busy, try again", "busy");
                    System.Threading.Thread.Sleep(50);
                }
            }
        }

        // ── query helpers (commands on a connection join its open transaction) ──
        private static SQLiteCommand Command(SQLiteConnection conn, string sql, (string, object)[] args)
        {
            var cmd = conn.CreateCommand();
            cmd.CommandText = sql;
            foreach (var (name, value) in args)
                cmd.Parameters.AddWithValue(name, value ?? DBNull.Value);
            return cmd;
        }

        public static int Exec(this SQLiteConnection conn, string sql, params (string, object)[] args)
        {
            using (var cmd = Command(conn, sql, args)) return cmd.ExecuteNonQuery();
        }

        public static long Insert(this SQLiteConnection conn, string sql, params (string, object)[] args)
        {
            using (var cmd = Command(conn, sql, args))
            {
                cmd.ExecuteNonQuery();
                return conn.LastInsertRowId;
            }
        }

        /// <summary>First column of the first row, or null.</summary>
        public static object Scalar(this SQLiteConnection conn, string sql, params (string, object)[] args)
        {
            using (var cmd = Command(conn, sql, args))
            {
                var v = cmd.ExecuteScalar();
                return v == DBNull.Value ? null : v;
            }
        }

        public static long Long(this SQLiteConnection conn, string sql, params (string, object)[] args)
            => Convert.ToInt64(conn.Scalar(sql, args) ?? 0L, CultureInfo.InvariantCulture);

        public static string Text(this SQLiteConnection conn, string sql, params (string, object)[] args)
            => conn.Scalar(sql, args)?.ToString();

        public static List<T> Rows<T>(this SQLiteConnection conn, string sql, Func<IDataRecord, T> map, params (string, object)[] args)
        {
            var list = new List<T>();
            using (var cmd = Command(conn, sql, args))
            using (var r = cmd.ExecuteReader())
                while (r.Read()) list.Add(map(r));
            return list;
        }

        public static string Str(this IDataRecord r, int i) => r.IsDBNull(i) ? null : Convert.ToString(r.GetValue(i), CultureInfo.InvariantCulture);
        public static long   Num(this IDataRecord r, int i) => r.IsDBNull(i) ? 0 : Convert.ToInt64(r.GetValue(i), CultureInfo.InvariantCulture);
        public static int    Int(this IDataRecord r, int i) => checked((int)r.Num(i));

        /// <summary>Shop-local calendar date (the main PC clock), used for expiry and daily reports.</summary>
        public static string Today => DateTime.Today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

        public static string GetSetting(SQLiteConnection conn, string key, string fallback = "")
            => conn.Text("SELECT value FROM settings WHERE key=@k", ("@k", key)) ?? fallback;

        public static int GetIntSetting(SQLiteConnection conn, string key, int fallback)
            => int.TryParse(GetSetting(conn, key), out var v) ? v : fallback;

        // ── migrations ───────────────────────────────────────────────────────
        private static void Migrate()
        {
            using (var conn = Open())
            {
                if (conn.Long("PRAGMA user_version") == 0)
                {
                    string sql = ReadSchema();
                    using (var tx = conn.BeginTransaction(IsolationLevel.Serializable))
                    {
                        foreach (string stmt in SplitSql(sql))
                        {
                            // journal/sync pragmas cannot run inside a transaction; the connection string sets them
                            if (stmt.StartsWith("PRAGMA", StringComparison.OrdinalIgnoreCase)) continue;
                            conn.Exec(stmt);
                        }
                        conn.Exec("PRAGMA user_version = 1");
                        tx.Commit();
                    }
                }
                if (conn.Long("PRAGMA user_version") < 2) UpgradeToVersion2(conn);
                if (conn.Long("PRAGMA user_version") < 3) UpgradeToVersion3(conn);
                if (conn.Long("PRAGMA user_version") < 4) UpgradeToVersion4(conn);
                if (conn.Long("PRAGMA user_version") < 5) UpgradeToVersion5(conn);
                if (conn.Long("PRAGMA user_version") < 6) UpgradeToVersion6(conn);
                if (conn.Long("PRAGMA user_version") < 7) UpgradeToVersion7(conn);
                if (conn.Long("PRAGMA user_version") < 8) UpgradeToVersion8(conn);
                if (conn.Long("PRAGMA user_version") < 9) UpgradeToVersion9(conn);
                if (conn.Long("PRAGMA user_version") < 10) UpgradeToVersion10(conn);
                Upgrade11.Apply(conn);
                Upgrade12.Apply(conn);
                Upgrade13.Apply(conn);
                Upgrade14.Apply(conn);
                Upgrade15.Apply(conn);
                Upgrade16.Apply(conn);
                RequestIds.Apply(conn);
                UpgradeFreeCost.Apply(conn, ReadSchema());
                Upgrade17.Apply(conn);
                Upgrade18.Apply(conn);
                Removals.Apply(conn);
                CashierBills.Apply(conn);
                SeedSettings(conn);
                Upgrade18.RefreshStatistics(conn);
            }
        }

        /// <summary>Order numbers on bills, and the Schedule III prescription rule withdrawn by the owner.</summary>
        private static void UpgradeToVersion2(SQLiteConnection conn)
        {
            using (var tx = conn.BeginTransaction(IsolationLevel.Serializable))
            {
                // a new database already has the column from schema.sql
                if (conn.Long("SELECT COUNT(*) FROM pragma_table_info('bills') WHERE name='order_no'") == 0)
                    conn.Exec("ALTER TABLE bills ADD COLUMN order_no INTEGER");
                conn.Exec("CREATE UNIQUE INDEX IF NOT EXISTS idx_bills_shift_order ON bills(shift_id, order_no)");
                conn.Exec("DELETE FROM settings WHERE key='require_rx_for_schedule3'");
                conn.Exec("PRAGMA user_version = 2");
                tx.Commit();
            }
        }

        /// <summary>The "chosen staff" flag on users and the stock adjustment record.</summary>
        private static void UpgradeToVersion3(SQLiteConnection conn)
        {
            using (var tx = conn.BeginTransaction(IsolationLevel.Serializable))
            {
                if (conn.Long("SELECT COUNT(*) FROM pragma_table_info('users') WHERE name='can_manage_stock'") == 0)
                    conn.Exec("ALTER TABLE users ADD COLUMN can_manage_stock INTEGER NOT NULL DEFAULT 0 CHECK (can_manage_stock IN (0,1))");
                conn.Exec(@"CREATE TABLE IF NOT EXISTS stock_adjustments (
                    id          INTEGER PRIMARY KEY,
                    batch_id    INTEGER NOT NULL REFERENCES batches(id),
                    item_id     INTEGER NOT NULL REFERENCES items(id),
                    qty_before  INTEGER NOT NULL,
                    qty_after   INTEGER NOT NULL CHECK (qty_after >= 0),
                    qty_change  INTEGER NOT NULL,
                    reason      TEXT    NOT NULL CHECK (reason IN ('counted','damaged','expired','recalled','other')),
                    note        TEXT,
                    adjusted_by INTEGER NOT NULL REFERENCES users(id),
                    adjusted_at TEXT    NOT NULL DEFAULT (strftime('%Y-%m-%dT%H:%M:%fZ','now')))");
                conn.Exec("CREATE INDEX IF NOT EXISTS idx_stock_adjustments_batch ON stock_adjustments(batch_id)");
                conn.Exec("PRAGMA user_version = 3");
                tx.Commit();
            }
        }

        /// <summary>
        /// Order numbers become one sequence for the shop per local day; held sales, wholesale sales and quotations.
        /// </summary>
        private static void UpgradeToVersion4(SQLiteConnection conn)
        {
            using (var tx = conn.BeginTransaction(IsolationLevel.Serializable))
            {
                // a new database already has the columns from schema.sql
                bool Missing(string table, string column)
                    => conn.Long("SELECT COUNT(*) FROM pragma_table_info(@t) WHERE name=@c", ("@t", table), ("@c", column)) == 0;
                if (Missing("slips", "held_name")) conn.Exec("ALTER TABLE slips ADD COLUMN held_name TEXT");
                if (Missing("slips", "sale_type")) conn.Exec("ALTER TABLE slips ADD COLUMN sale_type TEXT NOT NULL DEFAULT 'retail'");
                if (Missing("slips", "buyer_name")) conn.Exec("ALTER TABLE slips ADD COLUMN buyer_name TEXT");

                // the old numbers were per shift and may repeat within a day
                conn.Exec("DROP INDEX IF EXISTS idx_bills_shift_order");
                if (Missing("bills", "order_date"))
                {
                    conn.Exec("ALTER TABLE bills ADD COLUMN order_date TEXT");
                    // upgraded in the middle of a day: carry on above today's highest number
                    conn.Exec(@"UPDATE bills SET order_date=@d WHERE id IN (SELECT MIN(id) FROM bills
                                WHERE order_no IS NOT NULL AND date(paid_at,'localtime')=@d GROUP BY order_no)", ("@d", Today));
                }
                conn.Exec("CREATE UNIQUE INDEX IF NOT EXISTS idx_bills_day_order ON bills(order_date, order_no)");

                conn.Exec(@"CREATE TABLE IF NOT EXISTS quotations (
                                id INTEGER PRIMARY KEY, quote_no TEXT NOT NULL UNIQUE,
                                created_by INTEGER NOT NULL REFERENCES users(id),
                                created_at TEXT NOT NULL DEFAULT (strftime('%Y-%m-%dT%H:%M:%fZ','now')),
                                valid_until TEXT NOT NULL,
                                sale_type TEXT NOT NULL DEFAULT 'retail', buyer_name TEXT,
                                total_cents INTEGER NOT NULL CHECK (total_cents >= 0))");
                conn.Exec(@"CREATE TABLE IF NOT EXISTS quotation_lines (
                                id INTEGER PRIMARY KEY, quotation_id INTEGER NOT NULL REFERENCES quotations(id),
                                item_id INTEGER NOT NULL REFERENCES items(id), qty INTEGER NOT NULL CHECK (qty > 0),
                                unit_price_cents INTEGER NOT NULL CHECK (unit_price_cents >= 0),
                                line_total_cents INTEGER NOT NULL CHECK (line_total_cents >= 0))");
                conn.Exec("CREATE INDEX IF NOT EXISTS idx_quotation_lines_quote ON quotation_lines(quotation_id)");
                conn.Exec("PRAGMA user_version = 4");
                tx.Commit();
            }
        }

        /// <summary>Supplier dues, payments and returns, and receiving in packs.</summary>
        private static void UpgradeToVersion5(SQLiteConnection conn)
        {
            using (var tx = conn.BeginTransaction(IsolationLevel.Serializable))
            {
                // a new database already has all of this from schema.sql
                void Column(string table, string name, string type)
                {
                    if (conn.Long($"SELECT COUNT(*) FROM pragma_table_info('{table}') WHERE name='{name}'") == 0)
                        conn.Exec($"ALTER TABLE {table} ADD COLUMN {name} {type}");
                }
                Column("suppliers", "credit_days", "INTEGER NOT NULL DEFAULT 0");
                Column("grns", "invoice_total_cents", "INTEGER");
                Column("grns", "due_date", "TEXT");
                Column("grn_lines", "packs", "INTEGER");
                Column("grn_lines", "pack_size", "INTEGER");
                Column("grn_lines", "pack_cost_cents", "INTEGER");
                Column("supplier_returns", "note", "TEXT");
                conn.Exec(@"CREATE TABLE IF NOT EXISTS supplier_payments (
                    id INTEGER PRIMARY KEY, supplier_id INTEGER NOT NULL REFERENCES suppliers(id),
                    amount_cents INTEGER NOT NULL CHECK (amount_cents > 0),
                    method TEXT NOT NULL CHECK (method IN ('cash','cheque','transfer')),
                    cheque_no TEXT, cheque_date TEXT, reference TEXT, note TEXT,
                    paid_by INTEGER NOT NULL REFERENCES users(id),
                    paid_at TEXT NOT NULL DEFAULT (strftime('%Y-%m-%dT%H:%M:%fZ','now')))");
                conn.Exec("CREATE INDEX IF NOT EXISTS idx_supplier_payments_supplier ON supplier_payments(supplier_id)");
                conn.Exec(@"CREATE TABLE IF NOT EXISTS supplier_payment_allocations (
                    id INTEGER PRIMARY KEY, payment_id INTEGER NOT NULL REFERENCES supplier_payments(id),
                    grn_id INTEGER NOT NULL REFERENCES grns(id), amount_cents INTEGER NOT NULL CHECK (amount_cents > 0))");
                conn.Exec("CREATE INDEX IF NOT EXISTS idx_supplier_allocations_payment ON supplier_payment_allocations(payment_id)");
                conn.Exec("CREATE INDEX IF NOT EXISTS idx_supplier_allocations_grn ON supplier_payment_allocations(grn_id)");
                conn.Exec("PRAGMA user_version = 5");
                tx.Commit();
            }
        }

        /// <summary>Supplier invoice figures on goods received, supplier product codes and the cheque payee.</summary>
        private static void UpgradeToVersion6(SQLiteConnection conn)
        {
            using (var tx = conn.BeginTransaction(IsolationLevel.Serializable))
            {
                // a new database already has all of this from schema.sql
                void Column(string table, string name, string type)
                {
                    if (conn.Long($"SELECT COUNT(*) FROM pragma_table_info('{table}') WHERE name='{name}'") == 0)
                        conn.Exec($"ALTER TABLE {table} ADD COLUMN {name} {type}");
                }
                Column("suppliers", "cheque_payee", "TEXT");
                Column("supplier_payments", "payee", "TEXT");
                Column("grns", "invoice_gross_cents", "INTEGER");
                Column("grns", "invoice_discount_cents", "INTEGER");
                Column("grns", "extra_discount_cents", "INTEGER NOT NULL DEFAULT 0");
                Column("grn_lines", "discount_bps", "INTEGER NOT NULL DEFAULT 0");
                Column("grn_lines", "line_total_cents", "INTEGER");
                Column("grn_lines", "retail_price_cents", "INTEGER");
                Column("grn_lines", "supplier_code", "TEXT");
                Column("grn_lines", "supplier_name", "TEXT");
                conn.Exec(@"CREATE TABLE IF NOT EXISTS supplier_items (
                    supplier_id INTEGER NOT NULL REFERENCES suppliers(id), item_id INTEGER NOT NULL REFERENCES items(id),
                    supplier_code TEXT, supplier_name TEXT, PRIMARY KEY (supplier_id, item_id))");
                conn.Exec("PRAGMA user_version = 6");
                tx.Commit();
            }
        }

        /// <summary>One person may hold several roles (owner, 2026-12-30); users.role stays as the main one.</summary>
        private static void UpgradeToVersion7(SQLiteConnection conn)
        {
            using (var tx = conn.BeginTransaction(IsolationLevel.Serializable))
            {
                // a new database already has the table and trigger from schema.sql
                conn.Exec(@"CREATE TABLE IF NOT EXISTS user_roles (
                    user_id INTEGER NOT NULL REFERENCES users(id) ON DELETE CASCADE,
                    role    TEXT    NOT NULL CHECK (role IN ('assistant','preparer','cashier','pharmacist','owner')),
                    PRIMARY KEY (user_id, role))");
                conn.Exec(@"CREATE TRIGGER IF NOT EXISTS trg_users_main_role AFTER INSERT ON users
                    BEGIN INSERT OR IGNORE INTO user_roles(user_id, role) VALUES (NEW.id, NEW.role); END");
                conn.Exec("INSERT OR IGNORE INTO user_roles(user_id, role) SELECT id, role FROM users");
                conn.Exec("PRAGMA user_version = 7");
                tx.Commit();
            }
        }

        /// <summary>VAT and the cash bill mark on goods received, and whether a printed retail price is per unit.</summary>
        private static void UpgradeToVersion8(SQLiteConnection conn)
        {
            using (var tx = conn.BeginTransaction(IsolationLevel.Serializable))
            {
                // a new database already has all of this from schema.sql
                void Column(string table, string name, string type)
                {
                    if (conn.Long($"SELECT COUNT(*) FROM pragma_table_info('{table}') WHERE name='{name}'") == 0)
                        conn.Exec($"ALTER TABLE {table} ADD COLUMN {name} {type}");
                }
                Column("grns", "vat_cents", "INTEGER NOT NULL DEFAULT 0");
                Column("grns", "cash_bill", "INTEGER NOT NULL DEFAULT 0");
                Column("grn_lines", "retail_per_unit", "INTEGER NOT NULL DEFAULT 0");
                Column("items", "mrp_per_unit", "INTEGER NOT NULL DEFAULT 0");
                conn.Exec("PRAGMA user_version = 8");
                tx.Commit();
            }
        }

        /// <summary>The card company on card payments, and cash refunds recorded against their credit note.</summary>
        private static void UpgradeToVersion9(SQLiteConnection conn)
        {
            using (var tx = conn.BeginTransaction(IsolationLevel.Serializable))
            {
                // a new database already has all of this from schema.sql
                void Column(string table, string name, string type)
                {
                    if (conn.Long($"SELECT COUNT(*) FROM pragma_table_info('{table}') WHERE name='{name}'") == 0)
                        conn.Exec($"ALTER TABLE {table} ADD COLUMN {name} {type}");
                }
                Column("bill_payments", "card_company", "TEXT");
                Column("cash_movements", "credit_note_id", "INTEGER REFERENCES credit_notes(id)");
                conn.Exec("CREATE INDEX IF NOT EXISTS idx_cash_movements_credit_note ON cash_movements(credit_note_id)");
                conn.Exec("PRAGMA user_version = 9");
                tx.Commit();
            }
        }

        /// <summary>Supplier credit limits and the damaged stock figure of a batch.</summary>
        private static void UpgradeToVersion10(SQLiteConnection conn)
        {
            using (var tx = conn.BeginTransaction(IsolationLevel.Serializable))
            {
                // a new database already has all of this from schema.sql
                void Column(string table, string name, string type)
                {
                    if (conn.Long("SELECT COUNT(*) FROM sqlite_master WHERE type='table' AND name=@t", ("@t", table)) == 1 &&
                        conn.Long($"SELECT COUNT(*) FROM pragma_table_info('{table}') WHERE name='{name}'") == 0)
                        conn.Exec($"ALTER TABLE {table} ADD COLUMN {name} {type}");
                }
                Column("suppliers", "credit_limit_cents", "INTEGER NOT NULL DEFAULT 0");
                Column("batches", "damaged_qty", "INTEGER NOT NULL DEFAULT 0 CHECK (damaged_qty >= 0)");
                Column("stock_adjustments", "damaged_change", "INTEGER NOT NULL DEFAULT 0");
                Column("supplier_return_lines", "from_damaged", "INTEGER NOT NULL DEFAULT 0");
                conn.Exec("PRAGMA user_version = 10");
                tx.Commit();
            }
        }

        private static string ReadSchema()
        {
            using (var s = Assembly.GetExecutingAssembly().GetManifestResourceStream("schema.sql"))
            {
                if (s == null) throw new InvalidOperationException("schema.sql is not embedded in the service");
                using (var reader = new StreamReader(s)) return reader.ReadToEnd();
            }
        }

        /// <summary>Splits on semicolons outside line comments, string literals and trigger BEGIN...END blocks.</summary>
        internal static IEnumerable<string> SplitSql(string sql)
        {
            var stmt = new StringBuilder();
            var word = new StringBuilder();
            int depth = 0;
            bool quoted = false;

            for (int i = 0; i < sql.Length; i++)
            {
                char c = sql[i];
                if (!quoted && c == '-' && i + 1 < sql.Length && sql[i + 1] == '-')
                {
                    while (i < sql.Length && sql[i] != '\n') i++;
                    stmt.Append('\n');
                    continue;
                }
                if (c == '\'') quoted = !quoted;

                if (!quoted && (char.IsLetterOrDigit(c) || c == '_')) word.Append(c);
                else
                {
                    string w = word.ToString().ToUpperInvariant();
                    if (w == "BEGIN" || w == "CASE") depth++;
                    else if (w == "END") depth = Math.Max(0, depth - 1);
                    word.Clear();
                }

                if (!quoted && c == ';' && depth == 0)
                {
                    var s = stmt.ToString().Trim();
                    if (s.Length > 0) yield return s;
                    stmt.Clear();
                }
                else stmt.Append(c);
            }
            var last = stmt.ToString().Trim();
            if (last.Length > 0) yield return last;
        }

        private static string Lines(params string[] phrases) => string.Join("\r\n", phrases);

        private static void SeedSettings(SQLiteConnection conn)
        {
            var defaults = new[]
            {
                ("slip_expiry_minutes", "30"),
                ("quote_valid_days", "7"),
                ("expiry_alert_days", "30"),
                ("expiry_alert_bands", "30,60,90,185,365"),
                ("shop_name", "Madara Pharmacy"),
                ("shop_address", ""),
                ("shop_phone", ""),
                ("shop_email", ""),
                ("receipt_header", "Madara Pharmacy"),
                ("receipt_footer", "Thank you for your visit"),
                ("card_companies", Lines("Visa", "Mastercard", "Amex", "Other")),
                ("max_discount_pct_bps", "500"),            // used when an item has no own limit
                ("assistant_can_create_credit_notes", "0"),
                ("backup_rclone_remote", ""),               // e.g. gdrive:madara-backups (OQ-20)
                ("backup_drive_folder", ""),                // a folder the Google Drive program syncs
                ("backup_second_folder", ""),               // e.g. \\\\PC2\\MadaraBackup
                ("backup_keep_days", Backup.DefaultKeepDays.ToString()),
                ("backup_hours", Backup.DefaultHours),      // hourly backups between these times (OQ-48)
                // dosage labels; lists hold one phrase per line and the owner may change or translate them
                ("label_frequencies", Lines("once daily", "twice daily", "3 times daily", "4 times daily", "every 4 hours",
                    "every 6 hours", "every 8 hours", "every 12 hours", "at night", "when needed")),
                ("label_sides", Lines("Left eye", "Right eye", "Both eyes", "Left ear", "Right ear", "Both ears")),
                ("label_meals", Lines("before meals", "after meals")),
                ("label_instructions", Lines("Shake well before use", "Keep in a cool place", "Store in fridge",
                    "Discard 4 weeks after opening", "For external use only", "Keep out of reach of children")),
                ("label_syrup_instructions", Lines("Shake well before use", "Keep out of reach of children")),
                ("label_drops_instructions", Lines("Discard 4 weeks after opening", "Keep out of reach of children")),
            };
            foreach (var (k, v) in defaults)
                conn.Exec("INSERT OR IGNORE INTO settings(key,value,updated_by) VALUES(@k,@v,NULL)", ("@k", k), ("@v", v));
            // the earlier default of 14 days, never changed by the owner, becomes the present one (OQ-260)
            conn.Exec("UPDATE settings SET value=@v WHERE key='backup_keep_days' AND value='14' AND updated_by IS NULL",
                ("@v", Backup.DefaultKeepDays.ToString()));
        }
    }
}
