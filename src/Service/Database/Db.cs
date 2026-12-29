using System;
using System.Data;
using System.IO;
using System.Data.SQLite;

namespace Madara.Service
{
    /// <summary>
    /// Single shared connection factory + migration runner.
    /// Open one connection per request; pass it into handler methods.
    /// </summary>
    public static class Db
    {
        private static string _connStr;

        public static void Init(string dbPath)
        {
            _connStr = $"Data Source={dbPath};Version=3;Foreign Keys=True;";
            ApplyMigrations(dbPath);
        }

        public static SQLiteConnection Open()
        {
            var conn = new SQLiteConnection(_connStr);
            conn.Open();
            using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText = @"
                    PRAGMA journal_mode=WAL;
                    PRAGMA synchronous=FULL;
                    PRAGMA foreign_keys=ON;
                    PRAGMA cache_size=-8000;
                    PRAGMA temp_store=MEMORY;";
                cmd.ExecuteNonQuery();
            }
            return conn;
        }

        // ── immediate transaction with 3-retry on SQLITE_BUSY (5 = SQLITE_BUSY) ──
        public static void WithImmediate(SQLiteConnection conn, Action<SQLiteTransaction> body)
        {
            const int maxRetries = 3;
            const int retryMs    = 50;
            for (int attempt = 0; attempt <= maxRetries; attempt++)
            {
                try
                {
                    using (var tx = conn.BeginTransaction(IsolationLevel.Serializable))
                    {
                        body(tx);
                        tx.Commit();
                        return;
                    }
                }
                catch (SQLiteException ex) when (ex.ErrorCode == 5 && attempt < maxRetries)
                {
                    System.Threading.Thread.Sleep(retryMs);
                }
            }
        }

        // ── migrations ───────────────────────────────────────────────────────
        private static void ApplyMigrations(string dbPath)
        {
            // Find schema.sql relative to service EXE
            string dir    = AppDomain.CurrentDomain.BaseDirectory.TrimEnd('\\', '/');
            string schema = Path.Combine(dir, "schema.sql");
            if (!File.Exists(schema))
            {
                // dev: walk up to repo root (net48 BaseDirectory has trailing slash; trim it first)
                string cur = dir;
                for (int i = 0; i < 8; i++)
                {
                    string candidate = Path.Combine(cur, "docs", "schema.sql");
                    if (File.Exists(candidate)) { schema = candidate; break; }
                    string parent = Path.GetDirectoryName(cur);
                    if (parent == null || parent == cur) break;
                    cur = parent;
                }
            }

            using (var conn = new SQLiteConnection(_connStr))
            {
                conn.Open();
                using (var cmd = conn.CreateCommand())
                {
                    cmd.CommandText = "PRAGMA user_version";
                    long version = (long)cmd.ExecuteScalar();
                    if (version == 0 && File.Exists(schema))
                    {
                        string sql = File.ReadAllText(schema);
                        foreach (string stmt in SplitSql(sql))
                        {
                            string trimmed = stmt.Trim();
                            if (string.IsNullOrWhiteSpace(trimmed)) continue;
                            cmd.CommandText = trimmed;
                            cmd.ExecuteNonQuery();
                        }
                        cmd.CommandText = "PRAGMA user_version = 1";
                        cmd.ExecuteNonQuery();
                        SeedSettings(conn);
                    }
                }
            }
        }

        // Split SQL on semicolons while respecting TRIGGER BEGIN...END blocks
        private static System.Collections.Generic.IEnumerable<string> SplitSql(string sql)
        {
            int depth = 0;
            var stmt  = new System.Text.StringBuilder();
            int i     = 0;
            while (i < sql.Length)
            {
                // skip line comments (do NOT accumulate them into stmt)
                if (i + 1 < sql.Length && sql[i] == '-' && sql[i+1] == '-')
                {
                    while (i < sql.Length && sql[i] != '\n') i++;
                    continue;
                }
                // track BEGIN / END for TRIGGER bodies
                if (i + 5 <= sql.Length && sql.Substring(i, 5).Equals("BEGIN", StringComparison.OrdinalIgnoreCase)
                    && (i == 0 || !char.IsLetterOrDigit(sql[i-1])))
                    depth++;
                else if (i + 3 <= sql.Length && sql.Substring(i, 3).Equals("END", StringComparison.OrdinalIgnoreCase)
                    && (i == 0 || !char.IsLetterOrDigit(sql[i-1]))
                    && (i + 3 >= sql.Length || !char.IsLetterOrDigit(sql[i+3])))
                    depth = Math.Max(0, depth - 1);

                if (sql[i] == ';' && depth == 0)
                {
                    string s = stmt.ToString().Trim();
                    if (s.Length > 0) yield return s;
                    stmt.Clear();
                    i++;
                    continue;
                }
                stmt.Append(sql[i]); i++;
            }
            string last = stmt.ToString().Trim();
            if (last.Length > 0) yield return last;
        }

        private static void SeedSettings(SQLiteConnection conn)
        {
            string[][] defaults = {
                new[] { "slip_expiry_minutes",   "30"  },
                new[] { "expiry_alert_days",      "30"  },
                new[] { "receipt_header",         "Madara Pharmacy" },
                new[] { "receipt_footer",         "Thank you for your visit" },
                new[] { "max_discount_pct_bps",   "500" },   // 5%
                new[] { "require_rx_for_schedule3","1"  },
            };
            using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText = "INSERT OR IGNORE INTO settings(key,value,updated_by) VALUES(@k,@v,NULL)";
                var pk = new SQLiteParameter("@k", DbType.String); cmd.Parameters.Add(pk);
                var pv = new SQLiteParameter("@v", DbType.String); cmd.Parameters.Add(pv);
                foreach (var row in defaults)
                {
                    pk.Value = row[0]; pv.Value = row[1];
                    cmd.ExecuteNonQuery();
                }
            }
        }

        public static string GetSetting(SQLiteConnection conn, string key, string fallback = "")
        {
            using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText = "SELECT value FROM settings WHERE key=@k";
                cmd.Parameters.Add(new SQLiteParameter("@k", key));
                var v = cmd.ExecuteScalar();
                return v == null || v == DBNull.Value ? fallback : (string)v;
            }
        }
    }
}
