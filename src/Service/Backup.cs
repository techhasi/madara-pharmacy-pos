using System;
using System.Collections.Generic;
using System.Data.SQLite;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;

namespace Madara.Service
{
    public class BackupTarget
    {
        [JsonProperty("state")] public string State;                 // ok | failed
        [JsonProperty("last_success")] public DateTime? LastSuccess;  // local time
        [JsonProperty("error")] public string Error;
    }

    public class BackupStatus
    {
        [JsonProperty("state")] public string State;          // never | ok | failed
        [JsonProperty("last_run")] public DateTime? LastRun;  // local time
        [JsonProperty("file")] public string File;
        /// <summary>When the last daily backup was made (local time); hourly and manual ones do not set it.</summary>
        [JsonProperty("last_daily")] public DateTime? LastDaily;
        /// <summary>When the service first ran here; the 2-day warning counts from it until a backup succeeds.</summary>
        [JsonProperty("first_start")] public DateTime? FirstStart;
        [JsonProperty("uploaded")] public bool Uploaded;      // a copy was handed to Google Drive or rclone
        [JsonProperty("error")] public string Error;
        /// <summary>The backup was made but something about it needs attention.</summary>
        [JsonProperty("warning")] public string Warning;
        /// <summary>local, drive, second, rclone; only the configured ones.</summary>
        [JsonProperty("targets")] public Dictionary<string, BackupTarget> Targets = new Dictionary<string, BackupTarget>();
    }

    /// <summary>The unencrypted header of a .mbak file: which data key it needs, and that key under each owner's PIN.</summary>
    public class BackupKeys
    {
        [JsonProperty("key_id")] public string KeyId;
        [JsonProperty("wraps")] public List<OwnerKeyWrap> Wraps = new List<OwnerKeyWrap>();
    }

    /// <summary>
    /// Online backup (VACUUM INTO), compressed and encrypted with the data key. Runs once a day, an hour after the
    /// service starts (at midnight if it stays on), which holds everything up to the end of the previous day. Also
    /// nightly at 01:30 (or at the next start), hourly during opening hours and when the last open shift closes.
    /// See docs/runbooks/restore.md.
    /// </summary>
    public class Backup
    {
        public const int DefaultKeepDays = 30;
        public const string DefaultHours = "07:00-22:00";
        private static readonly TimeSpan NightlyAt = new TimeSpan(1, 30, 0);
        private static readonly TimeSpan Hourly = TimeSpan.FromHours(1), DailyAfterStart = TimeSpan.FromHours(1);
        // .db: unencrypted backups of earlier builds, so they age out too
        private static readonly Regex Name = new Regex(@"^madara-(\d{8})-\d{6}-\d{3}\.(mbak|db)$", RegexOptions.IgnoreCase);
        // MBAK2: magic, header length (4 bytes, little-endian), header JSON, encrypted database. MBAK1 had no header.
        private static readonly byte[] Magic = Encoding.ASCII.GetBytes("MBAK2"), OldMagic = Encoding.ASCII.GetBytes("MBAK1");
        private const int PinTries = 5, MaxHeader = 1 << 20, MaxWraps = 50;
        internal const string NoPinWarning = "this backup cannot be opened with an owner PIN on a new PC - an owner must sign in, then back up again";

        private readonly string _dir, _statusFile;
        private readonly OwnerKeys _ownerKeys;
        private readonly object _gate = new object(), _queue = new object();

        public static Backup Current { get; set; }

        /// <summary>The shop's local time. Replaced in tests.</summary>
        internal Func<DateTime> Clock = () => DateTime.Now;

        /// <summary>
        /// Time since the service started, from a monotonic timer so a changed PC clock does not move the daily
        /// backup. Null (the command line) means no daily backup is scheduled.
        /// </summary>
        internal Func<TimeSpan> Uptime;

        private volatile bool _stopping;

        /// <summary>The last background run; the service waits for it before stopping.</summary>
        internal Task Pending { get; private set; } = Task.CompletedTask;

        public Backup(string dataDir)
        {
            _dir = Path.Combine(dataDir, "backups");
            _statusFile = Path.Combine(dataDir, "backup_status.json");
            _ownerKeys = new OwnerKeys(dataDir);
        }

