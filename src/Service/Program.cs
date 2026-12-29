using System;
using System.IO;
using System.Threading;
using Madara.Service.Handlers;

namespace Madara.Service
{
    class Program
    {
        static void Main(string[] args)
        {
            if (args.Length > 0 && args[0] == "--bootstrap") { Bootstrap.Run(args); return; }

            // ── config ───────────────────────────────────────────────────────
            string dataDir = Environment.GetEnvironmentVariable("MADARA_DATA")
                          ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "MadaraPOS");
            Directory.CreateDirectory(dataDir);

            string dbPath  = Path.Combine(dataDir, "madara.db");
            string keyFile = Path.Combine(dataDir, "data.key");
            // http://+:5100/ requires admin or netsh urlacl; use localhost for dev, set MADARA_HOST=http://+:5100/ for the Windows Service install
            string host    = Environment.GetEnvironmentVariable("MADARA_HOST") ?? "http://localhost:5100/";

            // ── init ─────────────────────────────────────────────────────────
            Crypto.InitOrGenerate(keyFile);
            Db.Init(dbPath);
            Logger.Info($"Database: {dbPath}");
            Logger.Info($"Key file: {keyFile}");

            // ── routes ───────────────────────────────────────────────────────
            var router = new Router();

            // health
            router.Add("GET",  "/healthz",                        rc => AuthHandler.Health(rc));
            router.Add("GET",  "/api/v1/healthz",                 rc => AuthHandler.Health(rc));

            // auth
            router.Add("POST", "/api/v1/auth/login",              rc => AuthHandler.Login(rc),  200);
            router.Add("POST", "/api/v1/auth/logout",             rc => AuthHandler.Logout(rc), 204);

            // items
            router.Add("GET",  "/api/v1/items/search",            rc => ItemHandler.Search(rc));
            router.Add("GET",  @"/api/v1/items/(?<id>\d+)",       rc => ItemHandler.GetItem(rc));
            router.Add("GET",  @"/api/v1/items/(?<id>\d+)/batches", rc => ItemHandler.GetBatches(rc));

            // slips
            router.Add("POST", "/api/v1/slips",                   rc => SlipHandler.Create(rc),  201);
            router.Add("GET",  @"/api/v1/slips/(?<id>\d+)",       rc => SlipHandler.Get(rc));
            router.Add("GET",  "/api/v1/slips",                   rc => SlipHandler.List(rc));
            router.Add("POST", @"/api/v1/slips/(?<id>\d+)/cancel", rc => SlipHandler.Cancel(rc));
            router.Add("POST", "/internal/slips/expire",          rc => SlipHandler.Expire(rc));

            // bills
            router.Add("POST", "/api/v1/bills",                   rc => BillHandler.Create(rc),   201);
            router.Add("GET",  @"/api/v1/bills/(?<id>\d+)",       rc => BillHandler.Get(rc));
            router.Add("POST", @"/api/v1/bills/(?<id>\d+)/dispense", rc => BillHandler.Dispense(rc));
            router.Add("POST", @"/api/v1/bills/(?<id>\d+)/cancel",   rc => BillHandler.Cancel(rc));

            // shifts
            router.Add("POST", "/api/v1/shifts/open",             rc => ShiftHandler.Open(rc),  201);
            router.Add("POST", @"/api/v1/shifts/(?<id>\d+)/close", rc => ShiftHandler.Close(rc));
            router.Add("GET",  "/api/v1/shifts/current",          rc => ShiftHandler.Current(rc));

            // settings
            router.Add("GET",  "/api/v1/settings",                rc => SettingsHandler.GetAll(rc));
            router.Add("PUT",  @"/api/v1/settings/(?<key>[^/]+)", rc => SettingsHandler.Put(rc));

