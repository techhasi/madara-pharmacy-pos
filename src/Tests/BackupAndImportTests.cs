using System;
using System.Data.SQLite;
using System.IO;
using System.Linq;
using System.Text;
using Madara.Service;
using Xunit;

namespace Madara.Tests
{
    public sealed class BackupAndImportTests : IDisposable
    {
        private readonly TestService _t = new TestService();
        public void Dispose() => _t.Dispose();

        private string BackupDir => Path.Combine(_t.DataDir, "backups");
        private static string[] Names(string dir) => Directory.GetFiles(dir, "*", SearchOption.AllDirectories).Select(Path.GetFileName).OrderBy(n => n, StringComparer.Ordinal).ToArray();
        private void Set(string key, string value) => _t.Sql(c => c.Exec("UPDATE settings SET value=@v WHERE key=@k", ("@v", value), ("@k", key)));
        private static long CountIn(string db, string table)
        {
            using (var conn = new SQLiteConnection($"Data Source={db}"))
            {
                conn.Open();
                return Db.Long(conn, "SELECT COUNT(*) FROM " + table);
            }
        }

        [Fact] public void Backup_is_encrypted_and_restores_to_the_same_data()
        {
            _t.Stock();
            var run = _t.Login("owner").Ok("backup/run");
            Assert.Equal("ok", (string)run["state"]);
            string file = (string)run["file"];
            var bytes = File.ReadAllBytes(file);
            Assert.Equal("MBAK1", Encoding.ASCII.GetString(bytes, 0, 5));
            Assert.DoesNotContain("SQLite format 3", Encoding.ASCII.GetString(bytes));
            Assert.Equal(new[] { Path.GetFileName(file) }, Names(BackupDir));        // no plain copy left behind
            Assert.Equal("ok", (string)_t.Login("owner").Get("reports/daily-summary").Body["backup_status"]["state"]);

            _t.Stock();                                             // a change made after the backup
            Assert.Contains("running", Assert.Throws<InvalidOperationException>(() => Backup.Restore(_t.DataDir, file)).Message);
            _t.Stop();
            string kept = Backup.Restore(_t.DataDir, file);
            _t.Restart();

            Assert.Equal(1, _t.Count("SELECT COUNT(*) FROM items"));
            Assert.Equal(10, _t.Count("SELECT SUM(remaining_qty) FROM batches"));
            Assert.EndsWith(".db.before-restore", kept);
            Assert.Equal(2, CountIn(kept, "items"));
            _t.Login("cashier");
        }

        [Fact] public void Damaged_backup_is_refused_and_nothing_changes()
        {
            _t.Stock();
            string file = (string)_t.Login("owner").Ok("backup/run")["file"];
            var bytes = File.ReadAllBytes(file);
            bytes[bytes.Length / 2] ^= 1;
            File.WriteAllBytes(file, bytes);
            _t.Stock();
            _t.Stop();
            Assert.Throws<InvalidDataException>(() => Backup.Restore(_t.DataDir, file));
            Assert.Throws<InvalidDataException>(() => Backup.Restore(_t.DataDir, Path.Combine(_t.DataDir, "madara.db")));
            _t.Restart();
            Assert.Equal(2, _t.Count("SELECT COUNT(*) FROM items"));
            Assert.Empty(Directory.GetFiles(_t.DataDir, "*.before-restore"));
            Assert.Empty(Directory.GetFiles(_t.DataDir, "*.restore-tmp"));
        }

