using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using Newtonsoft.Json;

namespace Madara.Service
{
    public class BackupStatus
    {
        [JsonProperty("state")] public string State;          // never | ok | failed
        [JsonProperty("last_run")] public DateTime? LastRun;  // local time
        [JsonProperty("file")] public string File;
        [JsonProperty("uploaded")] public bool Uploaded;
        [JsonProperty("error")] public string Error;
    }

    /// <summary>Nightly online backup (VACUUM INTO) at 01:30, keeping the last 14, with optional rclone upload.</summary>
    public class Backup
    {
        public const int Keep = 14;
        private static readonly TimeSpan RunAt = new TimeSpan(1, 30, 0);
        private readonly string _dir, _statusFile;
        private readonly object _gate = new object();

        public static Backup Current { get; set; }

        public Backup(string dataDir)
        {
            _dir = Path.Combine(dataDir, "backups");
            _statusFile = Path.Combine(dataDir, "backup_status.json");
        }

        public BackupStatus ReadStatus()
        {
            try
            {
                if (System.IO.File.Exists(_statusFile))
                    return JsonConvert.DeserializeObject<BackupStatus>(System.IO.File.ReadAllText(_statusFile));
            }
            catch (Exception ex) { Logger.Error("backup status: " + ex.Message); }
            return new BackupStatus { State = "never" };
        }

        /// <summary>Due once per 01:30 boundary; a failed run is retried after an hour.</summary>
        public static bool IsDue(BackupStatus status, DateTime now)
        {
            DateTime boundary = now.TimeOfDay >= RunAt ? now.Date + RunAt : now.Date.AddDays(-1) + RunAt;
            if (status.LastRun == null || status.LastRun < boundary) return true;
            return status.State == "failed" && now - status.LastRun >= TimeSpan.FromHours(1);
        }

        public void RunIfDue()
        {
            if (IsDue(ReadStatus(), DateTime.Now)) Run();
        }

        public BackupStatus Run()
        {
            lock (_gate)
            {
                var status = new BackupStatus { LastRun = DateTime.Now, State = "failed" };
                try
                {
                    Directory.CreateDirectory(_dir);
                    string file = Path.Combine(_dir, "madara-" + DateTime.Now.ToString("yyyyMMdd-HHmmss-fff", CultureInfo.InvariantCulture) + ".db");
                    string remote;
                    using (var conn = Db.Open())
                    {
                        conn.Exec("VACUUM INTO @f", ("@f", file));
                        remote = Db.GetSetting(conn, "backup_rclone_remote");
                    }
                    status.File = file;
                    foreach (var old in new DirectoryInfo(_dir).GetFiles("madara-*.db").OrderByDescending(f => f.Name).Skip(Keep))
                        old.Delete();
                    if (remote != "")
                    {
                        Upload(file, remote);
                        status.Uploaded = true;
                    }
                    status.State = "ok";
                }
                catch (Exception ex)
                {
                    status.Error = ex.Message;
                    Logger.Error("backup: " + ex.Message);
                }
                System.IO.File.WriteAllText(_statusFile, JsonConvert.SerializeObject(status));
                return status;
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