        public BackupStatus ReadStatus()
        {
            try
            {
                if (System.IO.File.Exists(_statusFile))
                {
                    // a power cut can leave the file empty, which reads as no object at all
                    var read = JsonConvert.DeserializeObject<BackupStatus>(System.IO.File.ReadAllText(_statusFile));
                    if (read != null) return read;
                }
            }
            catch (Exception ex) { Logger.Error("backup status: " + ex.Message); }
            return new BackupStatus { State = "never" };
        }

        private void WriteStatus(BackupStatus status)
            => AtomicFile.Write(_statusFile, Encoding.UTF8.GetBytes(JsonConvert.SerializeObject(status)));

        /// <summary>Records the first start of the service on this data folder.</summary>
        internal void NoteStart()
        {
            lock (_gate)
            {
                var status = ReadStatus();
                if (status.FirstStart != null) return;
                status.FirstStart = Clock();
                WriteStatus(status);
            }
        }

        /// <summary>Deletes what an interrupted backup left behind; .tmp is an unencrypted copy of the database.</summary>
        internal void DeleteUnfinished()
        {
            if (!Directory.Exists(_dir)) return;
            foreach (var file in Directory.GetFiles(_dir, "*.tmp*").Concat(Directory.GetFiles(_dir, "*.part")))
                try { System.IO.File.Delete(file); }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { Logger.Error("backup tidy: " + ex.Message); }
        }

        /// <summary>For the service stop: lets a running backup finish, then removes any unencrypted copy.</summary>
        internal void Stop(TimeSpan timeout)
        {
            _stopping = true;
            var waited = Stopwatch.StartNew();
            Pending.Wait(timeout);                              // the one started by the last shift close
            var left = timeout - waited.Elapsed;
            bool idle = Monitor.TryEnter(_gate, left > TimeSpan.Zero ? left : TimeSpan.Zero);
            try
            {
                if (!idle) Logger.Warn("backup: still running at the service stop");
                DeleteUnfinished();
            }
            finally { if (idle) Monitor.Exit(_gate); }
        }

        /// <summary>
        /// Due once per 01:30 boundary (so a PC that was off catches up at start), hourly inside the
        /// opening hours, and an hour after a failure.
        /// </summary>
        public static bool IsDue(BackupStatus status, DateTime now, string hours = DefaultHours)
        {
            DateTime boundary = now.TimeOfDay >= NightlyAt ? now.Date + NightlyAt : now.Date.AddDays(-1) + NightlyAt;
            // a last run in the future means the PC clock was put back
            if (status.LastRun == null || status.LastRun < boundary || status.LastRun > now) return true;
            if (now - status.LastRun < Hourly) return false;
            if (status.State == "failed") return true;

            var parts = (hours ?? "").Split('-');
            if (parts.Length != 2 || !TimeSpan.TryParse(parts[0], CultureInfo.InvariantCulture, out var from)
                                  || !TimeSpan.TryParse(parts[1], CultureInfo.InvariantCulture, out var to))
                return IsDue(status, now, DefaultHours);
            return now.TimeOfDay >= from && now.TimeOfDay < to;
        }

        /// <summary>Once per calendar day, not before an hour after the start; a failed try waits an hour.</summary>
        public static bool IsDailyDue(BackupStatus status, DateTime now, TimeSpan uptime)
        {
            if (uptime < DailyAfterStart || status.LastDaily?.Date == now.Date) return false;
            return !(status.State == "failed" && status.LastRun <= now && now - status.LastRun < Hourly);
        }

        /// <summary>No backup made on this PC today or yesterday, counted from the first start if none ever was.</summary>
        public static bool IsStale(BackupStatus status, DateTime now)
        {
            BackupTarget local = null;
            status.Targets?.TryGetValue("local", out local);
            return (local?.LastSuccess ?? status.FirstStart)?.Date <= now.Date.AddDays(-2);
        }

        public void RunIfDue()
        {
            lock (_gate)
            {
                if (_stopping) return;
                string hours;
                using (var conn = Db.Open()) hours = Db.GetSetting(conn, "backup_hours", DefaultHours);
                var status = ReadStatus();
                var now = Clock();
                bool daily = Uptime != null && IsDailyDue(status, now, Uptime());
                if (daily || IsDue(status, now, hours)) Run(daily);
            }
        }