            // users
            router.Add("GET",  "/api/v1/users",                   rc => UserHandler.List(rc));
            router.Add("POST", "/api/v1/users",                   rc => UserHandler.Create(rc), 201);
            router.Add("PATCH",@"/api/v1/users/(?<id>\d+)",       rc => UserHandler.Patch(rc));

            // prescriptions
            router.Add("POST", "/api/v1/prescriptions",           rc => PrescriptionHandler.Create(rc), 201);
            router.Add("GET",  @"/api/v1/prescriptions/(?<id>\d+)", rc => PrescriptionHandler.Get(rc));

            // grn
            router.Add("POST", "/api/v1/grns",                    rc => GrnHandler.Create(rc),  201);
            router.Add("POST", @"/api/v1/grns/(?<id>\d+)/confirm", rc => GrnHandler.Confirm(rc));

            // reports
            router.Add("GET",  "/api/v1/reports/daily-summary",   rc => ReportHandler.DailySummary(rc));
            router.Add("GET",  "/api/v1/reports/cashier-summary",  rc => ReportHandler.CashierSummary(rc));
            router.Add("GET",  "/api/v1/reports/expiring-batches", rc => ReportHandler.ExpiringBatches(rc));

            // ── start HTTP server ────────────────────────────────────────────
            var server = new HttpServer(host, router);
            server.Start();
            Logger.Info($"Listening on {host}");

            // ── background workers ───────────────────────────────────────────
            var workerCancel = new CancellationTokenSource();

            // slip expiry worker: every 60 s
            ThreadPool.QueueUserWorkItem(_ => SlipExpiryWorker(workerCancel.Token));

            // token purge: every 5 min
            ThreadPool.QueueUserWorkItem(_ => TokenPurgeWorker(workerCancel.Token));

            // ── wait for shutdown ────────────────────────────────────────────
            var done = new ManualResetEventSlim(false);
            Console.CancelKeyPress += (s, e) => { e.Cancel = true; done.Set(); };

            // Service Control Manager sends WM_CLOSE / stdin close: also catch AppDomain event
            AppDomain.CurrentDomain.ProcessExit += (s, e) => done.Set();

            done.Wait();
            Logger.Info("Shutting down…");
            workerCancel.Cancel();
            server.Stop();
        }

        static void SlipExpiryWorker(CancellationToken ct)
        {
            while (!ct.IsCancellationRequested)
            {
                Thread.Sleep(TimeSpan.FromSeconds(60));
                if (ct.IsCancellationRequested) return;
                try
                {
                    using (var conn = Db.Open())
                    {
                        int count = 0;
                        Db.WithImmediate(conn, tx =>
                        {
                            var ids = new System.Collections.Generic.List<int>();
                            using (var cmd = conn.CreateCommand())
                            {
                                cmd.Transaction = tx;
                                cmd.CommandText = "SELECT id FROM slips WHERE status='open' AND expires_at < datetime('now')";
                                using (var r = cmd.ExecuteReader())
                                    while (r.Read()) ids.Add(r.GetInt32(0));
                            }
                            foreach (int sid in ids)
                            {
                                using (var cmd = conn.CreateCommand())
                                {
                                    cmd.Transaction = tx;
                                    cmd.CommandText = "UPDATE slips SET status='expired' WHERE id=@id";
                                    cmd.Parameters.Add(new System.Data.SQLite.SQLiteParameter("@id", sid));
                                    cmd.ExecuteNonQuery();
                                }
                                SlipHandler.ReleaseReservations(conn, tx, sid);
                                count++;
                            }
                        });
                        if (count > 0) Logger.Info($"Expired {count} slips");
                    }
                }
                catch (Exception ex) { Logger.Error("slip expiry: " + ex.Message); }
            }
        }

        static void TokenPurgeWorker(CancellationToken ct)
        {
            while (!ct.IsCancellationRequested)
            {
                Thread.Sleep(TimeSpan.FromMinutes(5));
                if (!ct.IsCancellationRequested) TokenStore.PurgeExpired();
            }
        }
    }
}
