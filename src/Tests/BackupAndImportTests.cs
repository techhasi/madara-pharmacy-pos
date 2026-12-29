using System;
using System.Data.SQLite;
using System.IO;
using Madara.Service;
using Xunit;

namespace Madara.Tests
{
    public sealed class BackupAndImportTests : IDisposable
    {
        private readonly TestService _t = new TestService();
        public void Dispose() => _t.Dispose();

        [Fact] public void Backup_is_a_readable_copy_and_keeps_fourteen()
        {
            _t.Stock();
            var owner = _t.Login("owner");
            string dir = Path.Combine(_t.DataDir, "backups");
            Directory.CreateDirectory(dir);
            for (int i = 1; i <= 20; i++) File.WriteAllText(Path.Combine(dir, $"madara-20200101-0000{i:00}-000.db"), "old");

            var run = owner.Ok("backup/run");
            Assert.Equal("ok", (string)run["state"]);
            Assert.Equal(14, Directory.GetFiles(dir, "*.db").Length);
            using (var copy = new SQLiteConnection($"Data Source={(string)run["file"]};Read Only=True"))
            {
                copy.Open();
                Assert.Equal(1L, Db.Long(copy, "SELECT COUNT(*) FROM items"));
            }
            Assert.Equal("ok", (string)owner.Get("reports/daily-summary").Body["backup_status"]["state"]);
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
