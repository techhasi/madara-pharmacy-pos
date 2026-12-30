using System;
using System.Collections.Generic;
using System.Data.SQLite;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using Newtonsoft.Json;

namespace Madara.Service
{
    /// <summary>The data key encrypted under one owner's PIN.</summary>
    public class OwnerKeyWrap
    {
        [JsonProperty("user_id")] public int UserId;
        [JsonProperty("key_id")] public string KeyId;          // which data key is inside
        [JsonProperty("salt")] public byte[] Salt;
        [JsonProperty("iterations")] public int Iterations;
        [JsonProperty("wrapped_key")] public byte[] WrappedKey;
        [JsonProperty("created_at")] public string CreatedAt;
        /// <summary>Tells whether the PIN changed since; kept on the main PC only, never put in a backup.</summary>
        [JsonProperty("pin_tag", NullValueHandling = NullValueHandling.Ignore)] public string PinTag;
    }

    /// <summary>
    /// One wrapped copy of the data key per active owner, in owner_keys.json in the data folder. Every backup carries
    /// them, so a backup and an owner's PIN are enough on a new PC. The PIN itself is never stored or logged.
    /// A short PIN can be guessed by anyone who has a backup file; the slow derivation only delays that.
    /// </summary>
    public class OwnerKeys
    {
        private const int TargetMilliseconds = 750, MinIterations = 300000;
        /// <summary>Also the most a backup file may ask for, so a damaged one cannot stall a restore for hours.</summary>
        internal const int MaxIterations = 10000000;
        private static readonly object Gate = new object();
        private static readonly Lazy<int> Calibrated = new Lazy<int>(Calibrate);

        /// <summary>Set by the tests to keep them fast.</summary>
        internal static int? FixedIterations;

        public static OwnerKeys Current { get; set; }

        private readonly string _file;
        public OwnerKeys(string dataDir) { _file = Path.Combine(dataDir, "owner_keys.json"); }

        internal static int Iterations => FixedIterations ?? Calibrated.Value;

        /// <summary>The count that makes one derivation take about three quarters of a second on this PC.</summary>
        internal static int Calibrate()
        {
            const int sample = 100000;
            var salt = new byte[16];
            Derive("000000", salt, 1000);                  // first use loads the algorithm
            var watch = Stopwatch.StartNew();
            Derive("000000", salt, sample);
            double count = sample * TargetMilliseconds / Math.Max(1.0, watch.Elapsed.TotalMilliseconds);
            return (int)Math.Max(MinIterations, Math.Min(MaxIterations, count));
        }

        /// <summary>
        /// PBKDF2-HMAC-SHA256 by Windows itself. .NET Framework's own is many times slower, which would mean fewer
        /// iterations for the same wait and so less work for someone guessing PINs with faster code.
        /// </summary>
        internal static byte[] Derive(string pin, byte[] salt, int iterations)
        {
            byte[] password = Encoding.UTF8.GetBytes(pin), key = new byte[32];
            IntPtr sha = IntPtr.Zero;
            try
            {
                Check(BCryptOpenAlgorithmProvider(out sha, "SHA256", null, 8));       // 8: use it as HMAC
                Check(BCryptDeriveKeyPBKDF2(sha, password, password.Length, salt, salt.Length, (ulong)iterations, key, key.Length, 0));
                return key;
            }
            finally
            {
                Array.Clear(password, 0, password.Length);
                if (sha != IntPtr.Zero) BCryptCloseAlgorithmProvider(sha, 0);
            }
        }

        private static void Check(int status)
        {
            if (status != 0) throw new CryptographicException("key derivation failed, status 0x" + status.ToString("X8"));
        }

        [DllImport("bcrypt.dll", CharSet = CharSet.Unicode)]
        private static extern int BCryptOpenAlgorithmProvider(out IntPtr algorithm, string id, string implementation, int flags);
        [DllImport("bcrypt.dll")]
        private static extern int BCryptDeriveKeyPBKDF2(IntPtr algorithm, byte[] password, int passwordLength, byte[] salt,
            int saltLength, ulong iterations, byte[] key, int keyLength, int flags);
        [DllImport("bcrypt.dll")]
        private static extern int BCryptCloseAlgorithmProvider(IntPtr algorithm, int flags);

        /// <summary>
        /// Throws if the file is there but cannot be read: an empty list in its place would let the next write drop
        /// every other owner's wrap.
        /// </summary>
        public List<OwnerKeyWrap> Load()
        {
            lock (Gate)
                for (int attempt = 1; ; attempt++)
                {
                    try
                    {
                        var wraps = JsonConvert.DeserializeObject<List<OwnerKeyWrap>>(File.ReadAllText(_file))
                                    ?? throw new JsonSerializationException("owner_keys.json is empty");
                        return wraps.Where(w => w != null).ToList();
                    }
                    catch (Exception ex) when (ex is FileNotFoundException || ex is DirectoryNotFoundException)
                    {
                        return new List<OwnerKeyWrap>();
                    }
                    catch (Exception ex) when ((ex is IOException || ex is UnauthorizedAccessException) && attempt < 5)
                    {
                        Thread.Sleep(100);
                    }
                }
        }

