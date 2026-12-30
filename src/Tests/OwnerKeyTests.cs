using System;
using System.Data.SQLite;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Madara.Service;
using Newtonsoft.Json.Linq;
using Xunit;

namespace Madara.Tests
{
    /// <summary>Owner rule of 2026-12-30: a backup is opened with an owner's PIN.</summary>
    public sealed class OwnerKeyTests : IDisposable
    {
        private readonly TestService _t = new TestService();
        public void Dispose() => _t.Dispose();

        private OwnerKeyWrap[] Wraps() => new OwnerKeys(_t.DataDir).Load().ToArray();
        private string BackUp() => (string)_t.Login("owner").Ok("backup/run")["file"];
        private string NewPc() => Path.Combine(_t.DataDir, "new-pc-" + Guid.NewGuid().ToString("N"));

        private void Patch(Session by, int id, object change)
            => Assert.Equal(200, by.Send("PATCH", "/api/v1/users/" + id, change).Status);

        /// <summary>Puts another PC's key in use, so only the recovered one can read the data.</summary>
        private void ForgetKey() => Crypto.InitOrGenerate(Path.Combine(NewPc(), "data.key"));

        [Fact] public void Only_owners_get_a_wrap_and_it_follows_pin_and_role()
        {
            foreach (var role in new[] { "assistant", "preparer", "cashier", "pharmacist" }) _t.Login(role);
            Assert.Empty(Wraps());

            var owner = _t.Login("owner");
            var first = Assert.Single(Wraps());
            Assert.Equal(owner.UserId, first.UserId);
            _t.Login("owner");
            Assert.Equal(first.Salt, Assert.Single(Wraps()).Salt);      // unchanged PIN: not derived again

            int second = (int)owner.Ok("users", new { username = "partner", role = "owner", pin = "246810" })["id"];
            Assert.Equal(2, Wraps().Length);                            // made when the owner is created
            Patch(owner, second, new { pin = "135791" });
            var wraps = Wraps();
            Assert.Null(OwnerKeys.Unwrap(wraps, "246810"));
            Assert.NotNull(OwnerKeys.Unwrap(wraps, "135791"));

            Patch(owner, second, new { active = false });
            Assert.Equal(owner.UserId, Assert.Single(Wraps()).UserId);
            Patch(owner, second, new { active = true });
            _t.Login("partner", pin: "135791");
            Assert.Equal(2, Wraps().Length);
            Patch(owner, second, new { role = "cashier" });
            Assert.Equal(owner.UserId, Assert.Single(Wraps()).UserId);
        }

        [Fact] public void Backup_carries_the_wraps_and_opens_on_a_new_pc_with_the_owner_pin()
        {
            _t.Stock();
            var secret = Crypto.Encrypt("patient");
            string file = BackUp();
            var keys = Backup.ReadKeys(file);
            var wrap = Assert.Single(keys.Wraps);
            Assert.Equal(1000, wrap.Iterations);
            Assert.Null(wrap.PinTag);
            _t.Stop();

            // a fresh install: one folder with nothing, one where the service already made its own key
            foreach (bool installed in new[] { false, true })
            {
                string pc = NewPc();
                if (installed) ServiceHost.OpenData(pc); else ForgetKey();
                int asked = 0;
                string kept = Backup.Restore(pc, file, _ => ++asked == 1 ? "9999" : "1111");
                Assert.Equal(2, asked);
                Assert.Equal(installed, kept != null);
                Assert.Equal(installed ? 1 : 0, Directory.GetFiles(pc, "data.key.*.before-restore").Length);

                ForgetKey();
                ServiceHost.OpenData(pc);
                Assert.Equal("patient", Crypto.Decrypt(secret));
                using (var conn = Db.Open()) Assert.Equal(1, conn.Long("SELECT COUNT(*) FROM items"));
                Assert.Single(new OwnerKeys(pc).Load());                 // the next backup opens with the same PIN
            }
        }

        [Theory]
        [InlineData("9999")]
        [InlineData("4444")]        // the cashier's PIN
        public void Wrong_or_non_owner_pin_is_refused_after_five_tries(string pin)
        {
            _t.Login("cashier");
            string file = BackUp();
            _t.Stop();
            ForgetKey();
            string pc = NewPc();
            int asked = 0;
            var error = Assert.Throws<InvalidOperationException>(() => Backup.Restore(pc, file, _ => { asked++; return pin; }));
            Assert.Contains("wrong PIN", error.Message);
            Assert.Equal(5, asked);
            Assert.False(File.Exists(Path.Combine(pc, "data.key")));
            Assert.False(File.Exists(Path.Combine(pc, "madara.db")));
        }

