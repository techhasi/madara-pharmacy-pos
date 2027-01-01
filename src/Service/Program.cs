using System;
using System.IO;
using System.Linq;
using System.ServiceProcess;
using System.Threading;
using Newtonsoft.Json;

namespace Madara.Service
{
    class Program
    {
        private const string Usage = @"MadaraService [--host http://+:5100/]           run (console, or as a Windows service)
MadaraService --bootstrap <username> <pin>        create the first owner
MadaraService --seed-demo [--days 90]             sample data, empty database only
MadaraService --import [--suppliers f.csv] [--items f.csv] [--batches f.csv]
MadaraService --backup                            back up the database now
MadaraService --unlock <username>                 end a user's sign-in lock (at the main PC; docs/runbooks/owner-locked-out.md)
MadaraService --restore <backupfile>              replace the database from a backup (service stopped);
                                                  asks an owner's PIN if this PC's data key cannot open it
MadaraService --migrate                           upgrade the database to this build (service stopped)
MadaraService --export-key <file>                 optional: save the data key under a passphrase
MadaraService --import-key <file>                 restore it on a new PC";

        static int Main(string[] args)
        {
            string command = args.Length > 0 ? args[0] : "";
            switch (command)
            {
                case "--bootstrap": Bootstrap.Run(args); return 0;
                case "--seed-demo": return DemoData.Run(args);
                case "--import": return RunImport(args);
                case "--backup":
                    ServiceHost.OpenData(ServiceHost.DefaultDataDir);
                    var status = new Backup(ServiceHost.DefaultDataDir).Run();
                    Console.WriteLine(JsonConvert.SerializeObject(status, Formatting.Indented));
                    return status.State == "ok" ? 0 : 1;
                case "--unlock" when args.Length == 2:
                    return Offline(() =>
                    {
                        // never make an empty database because MADARA_DATA points at the wrong folder
                        if (!File.Exists(Path.Combine(ServiceHost.DefaultDataDir, "madara.db")))
                            throw new InvalidOperationException("No database in " + ServiceHost.DefaultDataDir);
                        ServiceHost.OpenData(ServiceHost.DefaultDataDir);
                        using (var conn = Db.Open())
                            if (!Credentials.Unlock(conn, args[1])) throw new InvalidOperationException("No user named " + args[1]);
                        Console.WriteLine(args[1] + " is unlocked. Sign in now.");
                    });
                case "--restore" when args.Length == 2:
                    return Offline(() =>
                    {
                        string kept = Backup.Restore(ServiceHost.DefaultDataDir, args[1], left =>
                        {
                            if (left < 5) Console.WriteLine($"Wrong PIN. Tries left: {left}");
                            return ReadSecret("Owner PIN: ");
                        });
                        Console.WriteLine("Restored from " + args[1]);
                        if (kept != null) Console.WriteLine("The previous database is kept as " + kept);
                    });
                case "--migrate":
                    return Offline(() =>
                    {
                        using (ServiceHost.LockData(ServiceHost.DefaultDataDir)) ServiceHost.OpenData(ServiceHost.DefaultDataDir);
                        using (var conn = Db.Open()) Console.WriteLine("Database version " + conn.Long("PRAGMA user_version"));
                    });
                case "--export-key" when args.Length == 2:
                    ServiceHost.OpenData(ServiceHost.DefaultDataDir);
                    Crypto.ExportKey(args[1], ReadSecret("Passphrase (8+ characters): "));
                    Console.WriteLine("Key saved. Keep it and the passphrase apart from the backups.");
                    return 0;
                case "--import-key" when args.Length == 2:
                    Crypto.ImportKey(args[1], ReadSecret("Passphrase: "), Path.Combine(ServiceHost.DefaultDataDir, "data.key"));
                    Console.WriteLine("Key restored.");
                    return 0;
            }
            if (command != "" && command != "--host") { Console.WriteLine(Usage); return command == "--help" ? 0 : 1; }

            // localhost needs no admin rights; the installer passes --host http://+:5100/ for the LAN
            string host = Option(args, "--host") ?? Environment.GetEnvironmentVariable("MADARA_HOST") ?? "http://localhost:5100/";

            if (!Environment.UserInteractive)
            {
                ServiceBase.Run(new PosService(host));
                return 0;
            }

            using (var service = new ServiceHost())
            {
                service.Start(ServiceHost.DefaultDataDir, host);
                var done = new ManualResetEventSlim(false);
                Console.CancelKeyPress += (s, e) => { e.Cancel = true; done.Set(); };
                done.Wait();
                Logger.Info("Shutting down");
            }
            return 0;
        }

        /// <summary>A maintenance command: the reason for a failure and exit code 1, for the scripts.</summary>
        private static int Offline(Action work)
        {
            try { work(); return 0; }
            catch (Exception ex)
            {
                Console.Error.WriteLine("Failed: " + ex.Message);
                return 1;
            }
        }

        private static string Option(string[] args, string name)
        {
            int i = Array.IndexOf(args, name);
            return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
        }

        private static int RunImport(string[] args)
        {
            string suppliers = Option(args, "--suppliers"), items = Option(args, "--items"), batches = Option(args, "--batches");
            if (suppliers == null && items == null && batches == null) { Console.WriteLine(Usage); return 1; }
            ServiceHost.OpenData(ServiceHost.DefaultDataDir);
            var report = Import.Run(suppliers, items, batches);
            string json = JsonConvert.SerializeObject(report, Formatting.Indented);
            File.WriteAllText("migration_report.json", json);
            Console.WriteLine(json);
            return report.Ok ? 0 : 1;
        }

        private static string ReadSecret(string prompt)
        {
            Console.Write(prompt);
            if (Console.IsInputRedirected) return Console.ReadLine();
            var sb = new System.Text.StringBuilder();
            ConsoleKeyInfo k;
            while ((k = Console.ReadKey(true)).Key != ConsoleKey.Enter)
                if (k.Key == ConsoleKey.Backspace) { if (sb.Length > 0) sb.Length--; }
                else sb.Append(k.KeyChar);
            Console.WriteLine();
            return sb.ToString();
        }
    }

    public class PosService : ServiceBase
    {
        private readonly string _host;
        private ServiceHost _service;

        public PosService(string host)
        {
            ServiceName = "MadaraPOS";
            _host = host;
        }

        protected override void OnStart(string[] args)
        {
            _service = new ServiceHost();
            _service.Start(ServiceHost.DefaultDataDir, _host);
        }

        protected override void OnStop() => _service?.Dispose();
    }
}
