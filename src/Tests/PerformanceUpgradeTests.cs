using System;
using System.Collections.Generic;
using System.Data;
using System.Data.SQLite;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Madara.Service;
using Newtonsoft.Json.Linq;
using Xunit;

namespace Madara.Tests
{
    /// <summary>docs/qa/performance.md: each fix, and that the figures it touches did not change.</summary>
    public sealed class PerformanceUpgradeTests : IDisposable
    {
        private readonly TestService _t = new TestService();
        public void Dispose() => _t.Dispose();

        private static readonly string[] Indexes = { "idx_bill_lines_item_bill", "idx_stock_reservations_open", "idx_slips_no_nocase" };

        private long IndexCount() => _t.Count("SELECT COUNT(*) FROM sqlite_master WHERE type='index' AND name IN ('"
                                              + string.Join("','", Indexes) + "')");

        private List<string> Plan(string query) => _t.Sql(c =>
        {
            var steps = new List<string>();
            using (var cmd = c.CreateCommand())
            {
                cmd.CommandText = "EXPLAIN QUERY PLAN " + query;
                using (var r = cmd.ExecuteReader())
                    while (r.Read()) steps.Add(r.GetString(3));
            }
            return steps;
        });

        [Fact]
        public void QP1_every_connection_has_a_32_MB_page_cache()
            => Assert.Equal(-32000, _t.Count("PRAGMA cache_size"));

        [Fact]
        public void QP2_QP4_upgrade_18_adds_the_indexes_and_a_second_start_changes_nothing()
        {
            Assert.Equal(TestService.LatestSchema, _t.Count("PRAGMA user_version"));
            Assert.Equal(Indexes.Length, IndexCount());
            _t.Sql("DROP INDEX idx_bill_lines_item_bill; DROP INDEX idx_stock_reservations_open; DROP INDEX idx_slips_no_nocase; PRAGMA user_version=16;");
            _t.Restart();
            _t.Restart();
            Assert.Equal(18, _t.Count("PRAGMA user_version"));
            Assert.Equal(Indexes.Length, IndexCount());

            Assert.Contains(Plan("SELECT item_id, bill_id FROM bill_lines WHERE item_id=1"),
                            s => s.Contains("COVERING INDEX idx_bill_lines_item_bill"));
            Assert.Contains(Plan("SELECT SUM(qty) FROM stock_reservations WHERE batch_id=1 AND released_at IS NULL"),
                            s => s.Contains("idx_stock_reservations_open"));
        }

        [Fact]
        public void QP3_a_start_refreshes_the_planner_statistics()
        {
            _t.Stock(qty: 3);
            _t.Restart();
            Assert.True(_t.Count("SELECT COUNT(*) FROM sqlite_stat1 WHERE tbl='batches'") > 0);
        }