        /// <summary>Backs up without making the caller wait, for the close of the last shift.</summary>
        public void RunInBackground()
        {
            lock (_queue)
                Pending = Pending.ContinueWith(_ =>
                {
                    try { Run(); }
                    catch (Exception ex) { Logger.Error("backup: " + ex.Message); }
                }, TaskScheduler.Default);
        }

        public BackupStatus Run(bool daily = false)
        {
            lock (_gate)
            {
                var now = Clock();
                var before = ReadStatus();
                var status = new BackupStatus { LastRun = now, State = "failed", LastDaily = before.LastDaily, FirstStart = before.FirstStart,
                                                Targets = before.Targets ?? new Dictionary<string, BackupTarget>() };
                var errors = new List<string>();
                string drive = "", second = "", remote = "", file = null;
                int keep = DefaultKeepDays;

                Attempt(status, errors, "local", () =>
                {
                    Directory.CreateDirectory(_dir);
                    // left behind if the power went during a backup; .tmp is an unencrypted copy
                    DeleteUnfinished();

                    string target = Path.Combine(_dir, "madara-" + now.ToString("yyyyMMdd-HHmmss-fff", CultureInfo.InvariantCulture) + ".mbak");
                    string plain = target + ".tmp";
                    try
                    {
                        BackupKeys keys;
                        using (var conn = Db.Open())
                        {
                            drive = Db.GetSetting(conn, "backup_drive_folder").Trim();
                            second = Db.GetSetting(conn, "backup_second_folder").Trim();
                            remote = Db.GetSetting(conn, "backup_rclone_remote");
                            keep = Math.Max(1, Db.GetIntSetting(conn, "backup_keep_days", DefaultKeepDays));
                            conn.Exec("PRAGMA cache_size=-2000");   // the copy reads each page once; a large cache only costs memory
                            conn.Exec("VACUUM INTO @f", ("@f", plain));
                            keys = new BackupKeys { KeyId = Crypto.KeyId };
                            // a backup without PINs is still far better than none
                            try { keys.Wraps = _ownerKeys.ForBackup(conn); }
                            catch (Exception ex) { Logger.Warn("owner keys: " + ex.Message); }
                        }
                        if (keys.Wraps.Count == 0)
                        {
                            status.Warning = NoPinWarning;
                            Logger.Warn("backup: " + NoPinWarning);
                        }
                        WriteEncrypted(plain, target, keys);
                    }
                    finally { System.IO.File.Delete(plain); }
                    status.File = file = target;
                    Prune(_dir, keep, target);
                });

                if (file != null)
                {
                    if (daily) status.LastDaily = now;
                    Offsite(status, errors, "drive", drive, () => CopyTo(drive, file, now));
                    Offsite(status, errors, "second", second, () => CopyTo(second, file, now));
                    Offsite(status, errors, "rclone", remote, () => Upload(file, remote));
                }

                status.Uploaded = file != null && new[] { "drive", "rclone" }.Any(n => status.Targets.TryGetValue(n, out var t) && t.State == "ok");
                status.State = errors.Count == 0 ? "ok" : "failed";
                status.Error = errors.Count == 0 ? null : string.Join("; ", errors);
                WriteStatus(status);
                return status;
            }
        }

        private static void Offsite(BackupStatus status, List<string> errors, string name, string setting, Action copy)
        {
            if (setting == "") status.Targets.Remove(name);
            else Attempt(status, errors, name, copy);
        }

        private static void Attempt(BackupStatus status, List<string> errors, string name, Action work)
        {
            if (!status.Targets.TryGetValue(name, out var target)) status.Targets[name] = target = new BackupTarget();
            try
            {
                work();
                target.State = "ok";
                target.Error = null;
                target.LastSuccess = status.LastRun;
            }
            catch (Exception ex)
            {
                target.State = "failed";
                target.Error = ex.Message;
                errors.Add(name + ": " + ex.Message);
                Logger.Error($"backup ({name}): {ex.Message}");
            }
        }

