using System;
using System.IO;
using System.Threading;
using Madara.Service.Handlers;

namespace Madara.Service
{
    /// <summary>The running service: database, routes, listener and background workers.</summary>
    public sealed class ServiceHost : IDisposable
    {
        private HttpServer _server;
        private Timer _expiry, _purge, _backup, _outbox;
        private FileStream _lock;
        private Backup _backups;

        public static string DefaultDataDir => Environment.GetEnvironmentVariable("MADARA_DATA") ?? ProgramDataDir;

        /// <summary>Where the shop's own data lives when MADARA_DATA is not set.</summary>
        public static string ProgramDataDir =>
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "MadaraPOS");

        /// <summary>Opens the data key and database. Also used by the command-line tools.</summary>
        public static void OpenData(string dataDir)
        {
            Directory.CreateDirectory(dataDir);
            Crypto.InitOrGenerate(Path.Combine(dataDir, "data.key"));
            OwnerKeys.Current = new OwnerKeys(dataDir);
            Db.Init(Path.Combine(dataDir, "madara.db"));
        }

        /// <summary>Held while the service runs, so --restore and --migrate cannot work underneath it.</summary>
        public static FileStream LockData(string dataDir)
        {
            Directory.CreateDirectory(dataDir);
            try { return new FileStream(Path.Combine(dataDir, "service.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
            catch (IOException) { throw new InvalidOperationException("The Madara service is running on this data folder. Stop it first."); }
        }

        public void Start(string dataDir, string prefix, bool workers = true)
        {
            RequireTls12();
            _lock = LockData(dataDir);
            OpenData(dataDir);
            RefusalLog.Reset();
            Logger.ToFile(Path.Combine(dataDir, "service.log"));
            Backup.Current = _backups = new Backup(dataDir);

            Guard("backup start", () => { _backups.DeleteUnfinished(); _backups.NoteStart(); });
            Guard("interrupted messages", Messaging.Outbox.FailInterrupted);
            Guard("SMS settings", () => { using (var conn = Db.Open()) SmsHandler.ApplyProvider(conn); });

            _server = new HttpServer(prefix, BuildRoutes());
            _server.Start();
            Logger.Info($"Listening on {prefix}, data in {dataDir}");

            if (!workers) return;
            var minute = TimeSpan.FromSeconds(60);
            var since = System.Diagnostics.Stopwatch.StartNew();
            _backups.Uptime = () => since.Elapsed;
            _expiry = new Timer(_ => Guard("slip expiry", () =>
            {
                int n = SlipHandler.ExpireDue();
                if (n > 0) Logger.Info($"Expired {n} slips");
                WriteRefusals(false);
            }), null, TimeSpan.FromSeconds(5), minute);
            _purge = new Timer(_ => Guard("token purge", TokenStore.PurgeExpired), null, TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(5));
            _backup = new Timer(_ => Guard("backup", Backup.Current.RunIfDue), null, TimeSpan.FromSeconds(30), minute);
            _outbox = new Timer(_ => Guard("messages", () => Messaging.Outbox.ProcessDue()), null, TimeSpan.FromSeconds(20), minute);
        }

        /// <summary>Windows 7 offers only TLS 1.0 to .NET unless 1.2 is asked for; any HTTPS sender needs it.</summary>
        internal static void RequireTls12() => System.Net.ServicePointManager.SecurityProtocol |= System.Net.SecurityProtocolType.Tls12;

        private static void Guard(string what, Action work)
        {
            try { work(); }
            catch (Exception ex) { Logger.Error(what + ": " + ex.Message); }
        }

        public void Dispose()
        {
            if (_server != null) Guard("refusals", () => WriteRefusals(true));
            _expiry?.Dispose();
            _purge?.Dispose();
            _backup?.Dispose();
            _outbox?.Dispose();
            _server?.Stop();
            _server = null;
            Guard("backup stop", () => _backups?.Stop(TimeSpan.FromSeconds(20)));
            _lock?.Dispose();
        }

        private static void WriteRefusals(bool now)
        {
            using (var conn = Db.Open()) RefusalLog.Flush(conn, now);
        }

        private static Router BuildRoutes()
        {
            var r = new Router();
            r.Add("GET", "/healthz", AuthHandler.Health);
            r.Add("GET", "/api/v1/healthz", AuthHandler.Health);
            r.Add("POST", "/api/v1/auth/login", AuthHandler.Login);
            r.Add("POST", "/api/v1/auth/logout", AuthHandler.Logout, 204);

            r.Add("GET", "/api/v1/items/search", ItemHandler.Search);
            r.Add("GET", @"/api/v1/items/(?<id>\d+)", ItemHandler.GetItem);
            r.Add("GET", @"/api/v1/items/(?<id>\d+)/batches", ItemHandler.GetBatches);
            r.Add("GET", "/api/v1/items", ItemHandler.List);
            r.Add("POST", "/api/v1/items", ItemHandler.Create, 201);
            r.Add("GET", @"/api/v1/items/(?<id>\d+)/details", ItemHandler.Details);
            r.Add("PUT", @"/api/v1/items/(?<id>\d+)", ItemHandler.Update);
            r.Add("GET", "/api/v1/stock-adjustments", StockAdjustmentHandler.List);
            r.Add("POST", "/api/v1/stock-adjustments", StockAdjustmentHandler.Create, 201);
            r.Add("POST", "/api/v1/free-stock", FreeStockHandler.Receive, 201);
            r.Add("GET", "/api/v1/reports/dashboard", DashboardHandler.Get);
            r.Add("GET", "/api/v1/suppliers", ItemHandler.ListSuppliers);
            r.Add("POST", "/api/v1/suppliers", ItemHandler.CreateSupplier, 201);

            r.Add("POST", "/api/v1/slips", SlipHandler.Create, 201);
            r.Add("GET", @"/api/v1/slips/(?<id>\d+)", SlipHandler.Get);
            r.Add("GET", "/api/v1/slips", SlipHandler.List);
            r.Add("POST", @"/api/v1/slips/(?<id>\d+)/cancel", SlipHandler.Cancel);
            r.Add("POST", "/internal/slips/expire", SlipHandler.Expire);

            r.Add("POST", "/api/v1/bills", BillHandler.Create, 201);
            r.Add("GET", "/api/v1/bills", BillHandler.Find);
            r.Add("GET", @"/api/v1/bills/(?<id>\d+)", BillHandler.Get);
            r.Add("POST", @"/api/v1/bills/(?<id>\d+)/dispense", BillHandler.Dispense);
            r.Add("POST", @"/api/v1/bills/(?<id>\d+)/cancel", BillHandler.Cancel);
            r.Add("POST", @"/api/v1/bills/(?<id>\d+)/reprint", BillHandler.Reprinted);
            r.Add("POST", "/api/v1/print-log", PrintLogHandler.Post);
            r.Add("POST", "/api/v1/credit-notes", CreditNoteHandler.Create, 201);
            r.Add("GET", "/api/v1/credit-notes", CreditNoteHandler.Find);
            r.Add("POST", @"/api/v1/credit-notes/(?<id>\d+)/refunds", CreditNoteHandler.Refund, 201);
            r.Add("GET", "/api/v1/card-companies", SettingsHandler.CardCompanies);

            r.Add("GET", "/api/v1/cash-movements", RemovalHandler.OpenMovements);
            r.Add("POST", @"/api/v1/cash-movements/(?<id>\d+)/reverse", RemovalHandler.ReverseMovement);
            r.Add("POST", @"/api/v1/items/(?<id>\d+)/deactivate", RemovalHandler.Item);
            r.Add("POST", @"/api/v1/customers/(?<id>\d+)/deactivate", RemovalHandler.Customer);
            r.Add("POST", @"/api/v1/users/(?<id>\d+)/deactivate", RemovalHandler.User);
            r.Add("POST", @"/api/v1/quotations/(?<id>\d+)/remove", RemovalHandler.Quotation);
            r.Add("POST", "/api/v1/shifts/open", ShiftHandler.Open, 201);
            r.Add("POST", @"/api/v1/shifts/(?<id>\d+)/close", ShiftHandler.Close);
            r.Add("POST", @"/api/v1/shifts/(?<id>\d+)/cash-movements", ShiftHandler.AddCashMovement, 201);
            r.Add("GET", "/api/v1/shifts/current", ShiftHandler.Current);

            r.Add("GET", "/api/v1/shop", SettingsHandler.Shop);
            r.Add("GET", "/api/v1/labels/settings", SettingsHandler.Labels);
            r.Add("GET", "/api/v1/settings", SettingsHandler.GetAll);
            r.Add("PUT", @"/api/v1/settings/(?<key>[^/]+)", SettingsHandler.Put);

            r.Add("GET", "/api/v1/users", UserHandler.List);
            r.Add("POST", "/api/v1/users", UserHandler.Create, 201);
            r.Add("PATCH", @"/api/v1/users/(?<id>\d+)", UserHandler.Patch);

            r.Add("POST", "/api/v1/prescriptions", PrescriptionHandler.Create, 201);
            r.Add("POST", @"/api/v1/prescriptions/(?<id>\d+)/delete", PrescriptionHandler.Delete);
            r.Add("GET", "/api/v1/prescriptions", PrescriptionHandler.List);
            r.Add("GET", @"/api/v1/prescriptions/(?<id>\d+)", PrescriptionHandler.Get);

            r.Add("POST", "/api/v1/grns", GrnHandler.Create, 201);
            r.Add("POST", @"/api/v1/grns/(?<id>\d+)/confirm", GrnHandler.Confirm);
            r.Add("GET", "/api/v1/grns/check", GrnHandler.Earlier);
            r.Add("GET", @"/api/v1/suppliers/(?<id>\d+)/items", GrnHandler.SupplierItems);

            r.Add("GET", "/api/v1/reports/daily-summary", ReportHandler.DailySummary);
            r.Add("GET", "/api/v1/reports/cashier-summary", ReportHandler.CashierSummary);
            r.Add("GET", "/api/v1/reports/expiring-batches", ReportHandler.ExpiringBatches);
            r.Add("GET", "/api/v1/reports/sales", SalesReportHandler.Sales);
            r.Add("GET", "/api/v1/reports/medicines", MedicineReportHandler.Medicines);
            r.Add("GET", "/api/v1/reports/medicines/filters", MedicineReportHandler.Filters);
            r.Add("GET", "/api/v1/reports/stock", SalesReportHandler.Stock);
            r.Add("GET", "/api/v1/reports/purchases", SalesReportHandler.Purchases);

            r.Add("GET", "/api/v1/supplier-accounts", SupplierHandler.Accounts);
            r.Add("PATCH", @"/api/v1/suppliers/(?<id>\d+)", SupplierHandler.Update);
            r.Add("POST", @"/api/v1/suppliers/(?<id>\d+)/deactivate", SupplierHandler.Deactivate);
            r.Add("GET", @"/api/v1/suppliers/(?<id>\d+)/statement", SupplierHandler.Statement);
            r.Add("GET", @"/api/v1/suppliers/(?<id>\d+)/batches", SupplierHandler.Batches);
            r.Add("GET", @"/api/v1/suppliers/(?<id>\d+)/credit", SupplierHandler.Credit);
            r.Add("POST", "/api/v1/supplier-payments", SupplierHandler.Pay, 201);
            r.Add("GET", "/api/v1/cashier/supplier-bills", SupplierHandler.CashierBills);
            r.Add("POST", @"/api/v1/cashier/supplier-bills/(?<id>\d+)/pay", SupplierHandler.PayAtCashier, 201);
            r.Add("POST", "/api/v1/supplier-returns", SupplierHandler.Return, 201);
            r.Add("GET", @"/api/v1/supplier-returns/(?<id>\d+)", SupplierHandler.GetReturn);

            r.Add("GET", "/api/v1/backup/status", BackupHandler.Status);
            r.Add("POST", "/api/v1/backup/run", BackupHandler.Run);

            r.Add("GET", @"/api/v1/items/(?<id>\d+)/alternatives", ItemHandler.Alternatives);
            r.Add("GET", "/api/v1/holds", SlipHandler.Holds);
            r.Add("POST", @"/api/v1/holds/(?<id>\d+)/resume", SlipHandler.Resume);
            r.Add("POST", @"/api/v1/holds/(?<id>\d+)/discard", SlipHandler.Discard);
            r.Add("POST", "/api/v1/quotations", QuotationHandler.Create, 201);
            r.Add("GET", "/api/v1/quotations", QuotationHandler.List);
            r.Add("GET", @"/api/v1/quotations/(?<id>\d+)", QuotationHandler.Get);
            r.Add("GET", "/api/v1/favourites", FavouriteHandler.List);
            r.Add("PUT", "/api/v1/favourites", FavouriteHandler.Put);
            PurchasingRoutes.Register(r);       // WP-B
            MoneyRoutes.Register(r);
            StaffRoutes.Register(r);
            StockCountRoutes.Register(r);
            CustomerRoutes.Register(r);
            return r;
        }
    }
}