        [Fact] public void Old_backup_keeps_the_pin_of_its_day()
        {
            string old = BackUp();
            var owner = _t.Login("owner");
            Patch(owner, owner.UserId, new { pin = "778899" });
            string later = (string)_t.Login("owner", pin: "778899").Ok("backup/run")["file"];
            _t.Stop();
            ForgetKey();

            Assert.Throws<InvalidOperationException>(() => Backup.Restore(NewPc(), old, _ => "778899"));
            Assert.Throws<InvalidOperationException>(() => Backup.Restore(NewPc(), later, _ => "1111"));
            ForgetKey();
            Backup.Restore(NewPc(), old, _ => "1111");
            ForgetKey();
            Backup.Restore(NewPc(), later, _ => "778899");
        }

        [Fact] public void Same_pc_restores_without_asking_for_a_pin()
        {
            string file = BackUp();
            _t.Stop();
            Backup.Restore(_t.DataDir, file, _ => throw new InvalidOperationException("asked"));
        }

        private string KeysFile => Path.Combine(_t.DataDir, "owner_keys.json");
        private string Log => File.ReadAllText(Path.Combine(_t.DataDir, "service.log"));

        private static byte[] Header(string file, out byte[] rest)
        {
            var bytes = File.ReadAllBytes(file);
            int length = BitConverter.ToInt32(bytes, 5);
            rest = bytes.Skip(9 + length).ToArray();
            return bytes.Skip(9).Take(length).ToArray();
        }

        private int AddOwner(Session by, string name, string pin)
            => (int)by.Ok("users", new { username = name, role = "owner", pin })["id"];

