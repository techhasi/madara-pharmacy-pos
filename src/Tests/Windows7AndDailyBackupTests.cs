using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Madara.Client;
using Madara.Client.Views;
using Madara.Service;
using Xunit;

namespace Madara.Tests
{
    public sealed class Windows7Tests
    {
        [Fact] public void Dpi_call_that_Windows_does_not_have_is_no_error()
        {
            Assert.False(Madara.Client.Program.MakeDpiAware(() => throw new EntryPointNotFoundException()));
            Assert.False(Madara.Client.Program.MakeDpiAware(() => throw new DllNotFoundException()));
            Assert.True(Madara.Client.Program.MakeDpiAware(() => true));
        }

        [Fact] public void Tls_1_2_is_asked_for()
        {
            ServiceHost.RequireTls12();
            Assert.True(ServicePointManager.SecurityProtocol.HasFlag(SecurityProtocolType.Tls12));
        }

        [Fact] public void Both_SQLite_native_libraries_are_built()
        {
            // the service's own output is what gets installed; it is built beside the tests, in the same configuration
            string config = new DirectoryInfo(AppDomain.CurrentDomain.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar)).Parent.Name;
            string output = Path.Combine(Root(), "src", "Service", "bin", config, "net48");
            foreach (var bits in new[] { "x86", "x64" })
                Assert.True(File.Exists(Path.Combine(output, bits, "SQLite.Interop.dll")), bits);
        }

        /// <summary>Cmdlets, operators and switches that came after PowerShell 2.0.</summary>
        private static readonly string[] NewerThan2 =
        {
            "-CimInstance", "Invoke-CimMethod", "Invoke-WebRequest", "Invoke-RestMethod", "ConvertTo-Json", "ConvertFrom-Json",
            @"\$PSScriptRoot", @"\[ordered\]", @"\[pscustomobject\]", "Get-FileHash",
            @"(?<![\w-])-(not)?in(?![\w-])", @"::new(?![\w-])", @"(?<![\w-])-File(?![\w-])", @"(?<![\w-])-Raw(?![\w-])"
        };

        private static bool Newer(string script, string pattern) => Regex.IsMatch(script, pattern, RegexOptions.IgnoreCase);

        [Theory]
        [InlineData("if ($a -in $b) { }")]
        [InlineData("[Text.StringBuilder]::new()")]
        [InlineData("Get-ChildItem $dir -File")]
        [InlineData("Get-Content $path -Raw")]
        public void Newer_syntax_is_noticed(string line) => Assert.Contains(NewerThan2, p => Newer(line, p));

        /// <summary>Windows 7 comes with PowerShell 2.0.</summary>
        [Fact] public void Scripts_use_nothing_newer_than_PowerShell_2()
        {
            var scripts = Directory.GetFiles(Path.Combine(Root(), "infra"), "*.ps1", SearchOption.AllDirectories)
                                   .Where(f => Path.GetFileName(f) != "start-demo.ps1").ToList();
            Assert.NotEmpty(scripts);
            foreach (var script in scripts)
                foreach (var newer in NewerThan2)
                    Assert.False(Newer(File.ReadAllText(script), newer), Path.GetFileName(script) + " uses " + newer);
        }

