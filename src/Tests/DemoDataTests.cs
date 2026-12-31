using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using Madara.Service;
using Newtonsoft.Json.Linq;
using Xunit;

namespace Madara.Tests
{
    public sealed class DemoDataTests : IDisposable
    {
        private readonly string _dir = Path.Combine(Path.GetTempPath(), "madara-tests", Guid.NewGuid().ToString("N"));

        public void Dispose()
        {
            System.Data.SQLite.SQLiteConnection.ClearAllPools();
            try { Directory.Delete(_dir, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }

        private static long Count(string sql)
        {
            using (var conn = Db.Open()) return conn.Long(sql);
        }

        private Session Start(ServiceHost host)
        {
            var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            int port = ((IPEndPoint)listener.LocalEndpoint).Port;
            listener.Stop();
            host.Start(_dir, $"http://localhost:{port}/", workers: false);
            var owner = new Session($"http://localhost:{port}", "T1");
            owner.Token = (string)owner.Ok("auth/login", new { username = "owner", pin = "1111", station = "T1" })["token"];
            return owner;
        }

        [Fact]
        public void The_90_day_report_on_sample_data_matches_every_daily_summary()
        {
            DemoData.Seed(_dir, 90);
            using (var host = new ServiceHost())
            {
                var owner = Start(host);
                var watch = System.Diagnostics.Stopwatch.StartNew();
                var report = owner.Get($"reports/sales?from={TestService.Date(-89)}&to={TestService.Date(0)}").Body;
                Assert.InRange(watch.ElapsedMilliseconds, 0, 1000);

                var series = (JArray)report["series"];
                Assert.Equal(90, series.Count);
                long net = 0, gross = 0, discount = 0, returns = 0, bills = 0;
                foreach (var bucket in series)
                {
                    var day = owner.Get("reports/daily-summary?date=" + (string)bucket["start"]).Body;
                    Assert.True((long)day["net_cents"] == (long)bucket["net_cents"], "net on " + bucket["start"]);
                    Assert.True((long)day["bills_count"] == (long)bucket["bills"], "bills on " + bucket["start"]);
                    long methods = 0;
                    foreach (var m in day["by_payment_method"]) methods += (long)m["amount_cents"];
                    Assert.True(methods == (long)day["net_cents"], "payments on " + bucket["start"]);
                    net += (long)day["net_cents"];
                    gross += (long)day["gross_cents"];
                    discount += (long)day["discount_cents"];
                    returns += (long)day["returns_cents"];
                    bills += (long)day["bills_count"];
                }
                watch.Restart();
                Assert.Equal(200, owner.Get($"reports/medicines?from={TestService.Date(-89)}&to={TestService.Date(0)}").Status);
                Assert.InRange(watch.ElapsedMilliseconds, 0, 1000);

                var t = report["totals"];
                Assert.Equal($"{net},{gross},{discount},{returns},{bills}",
                    $"{t["net_cents"]},{t["gross_cents"]},{t["discount_cents"]},{t["returns_cents"]},{t["bills"]}");
            }
        }

        private int RunSeeder(string dir, int days = 1)
        {
            var was = Environment.GetEnvironmentVariable("MADARA_DATA");
            Environment.SetEnvironmentVariable("MADARA_DATA", dir);
            try { return DemoData.Run(new[] { "--seed-demo", "--days", days.ToString() }); }
            finally { Environment.SetEnvironmentVariable("MADARA_DATA", was); }
        }

        [Fact]
        public void The_demo_has_something_to_try_in_every_release_2_and_3_feature()
        {
            Assert.Equal(0, RunSeeder(_dir, 90));
            using (var host = new ServiceHost())
            {
                var owner = Start(host);
                JObject Get(string path)
                {
                    var r = owner.Get(path);
                    Assert.True(r.Status == 200, $"GET {path} -> {r.Status} {r.Body}");
                    return r.Body;
                }
                JArray List(string path, string key)
                {
                    var list = (JArray)Get(path)[key];
                    Assert.True(list.Count > 0, $"{path}: {key} is empty");
                    return list;
                }
                void Has(IEnumerable<JToken> rows, string field, params string[] values)
                {
                    foreach (var value in values)
                        Assert.True(rows.Any(r => (string)r[field] == value), $"no {field} = {value}");
                }

                var customers = List("customers/search?all=true", "customers");
                Assert.All(customers, c => Assert.True((bool)c["consent_history"]));
                Assert.Contains(customers, c => (long)c["balance_cents"] > 0);
                Assert.Contains(customers, c => (long)c["points"] > 0);
                var entries = customers.SelectMany(c => (JArray)Get($"customers/{c["id"]}/statement")["entries"]).ToList();
                Has(entries, "details", "Payment (cash)", "Payment (cheque)");
                using (var conn = Db.Open())
                {
                    Assert.Equal(1, conn.Long("SELECT COUNT(*) FROM loyalty_ledger WHERE type='redeem'"));
                    Assert.True(conn.Long("SELECT COUNT(*) FROM item_prices WHERE change_reason='bulk'") > 0, "no price change");
                }

                Has(List("purchase-orders?status=all", "orders"), "status", "draft", "sent", "part_received");
                List("reorder-suggestions", "items");

                var cheques = List("cheques", "cheques");
                Has(cheques, "direction", "given", "received");
                Has(cheques, "status", "pending", "deposited", "bounced");
                List("bank-accounts", "accounts");
                List("bank-deposits", "deposits");

                var count = List("stock-counts", "counts").Single(c => (string)c["status"] == "open");
                List($"stock-counts/{count["id"]}", "lines");

                var attendance = List($"attendance?from={TestService.Date(-13)}&to={TestService.Date(0)}", "records");
                Assert.Equal(DemoData.Users.Length, attendance.Select(a => (int)a["user_id"]).Distinct().Count());
                Assert.Equal(14, attendance.Select(a => (string)a["work_date"]).Distinct().Count());

                var targets = Get("targets");
                Assert.True((long)targets["shop_cents"] > 0);
                Assert.Contains(targets["staff"], s => (long)s["target_cents"] > 0 && (int)s["rate_bps"] > 0);
                Assert.Contains(Get("commission")["staff"], s => (long)s["commission_cents"] > 0);

                Has(List("messages", "messages"), "status", "queued");
                Assert.Null((string)Get("messages")["provider"]);
                List("claims", "claims");
                using (var conn = Db.Open())
                {
                    // the replacement a rep gave for an expired batch, and the free units it and the bonuses left
                    Assert.Equal(1, conn.Long(@"SELECT COUNT(*) FROM free_receipts f JOIN batches o ON o.id=f.replaces_batch_id
                                                JOIN batches b ON b.id=f.batch_id
                                                WHERE o.item_id=b.item_id AND o.expiry_date<date('now','localtime')
                                                  AND b.cost_cents=0 AND b.free_qty BETWEEN 1 AND f.qty AND f.qty=10"));
                    Assert.True(conn.Long("SELECT COUNT(*) FROM batches WHERE free_qty>0 AND grn_id IS NOT NULL") > 0, "no bonus units kept free");
                    Assert.Equal(0, conn.Long("SELECT COUNT(*) FROM batches WHERE free_qty>remaining_qty"));
                }
                Assert.Contains(List("reports/non-moving", "items"), i => ((string)i["code"]).StartsWith("SLOW"));
                List("stock-adjustments", "adjustments");

                var bands = List("reports/expiring-batches?within_days=365", "bands");
                Assert.All(bands, b => Assert.True((int)b["count"] > 0, "nothing expires within " + b["days"] + " days"));
                Assert.True((int)Get("reports/dashboard")["expired_count"] > 0);
            }
        }

        [Fact]
        public void The_shop_data_folder_is_never_seeded()
        {
            // asks the guard only: a failing guard must not let a test write there
            Assert.Contains("Refused", DemoData.Refusal(ServiceHost.ProgramDataDir));
            Assert.Contains("Refused", DemoData.Refusal(ServiceHost.ProgramDataDir.ToUpperInvariant() + "\\"));
            Assert.Contains("Refused", DemoData.Refusal(Path.Combine(ServiceHost.ProgramDataDir, "x", "..")));
        }

        [Fact]
        public void A_database_with_a_login_is_left_alone()
        {
            ServiceHost.OpenData(_dir);
            using (var conn = Db.Open())
                conn.Exec("INSERT INTO users(username,display_name,pin_hash,role,active) VALUES('boss','boss','x','owner',1)");

            Assert.Equal(1, RunSeeder(_dir));
            Assert.Equal(1, Count("SELECT COUNT(*) FROM users"));
            Assert.Equal(0, Count("SELECT COUNT(*) FROM items"));
            Assert.False(File.Exists(Path.Combine(_dir, DemoData.Marker)));
        }

        [Fact]
        public void A_new_folder_is_seeded_and_every_item_has_a_price()
        {
            Assert.Equal(0, RunSeeder(_dir));
            Assert.True(File.Exists(Path.Combine(_dir, DemoData.Marker)));
            Assert.Null(DemoData.Refusal(_dir));        // its own database: the emptiness check decides
            Assert.Equal(0, Count(@"SELECT COUNT(*) FROM items i WHERE NOT EXISTS
                (SELECT 1 FROM item_prices p WHERE p.item_id=i.id AND p.selling_price_cents > 0)"));
            Assert.Equal(1, RunSeeder(_dir));
        }

        [Fact]
        public void Power_cut_while_seeding_leaves_an_empty_database()
        {
            ServiceHost.OpenData(_dir);
            // fails part way through trading, after master data and many bills are written
            using (var conn = Db.Open())
                conn.Exec("CREATE TRIGGER cut BEFORE INSERT ON bills WHEN NEW.gross_cents > 0 AND (SELECT COUNT(*) FROM bills) = 40 " +
                          "BEGIN SELECT RAISE(ABORT, 'power cut'); END");
            Assert.ThrowsAny<Exception>(() => DemoData.Seed(_dir, 5));
            foreach (var table in new[] { "users", "items", "batches", "slips", "bills", "shifts", "audit_log" })
                Assert.True(Count($"SELECT COUNT(*) FROM {table}") == 0, table + " kept rows");

            using (var conn = Db.Open()) conn.Exec("DROP TRIGGER cut");
            DemoData.Seed(_dir, 5);
            Assert.True(Count("SELECT COUNT(*) FROM bills") > 40);
        }

        [Theory]
        [InlineData(0, 5)]
        [InlineData(12, 0)]
        [InlineData(23, 55)]
        public void Only_the_last_five_sales_wait_to_be_dispensed_at_any_time_of_day(int hour, int minute)
        {
            var now = DateTime.Today.AddHours(hour).AddMinutes(minute);
            DemoData.Seed(_dir, 10, now);

            // the data is relative to the injected clock, so ask the database with that clock, not the dashboard
            string day = now.ToString("yyyy-MM-dd"), yesterday = now.AddDays(-1).ToString("yyyy-MM-dd");
            string utc = now.ToUniversalTime().ToString("yyyy-MM-dd HH:mm:ss");
            // the dashboard's to_dispense is every paid bill, whatever its date
            Assert.Equal(5, Count("SELECT COUNT(*) FROM bills WHERE status='paid'"));
            Assert.Equal(5, Count($"SELECT COUNT(*) FROM bills WHERE status='paid' AND date(paid_at,'localtime')='{day}'"));
            Assert.InRange(Count($"SELECT COUNT(*) FROM bills WHERE date(paid_at,'localtime')='{day}'"), 5, 70);
            Assert.True(Count($"SELECT COUNT(*) FROM bills WHERE date(paid_at,'localtime')='{yesterday}'") > 0);
            Assert.True(Count($"SELECT COUNT(*) FROM slips WHERE status='open' AND expires_at > '{utc}'") >= 5);
            Assert.Equal(0, Count($"SELECT COUNT(*) FROM bills WHERE paid_at > '{utc}' OR dispensed_at > '{utc}' OR dispensed_at < paid_at"));
        }

        [Fact]
        public void Seeded_shop_is_consistent_and_serves_the_dashboard()
        {
            string summary = DemoData.Seed(_dir, 10);
            Assert.Contains("owner / 1111", summary);

            foreach (var table in new[] { "items", "suppliers", "grns", "batches", "bills", "shifts", "cash_movements",
                                          "credit_notes", "prescriptions", "audit_log" })
                Assert.True(Count($"SELECT COUNT(*) FROM {table}") > 0, table + " is empty");
            Assert.True(Count("SELECT COUNT(*) FROM items") >= 240);
            Assert.True(Count("SELECT COUNT(*) FROM slips WHERE status='open' AND expires_at > datetime('now')") >= 5);

            void None(string what, string sql) => Assert.True(Count(sql) == 0, what);
            None("invoice value differs from the lines", @"SELECT COUNT(*) FROM grns g WHERE g.invoice_total_cents IS NULL
                OR g.invoice_total_cents <> g.invoice_gross_cents - g.invoice_discount_cents + g.vat_cents
                OR g.invoice_total_cents - g.vat_cents <> (SELECT SUM(line_total_cents) FROM grn_lines WHERE grn_id=g.id)
                OR g.invoice_total_cents - g.vat_cents <> (SELECT SUM(received_qty * unit_cost_cents) FROM grn_lines WHERE grn_id=g.id)");
            None("a paid-on-receipt payment differs from its invoice", @"SELECT COUNT(*) FROM supplier_payments p
                JOIN supplier_payment_allocations a ON a.payment_id=p.id JOIN grns g ON g.id=a.grn_id
                WHERE a.amount_cents<>g.invoice_total_cents OR p.amount_cents<>g.invoice_total_cents OR p.supplier_id<>g.supplier_id");
            foreach (var (what, sql) in new[] { ("VAT", "SELECT COUNT(*) FROM grns WHERE vat_cents>0"),
                         ("paid on receipt", "SELECT COUNT(*) FROM supplier_payments"), ("bonus units", "SELECT COUNT(*) FROM grn_lines WHERE free_qty>0") })
                Assert.True(Count(sql) > 0, "no " + what + " in the sample data");
            None("due date does not follow the credit days", @"SELECT COUNT(*) FROM grns g JOIN suppliers s ON s.id=g.supplier_id
                WHERE g.due_date IS NOT (CASE WHEN s.credit_days>0 THEN date(g.invoice_date, '+'||s.credit_days||' days') END)");
            None("negative stock", "SELECT COUNT(*) FROM batches WHERE remaining_qty < 0");
            None("stock does not add up", @"SELECT COUNT(*) FROM batches b WHERE b.remaining_qty <> b.received_qty
                - COALESCE((SELECT SUM(qty) FROM bill_lines WHERE batch_id=b.id),0)
                + COALESCE((SELECT SUM(qty) FROM credit_note_lines WHERE batch_id=b.id AND return_stock=1),0)
                + COALESCE((SELECT SUM(qty_change) FROM stock_adjustments WHERE batch_id=b.id),0)");
            None("damaged stock does not add up", @"SELECT COUNT(*) FROM batches b WHERE b.damaged_qty <>
                COALESCE((SELECT SUM(damaged_change) FROM stock_adjustments WHERE batch_id=b.id),0)");
            Assert.True(Count("SELECT SUM(damaged_qty) FROM batches") > 0, "no damaged stock in the sample data");
            Assert.True(Count("SELECT COUNT(*) FROM suppliers WHERE credit_limit_cents>0") >= 2, "no credit limits in the sample data");
            Assert.True(Count(@"SELECT COUNT(*) FROM suppliers s WHERE s.credit_limit_cents>0 AND s.credit_limit_cents <
                  (SELECT COALESCE(SUM(invoice_total_cents),0) FROM grns WHERE supplier_id=s.id)
                - (SELECT COALESCE(SUM(amount_cents),0) FROM supplier_payments WHERE supplier_id=s.id)") >= 1, "no supplier over the limit");
            None("reserved more than on the shelf", @"SELECT COUNT(*) FROM batches b WHERE b.remaining_qty <
                COALESCE((SELECT SUM(qty) FROM stock_reservations WHERE batch_id=b.id AND released_at IS NULL),0)");
            None("unreleased reservation on a closed slip", @"SELECT COUNT(*) FROM stock_reservations r JOIN slips s ON s.id=r.slip_id
                WHERE s.status<>'open' AND r.released_at IS NULL");
            None("payments do not match", @"SELECT COUNT(*) FROM bills b WHERE b.net_cents <>
                (SELECT SUM(amount_cents) FROM bill_payments WHERE bill_id=b.id) - b.change_cents");
            None("lines do not match", @"SELECT COUNT(*) FROM bills b WHERE b.gross_cents <>
                (SELECT SUM(line_total_cents) FROM bill_lines WHERE bill_id=b.id)");
            None("sold after expiry", @"SELECT COUNT(*) FROM bill_lines l JOIN bills b ON b.id=l.bill_id JOIN batches x ON x.id=l.batch_id
                WHERE x.expiry_date < date(b.paid_at,'localtime')");
            None("in the future", "SELECT COUNT(*) FROM bills WHERE paid_at > datetime('now') OR dispensed_at > datetime('now')");
            None("shift cash", @"SELECT COUNT(*) FROM shifts s WHERE s.closed_at IS NOT NULL AND (
                s.expected_cash_cents <> s.opening_cash_cents
                  + COALESCE((SELECT SUM(p.amount_cents) FROM bill_payments p JOIN bills b ON b.id=p.bill_id WHERE b.shift_id=s.id AND p.method='cash'),0)
                  - COALESCE((SELECT SUM(change_cents) FROM bills WHERE shift_id=s.id),0)
                  + COALESCE((SELECT SUM(CASE WHEN type='paid_in' THEN amount_cents ELSE -amount_cents END) FROM cash_movements WHERE shift_id=s.id),0)
                OR s.variance_cents <> s.counted_cash_cents - s.expected_cash_cents)");

            long bills = Count("SELECT COUNT(*) FROM bills");
            var refused = Assert.Throws<InvalidOperationException>(() => DemoData.Seed(_dir, 10));
            Assert.Contains("Refused", refused.Message);
            Assert.Equal(bills, Count("SELECT COUNT(*) FROM bills"));

            var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            int port = ((IPEndPoint)listener.LocalEndpoint).Port;
            listener.Stop();
            using (var host = new ServiceHost())
            {
                host.Start(_dir, $"http://localhost:{port}/", workers: false);
                var owner = new Session($"http://localhost:{port}", "T1");
                owner.Token = (string)owner.Ok("auth/login", new { username = "owner", pin = "1111", station = "T1" })["token"];
                var d = owner.Get("reports/dashboard").Body;
                Assert.True((long)d["net_today_cents"] > 0);
                Assert.True((long)d["net_yesterday_cents"] > 0);
                Assert.InRange((int)d["bills_today"], 1, 70);
                Assert.InRange((int)d["to_dispense"], 1, 5);
                Assert.True((int)d["open_slips"] >= 5);
                foreach (var key in new[] { "low_count", "out_count", "expiring_count", "expired_count" })
                    Assert.True((int)d[key] > 0, key);
                Assert.Equal(7, ((JArray)d["week"]).Count);
                Assert.NotEmpty(d["top_items"]);
            }
        }
    }
}