        [Fact] public void Neither_the_wrap_file_nor_a_backup_holds_the_pin()
        {
            const string pin = "739184";
            AddOwner(_t.Login("owner"), "partner", pin);
            var fields = new[] { "created_at", "iterations", "key_id", "salt", "user_id", "wrapped_key" };
            var stored = JArray.Parse(File.ReadAllText(KeysFile));
            var sent = (JArray)JObject.Parse(Encoding.UTF8.GetString(Header(BackUp(), out _)))["wraps"];
            Assert.Equal(2, sent.Count);
            foreach (JObject wrap in stored) Assert.Equal(fields.Concat(new[] { "pin_tag" }).OrderBy(n => n, StringComparer.Ordinal), Names(wrap));
            foreach (JObject wrap in sent) Assert.Equal(fields, Names(wrap));

            var bytes = Encoding.ASCII.GetBytes(pin);
            string all = stored.ToString() + sent;
            using (var sha = SHA256.Create())
                foreach (var form in new[] { pin, Convert.ToBase64String(bytes), Convert.ToBase64String(sha.ComputeHash(bytes)),
                                             BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-", "").ToLowerInvariant() })
                    Assert.DoesNotContain(form, all);
        }

        private static string[] Names(JObject o) => o.Properties().Select(p => p.Name).OrderBy(n => n, StringComparer.Ordinal).ToArray();

        [Fact] public void Backup_without_any_owner_pin_succeeds_with_a_warning()
        {
            var first = Backup.Current.Run();                  // nobody has signed in yet
            Assert.Equal("ok", first.State);
            Assert.Equal(Backup.NoPinWarning, first.Warning);
            Assert.Equal(Backup.NoPinWarning, (string)_t.Login("cashier").Get("backup/status").Body["warning"]);
            Assert.Contains("[WRN", Log);
            Assert.Null((string)_t.Login("owner").Ok("backup/run")["warning"]);
        }

        [Fact] public void Busy_wrap_file_loses_nothing_and_an_old_pin_stays_out_of_backups()
        {
            var owner = _t.Login("owner");
            int partner = AddOwner(owner, "partner", "246810");
            var before = File.ReadAllText(KeysFile);

            using (File.Open(KeysFile, FileMode.Open, FileAccess.Read, FileShare.None))    // cannot even be read
            {
                Assert.ThrowsAny<IOException>(() => new OwnerKeys(_t.DataDir).Load());
                _t.Login("owner");                                                          // the sign-in still works
            }
            Assert.Equal(before, File.ReadAllText(KeysFile));

            using (File.Open(KeysFile, FileMode.Open, FileAccess.Read, FileShare.Read))     // readable, not replaceable
                Patch(owner, partner, new { pin = "135791" });
            Assert.Equal(before, File.ReadAllText(KeysFile));
            Assert.Contains("could not be removed", Log);
            Assert.Equal(owner.UserId, Assert.Single(Backup.ReadKeys(BackUp()).Wraps).UserId);

            _t.Login("partner", pin: "135791");
            Assert.Equal(2, Backup.ReadKeys(BackUp()).Wraps.Count);
        }

        [Fact] public void Failed_key_write_puts_database_and_key_back()
        {
            _t.Stock();
            string file = BackUp();
            _t.Stop();
            string pc = NewPc();
            ServiceHost.OpenData(pc);
            SQLiteConnection.ClearAllPools();
            string key = Path.Combine(pc, "data.key");
            var oldKey = File.ReadAllBytes(key);

            using (File.Open(key, FileMode.Open, FileAccess.Read, FileShare.Read))
                Assert.ThrowsAny<Exception>(() => Backup.Restore(pc, file, _ => "1111"));
            Assert.Equal(oldKey, File.ReadAllBytes(key));
            Assert.Empty(Directory.GetFiles(pc, "*.db.before-restore"));
            ServiceHost.OpenData(pc);
            using (var conn = Db.Open()) Assert.Equal(0, conn.Long("SELECT COUNT(*) FROM items"));
        }

        [Fact] public void Restore_succeeds_with_a_warning_if_the_wraps_cannot_be_saved()
        {
            _t.Stock();
            string file = BackUp();
            _t.Stop();
            ForgetKey();
            string pc = NewPc();
            Directory.CreateDirectory(Path.Combine(pc, "owner_keys.json"));       // a folder in the way of the file
            Backup.Restore(pc, file, _ => "1111");
            Assert.True(File.Exists(Path.Combine(pc, "madara.db")));
            Assert.True(File.Exists(Path.Combine(pc, "data.key")));
            Assert.Contains("restored, but the owner PINs", Log);
        }

        [Fact] public void Backup_of_an_earlier_build_still_restores()
        {
            _t.Stock();
            Header(BackUp(), out var sealedBytes);
            string old = Path.Combine(_t.DataDir, "old.mbak");
            File.WriteAllBytes(old, Encoding.ASCII.GetBytes("MBAK1").Concat(sealedBytes).ToArray());
            _t.Stock();
            _t.Stop();
            Assert.Contains("--import-key", Assert.Throws<InvalidOperationException>(() => Backup.Restore(NewPc(), old, _ => "1111")).Message);
            Backup.Restore(_t.DataDir, old);
            _t.Restart();
            Assert.Equal(1, _t.Count("SELECT COUNT(*) FROM items"));
        }

        [Fact] public void Header_wrap_count_is_capped_and_empty_entries_are_skipped()
        {
            var wraps = new JArray(Enumerable.Range(0, 120).Select(i => i % 2 == 0 ? (JToken)JValue.CreateNull() : new JObject { ["user_id"] = i }));
            var header = Encoding.UTF8.GetBytes(new JObject { ["key_id"] = "x", ["wraps"] = wraps }.ToString());
            string file = Path.Combine(_t.DataDir, "crafted.mbak");
            File.WriteAllBytes(file, Encoding.ASCII.GetBytes("MBAK2").Concat(BitConverter.GetBytes(header.Length)).Concat(header).ToArray());
            var read = Backup.ReadKeys(file).Wraps;
            Assert.Equal(50, read.Count);
            Assert.DoesNotContain(null, read);
            Assert.Null(OwnerKeys.Unwrap(new OwnerKeyWrap[] { null }, "1111"));
        }

        [Fact] public void Derivation_is_slow_but_bounded()
        {
            int count = OwnerKeys.Calibrate();
            Assert.InRange(count, 300000, OwnerKeys.MaxIterations);
            using (var managed = new Rfc2898DeriveBytes("123456", new byte[16], 1000, HashAlgorithmName.SHA256))
                Assert.Equal(managed.GetBytes(32), OwnerKeys.Derive("123456", new byte[16], 1000));   // plain PBKDF2-HMAC-SHA256
            var wrap = new OwnerKeyWrap { Salt = new byte[16], Iterations = count, WrappedKey = new byte[96] };
            var watch = Stopwatch.StartNew();
            Assert.Null(OwnerKeys.Unwrap(new[] { wrap }, "123456"));
            Assert.InRange(watch.Elapsed.TotalSeconds, 0.1, 10);      // wide: a busy build PC
            wrap.Iterations = int.MaxValue;                            // a damaged header must not stall the restore
            Assert.Null(OwnerKeys.Unwrap(new[] { wrap }, "123456"));
        }
    }
}