        /// <summary>Copies into folder\yyyy-MM. The folder itself must exist: a mistyped path must not look like success.</summary>
        private static void CopyTo(string folder, string file, DateTime now)
        {
            if (!Directory.Exists(folder)) throw new DirectoryNotFoundException("folder not found: " + folder);
            string month = Path.Combine(folder, now.ToString("yyyy-MM", CultureInfo.InvariantCulture));
            Directory.CreateDirectory(month);
            string target = Path.Combine(month, Path.GetFileName(file));
            System.IO.File.Copy(file, target + ".part", true);
            System.IO.File.Delete(target);
            System.IO.File.Move(target + ".part", target);      // the sync program never sees half a file
            try
            {
                // here no day is ever removed, only the extra copies within older days
                Prune(Directory.GetDirectories(folder, "????-??").SelectMany(Directory.GetFiles), int.MaxValue, target);
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { Logger.Error("backup tidy: " + ex.Message); }
        }

        private static void Prune(string dir, int keepDays, string written) => Prune(Directory.GetFiles(dir), keepDays, written);

        /// <summary>
        /// Keeps the newest <paramref name="keepDays"/> days that have a backup: every copy of the two newest,
        /// the last copy of each older one. Days are counted from the files, so a long closure deletes nothing extra.
        /// The file just written and the newest by file time always stay: after the clock is put back their names are old.
        /// </summary>
        private static void Prune(IEnumerable<string> files, int keepDays, string written)
        {
            files = files.ToList();
            var newest = files.Where(f => Name.IsMatch(System.IO.Path.GetFileName(f)))
                              .OrderByDescending(System.IO.File.GetLastWriteTimeUtc).FirstOrDefault();
            var stays = new HashSet<string>(new[] { written, newest }.Select(System.IO.Path.GetFileName), StringComparer.OrdinalIgnoreCase);
            var days = files.Select(f => (Path: f, Match: Name.Match(System.IO.Path.GetFileName(f))))
                            .Where(f => f.Match.Success)
                            .GroupBy(f => f.Match.Groups[1].Value)
                            .OrderByDescending(g => g.Key, StringComparer.Ordinal).ToList();
            for (int i = 0; i < days.Count; i++)
            {
                var newestFirst = days[i].OrderByDescending(f => System.IO.Path.GetFileName(f.Path), StringComparer.Ordinal);
                foreach (var old in newestFirst.Skip(i >= keepDays ? 0 : i >= 2 ? 1 : int.MaxValue))
                    if (!stays.Contains(System.IO.Path.GetFileName(old.Path))) System.IO.File.Delete(old.Path);
            }
        }

        /// <summary>Streamed from end to end, so memory does not grow with the database (a 32-bit PC has little to spare).</summary>
        private static void WriteEncrypted(string plain, string target, BackupKeys keys)
        {
            using (var output = System.IO.File.Create(target + ".part"))
            {
                output.Write(Magic, 0, Magic.Length);
                var header = Encoding.UTF8.GetBytes(JsonConvert.SerializeObject(keys));
                output.Write(BitConverter.GetBytes(header.Length), 0, 4);
                output.Write(header, 0, header.Length);
                Crypto.EncryptTo(output, sealedStream =>
                {
                    using (var zip = new GZipStream(sealedStream, CompressionLevel.Optimal, true))
                    using (var source = System.IO.File.OpenRead(plain))
                        source.CopyTo(zip);
                });
                output.Flush(true);
            }
            System.IO.File.Move(target + ".part", target);
        }

        /// <summary>
        /// Reads the header of a backup file and returns where the encrypted database starts. A header that cannot
        /// be read gives no wraps; the data key may still open the rest.
        /// </summary>
        private static long Parse(Stream source, string file, out BackupKeys keys)
        {
            keys = new BackupKeys();
            var head = new byte[Magic.Length + 4];
            int got = Read(source, head);
            var magic = head.Take(Math.Min(got, Magic.Length)).ToArray();
            if (magic.SequenceEqual(OldMagic)) return OldMagic.Length;
            int start = head.Length;
            int length = magic.SequenceEqual(Magic) && got == start ? BitConverter.ToInt32(head, Magic.Length) : -1;
            if (length < 0 || length > MaxHeader || length > source.Length - start)
                throw new InvalidDataException("not a Madara backup file (.mbak): " + file);
            var header = new byte[length];
            Read(source, header);
            try
            {
                var read = JsonConvert.DeserializeObject<BackupKeys>(Encoding.UTF8.GetString(header));
                if (read?.Wraps != null)
                {
                    read.Wraps = read.Wraps.Where(w => w != null).Take(MaxWraps).ToList();
                    keys = read;
                }
            }
            catch (JsonException) { }
            return start + length;
        }

        private static int Read(Stream source, byte[] into)
        {
            int done = 0, n;
            while (done < into.Length && (n = source.Read(into, done, into.Length - done)) > 0) done += n;
            return done;
        }

        internal static BackupKeys ReadKeys(string file)
        {
            using (var source = System.IO.File.OpenRead(file))
            {
                Parse(source, file, out var keys);
                return keys;
            }
        }

        /// <summary>Asks for an owner's PIN until one opens a wrap. <paramref name="askPin"/> gets the tries left.</summary>
        private static void AdoptFromPin(List<OwnerKeyWrap> wraps, Func<int, string> askPin)
        {
            for (int left = PinTries; left > 0; left--)
            {
                string pin = askPin(left);
                if (pin == null) break;
                byte[] key = OwnerKeys.Unwrap(wraps, pin);
                if (key == null) continue;
                Crypto.Adopt(key);
                Array.Clear(key, 0, key.Length);
                return;
            }
            throw new InvalidOperationException("wrong PIN, the backup was not opened; nothing was changed");
        }

        /// <summary>
        /// Replaces the database with the one in a backup file. The service must be stopped.
        /// Returns where the previous database was kept, or null if there was none.
        /// If this PC's data key cannot open the file, <paramref name="askPin"/> is used to recover the key from it.
        /// </summary>
        public static string Restore(string dataDir, string backupFile, Func<int, string> askPin = null)
        {
            if (!System.IO.File.Exists(backupFile)) throw new FileNotFoundException("backup file not found: " + backupFile);
            using (ServiceHost.LockData(dataDir))
            using (var source = System.IO.File.OpenRead(backupFile))   // stays open: what was checked is what is read
            {
                long start = Parse(source, backupFile, out var keys);
                string key = Path.Combine(dataDir, "data.key");
                // never make a new key here: it could not read the backup and would hide that the real one is missing
                bool loaded = Crypto.TryLoad(key), recovered = false;
                const string Damaged = "cannot decrypt: the backup file is damaged";
                if (!(loaded && Crypto.Authentic(source, start)))
                {
                    if (loaded && keys.KeyId == Crypto.KeyId) throw new InvalidDataException(Damaged);
                    if (keys.Wraps.Count == 0 || askPin == null)
                    {
                        if (!System.IO.File.Exists(key)) throw new InvalidOperationException("no data key on this PC; run --import-key first");
                        throw new InvalidDataException("cannot decrypt: the file is damaged, or this PC has a different data key (--import-key)");
                    }
                    AdoptFromPin(keys.Wraps, askPin);
                    if (!Crypto.Authentic(source, start)) throw new InvalidDataException(Damaged);
                    recovered = true;
                }

                string db = Path.Combine(dataDir, "madara.db"), temp = db + ".restore-tmp";
                try
                {
                    try
                    {
                        using (var plain = Crypto.DecryptFrom(source, start))
                        using (var zip = new GZipStream(plain, CompressionMode.Decompress))
                        using (var output = System.IO.File.Create(temp))
                            zip.CopyTo(output);
                    }
                    catch (CryptographicException) { throw new InvalidDataException(Damaged); }
                    Verify(temp);
                    HoldMessages(temp);
                    if (System.IO.File.Exists(db))       // fails if a command-line tool still has it open
                        using (System.IO.File.Open(db, FileMode.Open, FileAccess.Read, FileShare.None)) { }

                    string stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss-fff", CultureInfo.InvariantCulture);
                    string aside = Path.Combine(dataDir, "madara-" + stamp + ".db.before-restore");
                    var moved = new List<string>();
                    bool placed = false, keyTouched = false;
                    byte[] oldKey = null;
                    try
                    {
                        // the -wal file holds recent sales and must travel with its database, never stay beside the new one
                        foreach (string part in new[] { "", "-wal", "-shm", "-journal" })
                            if (System.IO.File.Exists(db + part))
                            {
                                System.IO.File.Move(db + part, aside + part);
                                moved.Add(part);
                            }
                        System.IO.File.Move(temp, db);
                        placed = true;
                        if (recovered)
                        {
                            // the previous database may only be readable with the previous key
                            if (System.IO.File.Exists(key))
                            {
                                oldKey = System.IO.File.ReadAllBytes(key);
                                System.IO.File.Copy(key, key + "." + stamp + ".before-restore");
                            }
                            keyTouched = true;
                            Crypto.SaveKey(key);
                        }
                    }
                    catch (Exception failure)
                    {
                        try
                        {
                            try { if (keyTouched) PutBackKey(key, oldKey); }
                            finally
                            {
                                if (placed) System.IO.File.Delete(db);
                                foreach (string part in moved) System.IO.File.Move(aside + part, db + part);
                            }
                        }
                        catch (Exception undo)
                        {
                            throw new InvalidOperationException($"{failure.Message}. Undoing the restore also failed ({undo.Message}): " +
                                $"do not start the service; the previous database is {aside} and the previous key data.key.{stamp}.before-restore");
                        }
                        throw;
                    }
                    // so that the next backup opens with the same PINs even before an owner signs in
                    if (keys.Wraps.Count > 0)
                        try
                        {
                            using (var conn = new SQLiteConnection(new SQLiteConnectionStringBuilder { DataSource = db, FailIfMissing = true }.ToString()))
                            {
                                conn.Open();
                                new OwnerKeys(dataDir).Adopt(conn, keys.Wraps);
                            }
                        }
                        catch (Exception ex)
                        {
                            // the restore itself is done: saying it failed would be untrue
                            Logger.Warn("restored, but the owner PINs for later backups were not saved; an owner must sign in before " +
                                        "the next backup (" + ex.Message + ")");
                        }
                    return moved.Contains("") ? aside : null;
                }
                finally { System.IO.File.Delete(temp); }
            }
        }

        private static void PutBackKey(string key, byte[] old)
        {
            if (old == null) System.IO.File.Delete(key);
            else if (!System.IO.File.ReadAllBytes(key).SequenceEqual(old)) AtomicFile.Write(key, old, hidden: true);
        }

        /// <summary>
        /// A message waiting in a backup may have been sent since, so none goes without the owner's word. One caught
        /// mid-send is held with the rest.
        /// </summary>
        private static void HoldMessages(string db)
        {
            using (var conn = new SQLiteConnection(new SQLiteConnectionStringBuilder { DataSource = db, FailIfMissing = true }.ToString()))
            {
                conn.Open();
                if (conn.Long("SELECT COUNT(*) FROM sqlite_master WHERE type='table' AND name='outbox_messages'") == 0) return;
                conn.Exec("UPDATE outbox_messages SET status='queued', last_error='interrupted, may have been sent' WHERE status='sending'");
                Messaging.Outbox.HoldWaiting(conn);
            }
        }

        private static void Verify(string db)
        {
            using (var conn = new SQLiteConnection(new SQLiteConnectionStringBuilder { DataSource = db, FailIfMissing = true }.ToString()))
            {
                conn.Open();
                string check = conn.Text("PRAGMA integrity_check");
                if (check != "ok") throw new InvalidDataException("the backup failed the integrity check: " + check);
                if (conn.Long("PRAGMA user_version") < 1) throw new InvalidDataException("the backup holds no Madara database");
            }
        }

        private static void Upload(string file, string remote)
        {
            var info = new ProcessStartInfo
            {
                FileName = Environment.GetEnvironmentVariable("MADARA_RCLONE") ?? "rclone.exe",
                Arguments = $"copy \"{file}\" \"{remote}\"",
                UseShellExecute = false,
                CreateNoWindow = true
            };
            using (var p = Process.Start(info))
            {
                if (!p.WaitForExit(10 * 60 * 1000)) { p.Kill(); throw new TimeoutException("upload timed out"); }
                if (p.ExitCode != 0) throw new IOException("rclone exit code " + p.ExitCode);
            }
        }
    }
}
