using System;
using System.Data.SQLite;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Threading;
using Madara.Service;
using Xunit;

namespace Madara.Tests
{
    /// <summary>
    /// QP-14: the backup is written and restored as a stream. The file is unchanged, so these check it against the
    /// whole-array encryption of earlier builds in both directions, and that memory does not follow the database.
    /// </summary>
    public class BackupStreamingTests : IDisposable
    {
        private readonly TestService _t = new TestService();

        public void Dispose() => _t.Dispose();

        private string BackUp()
        {
            var run = Backup.Current.Run();
            Assert.Equal("ok", run.State);
            return run.File;
        }

        private static long Count(string db, string table)
        {
            using (var conn = new SQLiteConnection($"Data Source={db}"))
            {
                conn.Open();
                return Db.Long(conn, "SELECT COUNT(*) FROM " + table);
            }
        }

        /// <summary>Where the encrypted part starts: magic, then (MBAK2) the header length and the header.</summary>
        private static int SealedStart(byte[] file) => 9 + BitConverter.ToInt32(file, 5);

        private byte[] Gzip(byte[] plain)
        {
            var buffer = new MemoryStream();
            using (var zip = new GZipStream(buffer, CompressionLevel.Optimal, true)) zip.Write(plain, 0, plain.Length);
            return buffer.ToArray();
        }

        [Fact] public void A_streamed_backup_is_read_by_the_decryption_of_earlier_builds()
        {
            _t.Stock();
            var file = File.ReadAllBytes(BackUp());
            Assert.Equal("MBAK2", Encoding.ASCII.GetString(file, 0, 5));
            var body = new byte[file.Length - SealedStart(file)];
            Buffer.BlockCopy(file, SealedStart(file), body, 0, body.Length);

            string db = Path.Combine(_t.DataDir, "opened.db");
            using (var zip = new GZipStream(new MemoryStream(Crypto.DecryptBytes(body)), CompressionMode.Decompress))
            using (var output = File.Create(db))
                zip.CopyTo(output);
            Assert.Equal(1, Count(db, "items"));
        }

        [Theory]
        [InlineData("MBAK1")]
        [InlineData("MBAK2")]
        public void A_backup_made_by_an_earlier_build_still_restores(string magic)
        {
            _t.Stock();
            string copy = Path.Combine(_t.DataDir, "copy.db"), file = Path.Combine(_t.DataDir, "old.mbak");
            using (var conn = Db.Open()) conn.Exec("VACUUM INTO @f", ("@f", copy));
            using (var output = File.Create(file))
            {
                var head = Encoding.ASCII.GetBytes(magic);
                output.Write(head, 0, head.Length);
                if (magic == "MBAK2")
                {
                    var header = Encoding.UTF8.GetBytes("{\"key_id\":\"" + Crypto.KeyId + "\",\"wraps\":[]}");
                    output.Write(BitConverter.GetBytes(header.Length), 0, 4);
                    output.Write(header, 0, header.Length);
                }
                var sealedBytes = Crypto.EncryptBytes(Gzip(File.ReadAllBytes(copy)));
                output.Write(sealedBytes, 0, sealedBytes.Length);
            }
            _t.Stock();
            _t.Stop();
            Backup.Restore(_t.DataDir, file);
            _t.Restart();
            Assert.Equal(1, _t.Count("SELECT COUNT(*) FROM items"));
        }

        [Theory]
        [InlineData(1)]     // the last byte of the tag never reached the disk
        [InlineData(33)]    // cut inside the encrypted data
        [InlineData(-1)]    // only the header was written
        public void A_cut_short_backup_is_refused_and_the_database_is_left_alone(int missing)
        {
            _t.Stock();
            string file = BackUp();
            var bytes = File.ReadAllBytes(file);
            var cut = new byte[missing < 0 ? SealedStart(bytes) : bytes.Length - missing];
            Buffer.BlockCopy(bytes, 0, cut, 0, cut.Length);
            File.WriteAllBytes(file, cut);
            _t.Stock();
            _t.Stop();
            Assert.Throws<InvalidDataException>(() => Backup.Restore(_t.DataDir, file));
            _t.Restart();
            Assert.Equal(2, _t.Count("SELECT COUNT(*) FROM items"));
            Assert.Empty(Directory.GetFiles(_t.DataDir, "*.restore-tmp"));
            Assert.Empty(Directory.GetFiles(_t.DataDir, "*.before-restore"));
        }

        /// <summary>How far private memory rose above where it started, sampled while the work ran.</summary>
        private static long PeakRise(Action work)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
            using (var me = Process.GetCurrentProcess())
            using (var done = new ManualResetEventSlim())
            {
                long start = me.PrivateMemorySize64, peak = start;
                var sampler = new Thread(() =>
                {
                    do
                    {
                        me.Refresh();
                        peak = Math.Max(peak, me.PrivateMemorySize64);
                    }
                    while (!done.Wait(5));
                });
                sampler.Start();
                try { work(); }
                finally { done.Set(); sampler.Join(); }
                return peak - start;
            }
        }

        [Fact] public void Backup_and_restore_of_a_large_database_stay_under_60_MB()
        {
            _t.Stock();
            // 150 MB that does not compress: holding it even once would break the ceiling
            using (var conn = Db.Open())
            {
                conn.Exec("CREATE TABLE bulk(b BLOB)");
                conn.Exec("WITH RECURSIVE n(i) AS (SELECT 1 UNION ALL SELECT i+1 FROM n WHERE i<150) INSERT INTO bulk SELECT randomblob(1048576) FROM n");
            }

            string file = null;
            long backing = PeakRise(() => file = BackUp());
            Assert.True(new FileInfo(file).Length > 150L << 20);
            Assert.True(backing < 60L << 20, $"backup used {backing >> 20} MB");

            _t.Stop();
            long restoring = PeakRise(() => Backup.Restore(_t.DataDir, file));
            Assert.True(restoring < 60L << 20, $"restore used {restoring >> 20} MB");
            _t.Restart();
            Assert.Equal(150, _t.Count("SELECT COUNT(*) FROM bulk"));
        }
    }
}