        private static string Root([CallerFilePath] string here = "") => Path.GetFullPath(Path.Combine(Path.GetDirectoryName(here), "..", ".."));
    }

    /// <summary>Owner decision of OQ-48: the daily backup, one hour after the system starts.</summary>
    public sealed class DailyBackupTests : IDisposable
    {
        private readonly TestService _t = new TestService();
        private DateTime _now = new DateTime(2026, 3, 10, 23, 0, 0);    // outside the hourly backups
        private string BackupDir => Path.Combine(_t.DataDir, "backups");
        public void Dispose() => _t.Dispose();

        // a backup made earlier the same night, so that the 01:30 and hourly rules stay quiet
        private Backup Started()
        {
            var backup = new Backup(_t.DataDir) { Clock = () => _now };
            var start = _now;
            backup.Uptime = () => _now - start;
            return backup;
        }

        private int Count() => Directory.Exists(BackupDir) ? Directory.GetFiles(BackupDir, "*.mbak").Length : 0;

        private void At(Backup backup, int day, int hour, int minute)
        {
            _now = new DateTime(2026, 3, day, hour, minute, 0);
            backup.RunIfDue();
        }

        [Fact] public void Runs_an_hour_after_the_start_once_a_day_also_over_a_restart()
        {
            new Backup(_t.DataDir) { Clock = () => _now }.Run();         // the closing backup: not the daily one
            var backup = Started();
            At(backup, 10, 23, 59);
            Assert.Null(backup.ReadStatus().LastDaily);

            _now = new DateTime(2026, 3, 11, 8, 0, 0);                   // switched on the next morning
            backup = Started();
            backup.Run();                                                // keeps the hourly rule quiet until 09:00
            At(backup, 11, 8, 59);
            Assert.Null(backup.ReadStatus().LastDaily);
            At(backup, 11, 9, 0);
            Assert.Equal(new DateTime(2026, 3, 11, 9, 0, 0), backup.ReadStatus().LastDaily);

            _now = new DateTime(2026, 3, 11, 12, 0, 0);                  // restarted the same day
            backup = Started();
            At(backup, 11, 13, 30);                                      // an hourly one may run, the daily does not
            Assert.Equal(new DateTime(2026, 3, 11, 9, 0, 0), backup.ReadStatus().LastDaily);
        }

        [Fact] public void A_missed_day_is_made_up_an_hour_after_the_next_start()
        {
            var backup = Started();
            At(backup, 11, 0, 0);
            Assert.Equal(11, backup.ReadStatus().LastDaily.Value.Day);

            _now = new DateTime(2026, 3, 14, 23, 0, 0);
            backup = Started();
            At(backup, 14, 23, 59);
            Assert.Equal(11, backup.ReadStatus().LastDaily.Value.Day);
            At(backup, 15, 0, 0);
            Assert.Equal(15, backup.ReadStatus().LastDaily.Value.Day);
        }

        [Theory]
        [InlineData("2026-03-10 09:00", "2026-03-10 08:01", null, "never", null, false)]
        [InlineData("2026-03-10 09:00", "2026-03-10 08:00", null, "never", null, true)]
        [InlineData("2026-03-10 09:00", "2026-03-10 07:00", "2026-03-10 00:00", "ok", "2026-03-10 00:00", false)]
        [InlineData("2026-03-10 09:00", "2026-03-09 07:00", "2026-03-09 09:00", "ok", "2026-03-09 09:00", true)]
        [InlineData("2026-03-10 09:00", "2026-03-10 07:00", null, "failed", "2026-03-10 08:30", false)]
        [InlineData("2026-03-10 09:30", "2026-03-10 07:00", null, "failed", "2026-03-10 08:30", true)]
        public void Daily_rule(string now, string started, string daily, string state, string lastRun, bool due)
        {
            DateTime? Time(string s) => s == null ? (DateTime?)null : DateTime.Parse(s);
            var status = new BackupStatus { State = state, LastDaily = Time(daily), LastRun = Time(lastRun) };
            Assert.Equal(due, Backup.IsDailyDue(status, DateTime.Parse(now), DateTime.Parse(now) - DateTime.Parse(started)));
        }

        [Fact] public void Thirty_days_are_kept_unless_set_otherwise()
        {
            Assert.Equal(30, _t.Count("SELECT value FROM settings WHERE key='backup_keep_days'"));
            Directory.CreateDirectory(BackupDir);
            for (var day = new DateTime(2026, 1, 1); day <= new DateTime(2026, 2, 4); day = day.AddDays(1))
                File.WriteAllText(Path.Combine(BackupDir, $"madara-{day:yyyyMMdd}-090000-000.mbak"), "old");

            Assert.Equal("ok", new Backup(_t.DataDir) { Clock = () => _now }.Run().State);
            Assert.Equal(30, Count());
            Assert.False(File.Exists(Path.Combine(BackupDir, "madara-20260106-090000-000.mbak")));
            Assert.True(File.Exists(Path.Combine(BackupDir, "madara-20260107-090000-000.mbak")));
        }

        [Theory]
        [InlineData("")]
        [InlineData("\0\0\0\0")]
        [InlineData("null")]
        [InlineData("{\"state\":\"o")]
        public void An_empty_or_damaged_status_file_reads_as_never(string content)
        {
            File.WriteAllText(Path.Combine(_t.DataDir, "backup_status.json"), content);
            Assert.Equal("never", Backup.Current.ReadStatus().State);
            var owner = _t.Login("owner");
            Assert.Equal(200, owner.Get("reports/dashboard").Status);
            Assert.Equal("never", (string)owner.Get("backup/status").Body["state"]);
            Assert.Equal("ok", (string)owner.Ok("backup/run")["state"]);
        }

        [Fact] public void With_the_clock_put_back_the_new_backup_and_the_newest_file_stay()
        {
            Directory.CreateDirectory(BackupDir);
            string Old(string day, int hoursAhead)
            {
                string path = Path.Combine(BackupDir, $"madara-{day}-090000-000.mbak");
                File.WriteAllText(path, "old");
                File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddHours(hoursAhead));
                return path;
            }
            string newestByTime = Old("20200101", 1), gone = Old("20200102", -5);
            Old("20300101", -4);
            Old("20300102", -3);
            _t.Sql("UPDATE settings SET value='2' WHERE key='backup_keep_days'");

            var status = new Backup(_t.DataDir) { Clock = () => _now }.Run();
            Assert.True(File.Exists(status.File));
            Assert.True(File.Exists(newestByTime));
            Assert.False(File.Exists(gone));
        }

        [Fact] public void A_failed_daily_backup_is_tried_again_an_hour_later()
        {
            var backup = Started();
            File.WriteAllText(BackupDir, "in the way");                 // the folder cannot be made
            At(backup, 11, 0, 0);
            Assert.Equal("failed", backup.ReadStatus().State);
            File.Delete(BackupDir);
            At(backup, 11, 0, 59);
            Assert.Equal(0, Count());
            At(backup, 11, 1, 0);
            Assert.Equal(1, Count());
            Assert.Equal(_now, backup.ReadStatus().LastDaily);
        }

        [Fact] public void The_running_service_schedules_the_daily_backup()
        {
            _t.Stop();
            using (var host = new ServiceHost())
            {
                host.Start(_t.DataDir, _t.Url + "/");
                Assert.NotNull(Backup.Current.Uptime);
                Assert.InRange(Backup.Current.Uptime(), TimeSpan.Zero, TimeSpan.FromMinutes(1));
            }
        }

        [Fact] public void Unfinished_copies_are_removed_at_the_start()
        {
            Directory.CreateDirectory(BackupDir);
            string plain = Path.Combine(BackupDir, "madara-20260101-090000-000.mbak.tmp");
            File.WriteAllText(plain, "plain");
            _t.Restart();
            Assert.False(File.Exists(plain));
        }

        [Fact] public void Stopping_waits_for_a_running_backup()
        {
            using (var entered = new ManualResetEventSlim())
            using (var release = new ManualResetEventSlim())
            {
                Backup.Current.Clock = () => { entered.Set(); release.Wait(10000); return _now; };
                var running = Task.Run(() => Backup.Current.Run());
                Assert.True(entered.Wait(10000));
                var stop = Task.Run(() => _t.Stop());
                Assert.False(stop.Wait(500));
                release.Set();
                Assert.True(stop.Wait(20000));
                Assert.Equal("ok", running.Result.State);
                Assert.Empty(Directory.GetFiles(BackupDir, "*.tmp*"));
            }
        }

        [Theory]
        [InlineData(null, 30)]
        [InlineData(1, 14)]                                             // the owner chose 14: it stays
        public void The_old_default_of_14_days_becomes_30(int? changedBy, int expected)
        {
            _t.Sql($"UPDATE settings SET value='14', updated_by={changedBy?.ToString() ?? "NULL"} WHERE key='backup_keep_days'");
            _t.Restart();
            Assert.Equal(expected, _t.Count("SELECT value FROM settings WHERE key='backup_keep_days'"));
        }

        [Fact] public void Dashboard_warns_after_two_days_without_a_backup()
        {
            var owner = _t.Login("owner");
            _now = DateTime.Now;
            Backup.Current.Clock = () => _now;
            bool Stale() => (bool)owner.Get("reports/dashboard").Body["backup_stale"];

            Assert.False(Stale());                       // a new shop with no backup yet
            _now = DateTime.Now.AddDays(2);
            Assert.True(Stale());                        // still none, two days on
            File.WriteAllText(BackupDir, "in the way");
            Assert.Equal("failed", Backup.Current.Run().State);
            Assert.True(Stale());                        // tries that failed do not count
            File.Delete(BackupDir);
            Backup.Current.Run();
            Assert.False(Stale());
            _now = _now.AddDays(1);
            Assert.False(Stale());
            _now = _now.AddDays(1);
            Assert.True(Stale());
        }
    }

    public partial class UiTests
    {
        [Fact] public void Settings_shows_the_last_backup() => Sta(async () =>
        {
            var settings = new SettingsView(await SignIn("owner", "O1"));
            Host(settings);
            await settings.LoadData();
            settings.Sections.Single(b => b.Text == "Backup").PerformClick();
            Assert.Equal("Last backup: never", settings.LastBackup.Text);
            Assert.NotNull(settings.LastBackup.Parent);

            Backup.Current.Clock = () => new DateTime(2026, 3, 10, 9, 5, 0);
            Backup.Current.Run();
            await settings.LoadData();
            Assert.Equal("Last backup: 2026-03-10 09:05", settings.LastBackup.Text);
        });
    }
}