        /// <summary>
        /// The power goes while a sale and the upgrade's own work are half written: both have already reached the
        /// write-ahead log, uncommitted. The committed sale must survive, the rest must vanish, and the upgrade must
        /// then run as if it had never started.
        /// </summary>
        [Fact]
        public void Power_cut_during_a_save_and_during_upgrade_18_keeps_only_what_was_committed()
        {
            var stock = _t.Stock(qty: 10);
            _t.Sql("DROP INDEX idx_bill_lines_item_bill; DROP INDEX idx_stock_reservations_open; DROP INDEX idx_slips_no_nocase; PRAGMA user_version=16;");
            var names = new[] { "madara.db", "madara.db-wal" };
            var image = Path.Combine(_t.DataDir, "power-cut");
            Directory.CreateDirectory(image);
            string wal = Path.Combine(_t.DataDir, "madara.db-wal");
            _t.Sql(c =>
            {
                c.Exec("UPDATE batches SET remaining_qty=8 WHERE id=" + stock.Batch);        // saved before the cut
                long committed = new FileInfo(wal).Length;
                c.Exec("PRAGMA cache_size=1");                                               // so unsaved pages are written out
                using (c.BeginTransaction(IsolationLevel.Serializable))
                {
                    c.Exec("UPDATE batches SET remaining_qty=1 WHERE id=" + stock.Batch);    // never committed
                    c.Exec("CREATE INDEX idx_bill_lines_item_bill ON bill_lines(item_id, bill_id)");
                    c.Exec("PRAGMA user_version=18");
                    c.Exec("CREATE TABLE half_written(b BLOB)");
                    c.Exec("WITH RECURSIVE n(i) AS (SELECT 1 UNION ALL SELECT i+1 FROM n WHERE i<500) INSERT INTO half_written SELECT zeroblob(2000) FROM n");
                    Assert.True(new FileInfo(wal).Length > committed + 100000, "the unfinished transaction never reached the disk");
                    foreach (var name in names)
                        using (var from = new FileStream(Path.Combine(_t.DataDir, name), FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                        using (var to = File.Create(Path.Combine(image, name)))
                            from.CopyTo(to);
                }                                                                            // rolled back
                return 0;
            });
            _t.Stop();
            foreach (var name in names) File.Copy(Path.Combine(image, name), Path.Combine(_t.DataDir, name), true);
            File.Delete(Path.Combine(_t.DataDir, "madara.db-shm"));

            // before the service touches it: what a restart finds
            using (var c = new SQLiteConnection($"Data Source={Path.Combine(image, "madara.db")}"))
            {
                c.Open();
                Assert.Equal(16, Db.Long(c, "PRAGMA user_version"));
                Assert.Equal(8, Db.Long(c, "SELECT remaining_qty FROM batches WHERE id=" + stock.Batch));
                Assert.Equal(0, Db.Long(c, "SELECT COUNT(*) FROM sqlite_master WHERE name IN ('half_written','idx_bill_lines_item_bill')"));
            }
            SQLiteConnection.ClearAllPools();
            _t.Restart();

            Assert.Equal("ok", _t.Sql(c => c.Text("PRAGMA integrity_check")));
            Assert.Equal(8, _t.Remaining(stock));
            Assert.Equal(18, _t.Count("PRAGMA user_version"));
            Assert.Equal(Indexes.Length, IndexCount());
        }

        [Fact]
        public void A_new_database_and_an_upgraded_one_have_the_same_tables_and_indexes()
        {
            List<string> Schema() => _t.Sql(c => c.Rows(
                "SELECT type || ' ' || name || ' ' || COALESCE(sql,'') FROM sqlite_master WHERE name NOT LIKE 'sqlite_stat%' ORDER BY type, name",
                r => string.Join(" ", r.Str(0).Split((char[])null, StringSplitOptions.RemoveEmptyEntries))));

            var fresh = Schema();
            // the authoritative DDL itself, not only the upgrade that runs after it
            string ddl = File.ReadAllText(Path.Combine(RepositoryRoot(), "docs", "schema.sql"));
            foreach (var index in Indexes) Assert.Contains("INDEX " + index + " ON", ddl);

            _t.Sql("DROP INDEX idx_bill_lines_item_bill; DROP INDEX idx_stock_reservations_open; DROP INDEX idx_slips_no_nocase; PRAGMA user_version=16;");
            _t.Restart();
            Assert.Equal(fresh, Schema());
        }

        private static string RepositoryRoot()
        {
            var dir = new DirectoryInfo(AppDomain.CurrentDomain.BaseDirectory);
            while (dir != null && !File.Exists(Path.Combine(dir.FullName, "docs", "schema.sql"))) dir = dir.Parent;
            return dir?.FullName ?? throw new DirectoryNotFoundException("docs/schema.sql not found above the test folder");
        }

        [Fact]
        public void Two_counters_cannot_hold_the_last_unit_and_an_expired_batch_is_still_refused()
        {
            var last = _t.Stock(qty: 1);
            var expired = _t.Stock(qty: 5, expiryDays: -1);
            var a = _t.Login("assistant", "A1");
            var b = _t.Login("preparer", "A2");
            // a released reservation of the same unit must not count, an open one must
            var first = a.Ok("slips", new { lines = new[] { TestService.Line(last) } });
            _t.Login("owner", "O1").Ok($"slips/{first["id"]}/cancel");

            var replies = new[] { a, b }.Select(s => Task.Run(() => s.Post("slips", new { lines = new[] { TestService.Line(last) } }))).ToArray();
            Task.WaitAll(replies);
            Assert.Equal(new[] { 201, 409 }, replies.Select(r => r.Result.Status).OrderBy(s => s).ToArray());

            var refused = a.Post("slips", new { lines = new[] { TestService.Line(expired) } });
            Assert.InRange(refused.Status, 400, 499);
            Assert.Equal(5, _t.Remaining(expired));
        }

        // ── QP-5: the paid_at bounds must not move a bill into or out of a day ──
        private static string Utc(DateTime local, string format) => local.ToUniversalTime().ToString(format, CultureInfo.InvariantCulture);

        private void Bill(string no, DateTime local, long net, long change, string format)
            => _t.Sql($@"INSERT INTO bills(bill_no,slip_id,type,cashier_id,gross_cents,net_cents,paid_cents,change_cents,paid_at)
                         VALUES('{no}',(SELECT id FROM slips WHERE slip_no='S'),'normal',1,{net},{net},{net + change},{change},'{Utc(local, format)}');
                         INSERT INTO bill_payments(bill_id,method,amount_cents) SELECT id,'cash',{net + change} FROM bills WHERE bill_no='{no}';");

        [Fact]
        public void Today_holds_exactly_the_bills_of_the_local_day_in_either_time_format()
        {
            _t.Sql("INSERT INTO slips(slip_no,status,created_by,expires_at) VALUES('S','paid',1,datetime('now'))");
            var today = DateTime.Today;
            const string Space = "yyyy-MM-dd HH:mm:ss", Iso = "yyyy-MM-dd'T'HH:mm:ss'Z'";
            Bill("FIRST", today, 10001, 99, Space);
            Bill("LAST", today.AddDays(1).AddSeconds(-1), 20002, 0, Iso);
            Bill("BEFORE", today.AddSeconds(-1), 400000, 7, Iso);
            Bill("AFTER", today.AddDays(1), 800000, 11, Space);

            var owner = _t.Login("owner", "O1");
            var day = owner.Get("reports/daily-summary").Body;
            Assert.Equal(2, (int)day["bills_count"]);
            Assert.Equal(30003, (long)day["net_cents"]);
            var cash = ((JArray)day["by_payment_method"]).Single();
            Assert.Equal(30003, (long)cash["amount_cents"]);      // tendered less the change of these two only

            var board = owner.Get("reports/dashboard").Body;
            Assert.Equal(2, (int)board["bills_today"]);
            Assert.Equal(30003, (long)board["net_today_cents"]);
            Assert.Equal(400000, (long)board["net_yesterday_cents"]);
            Assert.Equal(30003, (long)((JArray)board["methods"]).Single()["value"]);

            var list = (JArray)owner.Get("bills").Body["bills"];
            Assert.Equal(new[] { "FIRST", "LAST" }, list.Select(x => (string)x["bill_no"]).OrderBy(n => n).ToArray());
        }

        [Theory]
        [InlineData("assistant")]
        [InlineData("preparer")]
        [InlineData("cashier")]
        [InlineData("pharmacist")]
        public void Only_the_owner_sees_the_dashboard_and_the_daily_summary(string user)
        {
            var s = _t.Login(user);
            Assert.Equal(403, s.Get("reports/dashboard").Status);
            Assert.Equal(403, s.Get("reports/daily-summary").Status);
        }

        [Fact]
        public void QP6_the_waiting_slips_list_filters_as_before_and_is_refused_to_an_assistant()
        {
            var stock = _t.Stock(qty: 5);
            var a = _t.Login("assistant", "A1");
            var open = a.Ok("slips", new { lines = new[] { TestService.Line(stock) } });
            var gone = a.Ok("slips", new { lines = new[] { TestService.Line(stock) } });
            var owner = _t.Login("owner", "O1");
            owner.Ok($"slips/{gone["id"]}/cancel");

            var cashier = _t.Login("cashier", "C1");
            string[] Numbers(string query) => ((JArray)cashier.Get("slips" + query).Body["slips"]).Select(x => (string)x["slip_no"]).ToArray();
            string first = (string)open["slip_no"], second = (string)gone["slip_no"];
            Assert.Equal(new[] { second, first }, Numbers(""));
            Assert.Equal(new[] { first }, Numbers("?status=open"));
            Assert.Equal(new[] { second }, Numbers("?slip_no=" + second.ToLowerInvariant()));
            Assert.Empty(Numbers("?status=open&slip_no=" + second));
            Assert.Empty(Numbers("?status=nonsense"));
            Assert.Equal(403, a.Get("slips?status=open").Status);

            Assert.Contains(Plan("SELECT id FROM slips WHERE slip_no='x' COLLATE NOCASE"), s => s.Contains("idx_slips_no_nocase"));
        }
    }
}