        [Fact] public void Keeps_n_days_with_every_copy_of_the_last_two()
        {
            Directory.CreateDirectory(BackupDir);
            foreach (var name in new[] { "0101-090000-000.db", "0102-090000-000.mbak", "0102-100000-000.mbak", "0103-090000-000.mbak",
                                         "0103-100000-000.mbak", "0104-090000-000.mbak", "0104-100000-000.mbak" })
                File.WriteAllText(Path.Combine(BackupDir, "madara-2020" + name), "old");
            File.WriteAllText(Path.Combine(BackupDir, "notes.txt"), "mine");
            Set("backup_keep_days", "4");

            var backup = new Backup(_t.DataDir) { Clock = () => new DateTime(2026, 3, 10, 9, 0, 0) };
            Assert.Equal("ok", backup.Run().State);
            // four days: today, 4 January (every copy), then the last copy of 3 and of 2 January
            Assert.Equal(new[] { "madara-20200102-100000-000.mbak", "madara-20200103-100000-000.mbak", "madara-20200104-090000-000.mbak",
                                 "madara-20200104-100000-000.mbak", "madara-20260310-090000-000.mbak", "notes.txt" }, Names(BackupDir));
        }

        [Fact] public void Copies_go_to_month_folders_and_each_target_reports_its_last_success()
        {
            string drive = Path.Combine(_t.DataDir, "drive"), second = Path.Combine(_t.DataDir, "second");
            Directory.CreateDirectory(drive);
            Directory.CreateDirectory(second);
            Set("backup_drive_folder", drive);
            Set("backup_second_folder", second);
            var now = new DateTime(2026, 3, 31, 21, 0, 0);
            Backup.Current.Clock = () => now;

            var first = Backup.Current.Run();
            Assert.Equal("ok", first.State);
            Assert.True(first.Uploaded);
            Assert.True(File.Exists(Path.Combine(drive, "2026-03", "madara-20260331-210000-000.mbak")));
            Assert.True(File.Exists(Path.Combine(second, "2026-03", "madara-20260331-210000-000.mbak")));

            Directory.Delete(second, true);                         // the second PC is switched off
            now = now.AddDays(1);
            var failed = Backup.Current.Run();
            Assert.Equal("failed", failed.State);
            Assert.False(Directory.Exists(second));                 // a missing folder is not created
            Assert.True(File.Exists(Path.Combine(drive, "2026-04", "madara-20260401-210000-000.mbak")));

            var targets = _t.Login("cashier").Get("backup/status").Body["targets"];
            Assert.Equal("ok", (string)targets["drive"]["state"]);
            Assert.Equal("failed", (string)targets["second"]["state"]);
            Assert.StartsWith("2026-03-31T21:00", (string)targets["second"]["last_success"]);
            Assert.StartsWith("2026-04-01T21:00", (string)targets["local"]["last_success"]);
            Assert.Null(targets["second"]["error"]);                // paths stay with the owner
            Assert.Null(targets["rclone"]);
        }

        [Fact] public void Hourly_during_opening_hours_and_again_after_a_night_off()
        {
            var now = new DateTime(2026, 3, 10, 9, 0, 0);
            var backup = new Backup(_t.DataDir) { Clock = () => now };
            int Count() => Directory.Exists(BackupDir) ? Directory.GetFiles(BackupDir, "*.mbak").Length : 0;
            void At(int day, int hour, int minute, int expected)
            {
                now = new DateTime(2026, 3, day, hour, minute, 0);
                backup.RunIfDue();
                Assert.Equal(expected, Count());
            }
            At(10, 9, 0, 1);
            At(10, 9, 59, 1);
            At(10, 10, 0, 2);
            At(10, 22, 30, 2);      // shop closed
            At(11, 6, 45, 3);       // PC was off at 01:30
            At(11, 6, 59, 3);
            Set("backup_hours", "06:00-23:00");
            At(11, 8, 0, 4);
        }

        [Fact] public void Closing_the_last_open_shift_backs_up()
        {
            var first = _t.Till("T1", "cashier");
            var second = _t.Till("T2", "owner");
            void Close(Session s)
            {
                var shift = (int)s.Get("shifts/current").Body["id"];
                s.Ok($"shifts/{shift}/close", new { counted_cash_cents = 0 });
                Backup.Current.Pending.Wait();
            }
            Close(first);
            Assert.Equal("never", Backup.Current.ReadStatus().State);
            Close(second);
            Assert.Equal("ok", Backup.Current.ReadStatus().State);
            Assert.Single(Directory.GetFiles(BackupDir, "*.mbak"));
        }