        /// <summary>Load, but a damaged file (not one that is merely busy) is kept aside and started again.</summary>
        private List<OwnerKeyWrap> LoadForChange()
        {
            try { return Load(); }
            catch (JsonException ex)
            {
                File.Copy(_file, _file + ".unreadable", true);
                Logger.Warn("owner keys: the file is damaged and was kept as owner_keys.json.unreadable; " +
                            "every owner must sign in again (" + ex.Message + ")");
                return new List<OwnerKeyWrap>();
            }
        }

        private void Save(List<OwnerKeyWrap> wraps)
            => AtomicFile.Write(_file, Encoding.UTF8.GetBytes(JsonConvert.SerializeObject(wraps)));

        /// <summary>
        /// Call when an owner's PIN is known: at sign-in and when it is set. Does nothing if the wrap is current.
        /// A failure is logged and never stops the sign-in.
        /// </summary>
        public void Refresh(SQLiteConnection conn, int userId, string pin, string pinHash)
        {
            try
            {
                string tag = Tag(pinHash), keyId = Crypto.KeyId;
                lock (Gate)
                    if (LoadForChange().Any(w => w.UserId == userId && w.KeyId == keyId && w.PinTag == tag)) return;

                var salt = Crypto.Random(16);
                int iterations = Iterations;
                byte[] kek = Derive(pin, salt, iterations);
                var wrap = new OwnerKeyWrap
                {
                    UserId = userId, KeyId = keyId, Salt = salt, Iterations = iterations,
                    WrappedKey = Crypto.WrapKey(kek), CreatedAt = DateTime.UtcNow.ToString("o"), PinTag = tag
                };
                Array.Clear(kek, 0, kek.Length);
                lock (Gate)
                {
                    // the PIN or the role may have changed while this one was being derived
                    if (conn.Text("SELECT pin_hash FROM users WHERE id=@id AND role='owner' AND active=1", ("@id", userId)) != pinHash) return;
                    var wraps = LoadForChange();
                    wraps.RemoveAll(w => w.UserId == userId);
                    wraps.Add(wrap);
                    Save(wraps);
                }
            }
            catch (Exception ex)
            {
                Logger.Warn($"owner keys: the PIN of user {userId} could not be added, so new backups cannot be opened with it; " +
                            "it is tried again at the next sign-in (" + ex.Message + ")");
            }
        }

        public void Remove(int userId)
        {
            try
            {
                lock (Gate)
                {
                    var wraps = LoadForChange();
                    if (wraps.RemoveAll(w => w.UserId == userId) > 0) Save(wraps);
                }
            }
            catch (Exception ex)
            {
                // ForBackup checks role and PIN again, so what stays behind is not put into a backup
                Logger.Warn($"owner keys: the old entry of user {userId} could not be removed; it is left out of backups ({ex.Message})");
            }
        }

        /// <summary>What a backup carries: the wraps of the present data key, for active owners and their present PIN.</summary>
        public List<OwnerKeyWrap> ForBackup(SQLiteConnection conn)
        {
            var tags = OwnerTags(conn);
            string keyId = Crypto.KeyId;
            var wraps = Load().Where(w => w.KeyId == keyId && tags.TryGetValue(w.UserId, out var tag) && tag == w.PinTag).ToList();
            foreach (var w in wraps) w.PinTag = null;
            return wraps;
        }

        /// <summary>Keeps the wraps of a restored backup, matched to the owners in the restored database.</summary>
        public void Adopt(SQLiteConnection restored, List<OwnerKeyWrap> wraps)
        {
            var tags = OwnerTags(restored);
            var kept = wraps.Where(w => tags.ContainsKey(w.UserId)).ToList();
            foreach (var w in kept) w.PinTag = tags[w.UserId];
            lock (Gate) Save(kept);
        }

        private static Dictionary<int, string> OwnerTags(SQLiteConnection conn)
            => conn.Rows("SELECT id,pin_hash FROM users WHERE role='owner' AND active=1", r => (Id: r.Int(0), Hash: r.Str(1)))
                   .ToDictionary(o => o.Id, o => Tag(o.Hash));

        /// <summary>The data key if the PIN opens any of the wraps, else null. The caller clears it after use.</summary>
        public static byte[] Unwrap(IEnumerable<OwnerKeyWrap> wraps, string pin)
        {
            foreach (var w in wraps)
            {
                if (w?.Salt == null || w.WrappedKey == null || w.Iterations < 1 || w.Iterations > MaxIterations) continue;
                byte[] kek = Derive(pin, w.Salt, w.Iterations);
                try { return Crypto.UnwrapKey(w.WrappedKey, kek); }
                catch (CryptographicException) { }
                finally { Array.Clear(kek, 0, kek.Length); }
            }
            return null;
        }

        private static string Tag(string pinHash)
        {
            using (var sha = SHA256.Create()) return Convert.ToBase64String(sha.ComputeHash(Encoding.UTF8.GetBytes(pinHash)));
        }
    }
}