        [Fact] public void Failed_upload_is_reported()
        {
            _t.Sql("UPDATE settings SET value='nowhere:backups' WHERE key='backup_rclone_remote'");
            Environment.SetEnvironmentVariable("MADARA_RCLONE", Path.Combine(_t.DataDir, "missing-rclone.exe"));
            try { _t.Login("owner").Ok("backup/run"); }
            finally { Environment.SetEnvironmentVariable("MADARA_RCLONE", null); }
            Assert.Equal("failed", (string)_t.Login("cashier").Get("backup/status").Body["state"]);
        }

        [Theory]
        [InlineData("2026-03-10 01:29", "2026-03-09 01:30", "ok", false)]
        [InlineData("2026-03-10 01:30", "2026-03-09 01:30", "ok", true)]
        [InlineData("2026-03-10 23:00", "2026-03-10 01:30", "ok", false)]
        [InlineData("2026-03-10 09:00", "2026-03-08 01:30", "ok", true)]       // PC was off overnight
        [InlineData("2026-03-10 02:00", "2026-03-10 01:30", "failed", false)]
        [InlineData("2026-03-10 02:31", "2026-03-10 01:30", "failed", true)]
        public void Backup_schedule(string now, string last, string state, bool due)
            => Assert.Equal(due, Backup.IsDue(new BackupStatus { State = state, LastRun = DateTime.Parse(last) }, DateTime.Parse(now)));

        private string Csv(string name, string text)
        {
            string path = Path.Combine(_t.DataDir, name);
            File.WriteAllText(path, text);
            return path;
        }

        [Fact] public void Import_loads_opening_data_and_totals_match()
        {
            var r = Import.Run(
                Csv("suppliers.csv", "name,phone,address\n\"Lanka Pharma, Ltd\",011,\"12 \"\"A\"\" Road\"\n"),
                Csv("items.csv", "code,name,selling_price,cost_price,barcode,is_schedule3,allowed_discount_pct\r\nP1,Paracetamol,2.50,2.00,111,0,5\r\nP2,Morphine,100,80,,1,\r\n"),
                Csv("batches.csv", "item_code,batch_no,expiry_date,qty,cost_price,supplier_name\nP1,A,2030-01-31,100,2.00,\"Lanka Pharma, Ltd\"\nP2,B,2030-02-28,3,80.25,\n"));
            Assert.True(r.Ok, string.Join("; ", r.Errors));
            Assert.Equal(2, r.Items);
            Assert.Equal(103, r.StockQty);
            Assert.Equal(100 * 200 + 3 * 8025, r.StockValueCents);
            Assert.Equal(r.StockValueCents, _t.Count("SELECT SUM(remaining_qty*cost_cents) FROM batches"));
            Assert.Equal(500, _t.Count("SELECT allowed_discount_pct FROM item_prices ORDER BY id LIMIT 1"));
            _t.Login("assistant").Ok("slips", new { lines = new[] { new { item_id = 1, batch_id = 1, qty = 1, unit_price_cents = 250 } } });
        }

        [Fact] public void Import_rolls_back_everything_and_names_the_line()
        {
            var r = Import.Run(
                Csv("suppliers.csv", "name\nAcme\n"),
                Csv("items.csv", "code,name,selling_price\nP1,One,1.00\nP1,Again,1.00\nP3,Bad,1.005\n"),
                null);
            Assert.False(r.Ok);
            Assert.Contains("items.csv line 3: duplicate item code 'P1'", r.Errors);
            Assert.Contains(r.Errors, e => e.StartsWith("items.csv line 4:"));
            Assert.Equal(0, _t.Count("SELECT COUNT(*) FROM items"));
            Assert.Equal(0, _t.Count("SELECT COUNT(*) FROM suppliers"));
        }
    }
}
