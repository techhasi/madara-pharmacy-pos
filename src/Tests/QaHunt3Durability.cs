using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Data.SQLite;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using Madara.Service;
using Newtonsoft.Json.Linq;
using Xunit;
using Xunit.Abstractions;

namespace Madara.Tests
{
    /// <summary>Hunt 3: power cuts, backup and restore, and Sinhala text all the way round.</summary>
    public class QaHunt3Durability : IDisposable
    {
        private readonly TestService _t = new TestService();
        private readonly List<string> _folders = new List<string>();
        private readonly ITestOutputHelper _out;

        public QaHunt3Durability(ITestOutputHelper output) { _out = output; }

        public void Dispose()
        {
            _t.Dispose();
            SQLiteConnection.ClearAllPools();
            foreach (var f in _folders)
                try { Directory.Delete(f, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }

        private string Folder()
        {
            var dir = Path.Combine(Path.GetTempPath(), "madara-tests", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            _folders.Add(dir);
            return dir;
        }

        private static int FreePort()
        {
            var l = new TcpListener(IPAddress.Loopback, 0);
            l.Start();
            int port = ((IPEndPoint)l.LocalEndpoint).Port;
            l.Stop();
            return port;
        }

        /// <summary>The real service as its own process, so that it can be stopped dead in the middle of a write.</summary>
        private static Process Spawn(string dataDir, string url)
        {
            // the service as it is built for the shop, with its own config and libraries, not the copy among the tests
            var tests = new DirectoryInfo(Path.GetDirectoryName(new Uri(typeof(QaHunt3Durability).Assembly.CodeBase).LocalPath));      // bin\Release\net48
            var exe = Path.Combine(tests.Parent.Parent.Parent.Parent.FullName, "Service", "bin", tests.Parent.Name, "net48", "MadaraService.exe");
            var start = new ProcessStartInfo(exe, "--host " + url + "/") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
            start.EnvironmentVariables["MADARA_DATA"] = dataDir;
            var p = Process.Start(start);
            p.OutputDataReceived += (s, e) => { };
            p.ErrorDataReceived += (s, e) => { };
            p.BeginOutputReadLine();
            p.BeginErrorReadLine();
            try
            {
                var probe = new Session(url, "P");
                for (int i = 0; ; i++)
                {
                    try { if (probe.Send("GET", "/healthz").Status == 200) return p; }
                    catch (System.Net.Http.HttpRequestException) when (i < 100 && !p.HasExited) { }
                    if (i >= 100) throw new Exception("the service did not start");
                    Thread.Sleep(100);
                }
            }
            catch
            {
                if (!p.HasExited) p.Kill();      // never left running behind a failed start
                throw;
            }
        }

        // Limit: the seed fixes the delay before each cut, not how the sellers' threads and the service's interleave, so
        // the instant of the cut differs from run to run. A pass is evidence, not proof, and a failure may not repeat.
        [Fact]
        public void Killing_the_service_in_the_middle_of_sales_loses_nothing_that_was_answered()
        {
            var stock = Enumerable.Range(0, 3).Select(_ => _t.Stock(qty: 5000)).ToArray();
            _t.Stop();
            var rnd = new Random(7);
            var answered = new ConcurrentDictionary<int, long>();
            var returned = new ConcurrentBag<int>();
            string url = "http://localhost:" + FreePort();
            for (int round = 0; round < 6; round++)
            {
                var service = Spawn(_t.DataDir, url);
                try
                {
                    var tills = new[] { "owner", "cashier" }.Select(user =>
                    {
                        var s = new Session(url, "K-" + user);
                        s.Token = (string)s.Ok("auth/login", new { username = user, pin = TestService.Pins[user], station = s.Station })["token"];
                        var opened = s.Post("shifts/open", new { opening_cash_cents = 0 });
                        Assert.True(opened.Status == 201 || opened.Status == 409, opened.Status + " " + opened.Body);
                        return s;
                    }).ToArray();
                    var sellers = Enumerable.Range(0, 6).Select(i => Task.Run(() =>
                    {
                        var s = tills[i % 2];
                        try
                        {
                            while (true)
                            {
                                var one = stock[i % 3];
                                var slip = s.Ok("slips", new { lines = new[] { TestService.Line(one, 2), TestService.Line(stock[(i + 1) % 3]) } });
                                var bill = s.Ok("bills", new { slip_id = (int)slip["id"], payments = TestService.Cash(7500) });
                                answered[(int)bill["id"]] = (long)bill["net_cents"];
                                if (i % 3 != 0) continue;
                                var note = s.Ok("credit-notes", new
                                {
                                    original_bill_id = (int)bill["id"], reason = "r",
                                    lines = new[] { new { item_id = one.Item, batch_id = one.Batch, qty = 1, unit_price_cents = 2500, return_stock = true } }
                                });
                                returned.Add((int)note["id"]);
                            }
                        }
                        catch (Exception) { }          // the power went
                    })).ToArray();
                    int had = answered.Count;
                    Assert.True(SpinWait.SpinUntil(() => answered.Count > had + 5, 30000), "no sales before the cut");
                    Thread.Sleep(rnd.Next(50, 600));
                    service.Kill();
                    service.WaitForExit();
                    Task.WaitAll(sellers, 30000);
                }
                catch
                {
                    var log = Path.Combine(_t.DataDir, "service.log");
                    if (File.Exists(log)) using (var s = new FileStream(log, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                        _out.WriteLine(new StreamReader(s).ReadToEnd());
                    throw;
                }
                finally { if (!service.HasExited) service.Kill(); }

                using (var conn = new SQLiteConnection($"Data Source={Path.Combine(_t.DataDir, "madara.db")};Foreign Keys=True"))
                {
                    conn.Open();
                    var broken = Hunt3.Broken(conn);
                    Assert.True(broken.Count == 0, $"round {round}: {string.Join("; ", broken)}");
                    var stored = conn.Rows("SELECT id, net_cents FROM bills", r => (Id: r.Int(0), Net: r.Num(1))).ToDictionary(x => x.Id, x => x.Net);
                    foreach (var bill in answered)
                        Assert.True(stored.TryGetValue(bill.Key, out long net) && net == bill.Value, $"round {round}: answered bill {bill.Key} is gone");
                    foreach (var note in returned) Assert.Equal(1, conn.Long("SELECT COUNT(*) FROM credit_notes WHERE id=@i", ("@i", note)));
                    // every bill has its audit entry, written in the same transaction
                    Assert.Equal(stored.Count, conn.Long("SELECT COUNT(*) FROM audit_log WHERE action='bill_create'"));
                }
                SQLiteConnection.ClearAllPools();
            }
            _out.WriteLine($"{answered.Count} bills answered over 6 cuts");
            _t.Restart();
        }

        [Fact]
        public void A_write_ahead_log_cut_off_or_garbled_at_any_point_leaves_whole_sales_only()
        {
            var a = _t.Stock(qty: 100);
            var till = _t.Till();
            // one connection held open, as the log goes back into the database when the last one closes
            using var keep = Db.Open();
            keep.Scalar("SELECT COUNT(*) FROM bills");
            for (int i = 0; i < 12; i++)
            {
                var slip = till.Ok("slips", new { lines = new[] { TestService.Line(a, 2) } });
                till.Ok("bills", new { slip_id = (int)slip["id"], payments = TestService.Cash(5000) });
            }
            byte[] Read(string file)
            {
                using (var s = new FileStream(Path.Combine(_t.DataDir, file), FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                using (var m = new MemoryStream()) { s.CopyTo(m); return m.ToArray(); }
            }
            byte[] db = Read("madara.db"), wal = Read("madara.db-wal");
            Assert.True(wal.Length > 100_000, "the sales are not in the write-ahead log: " + wal.Length);

            var rnd = new Random(3);
            int opened = 0;
            var seen = new HashSet<long>();
            for (int cut = 0; cut < 80; cut++)
            {
                int length = rnd.Next(wal.Length + 1);
                var piece = wal.Take(length).ToArray();
                if (cut % 2 == 1) piece = piece.Concat(Enumerable.Range(0, rnd.Next(1, 9000)).Select(_ => (byte)rnd.Next(256))).ToArray();
                var dir = Folder();
                File.WriteAllBytes(Path.Combine(dir, "madara.db"), db);
                File.WriteAllBytes(Path.Combine(dir, "madara.db-wal"), piece);
                using (var conn = new SQLiteConnection($"Data Source={Path.Combine(dir, "madara.db")}"))
                {
                    conn.Open();
                    Assert.Equal("ok", conn.Text("PRAGMA integrity_check"));
                    // a cut before the first checkpoint can leave no tables at all, which is an empty database, not half a sale
                    if (conn.Long("SELECT COUNT(*) FROM sqlite_master WHERE name='bills'") == 0) continue;
                    var broken = Hunt3.Broken(conn);
                    Assert.True(broken.Count == 0, $"cut at {length}: {string.Join("; ", broken)}");
                    seen.Add(conn.Long("SELECT COUNT(*) FROM bills"));
                    opened++;
                }
                SQLiteConnection.ClearAllPools();
            }
            _out.WriteLine($"{opened} databases checked, bills seen: {string.Join(",", seen.OrderBy(x => x))}");
            Assert.True(seen.Count > 3, "the cuts did not land among the sales");
        }

        private const string Item = "පැරසිටමෝල් ශ්‍රී ක්‍රීම් 💊 ௧ %_\\'\";--";
        private const string Person = "නිමල් ශ්‍රී පෙරේරා";

        [Fact]
        public void Sinhala_text_comes_back_unchanged_and_survives_a_backup_and_restore_on_a_new_pc()
        {
            var owner = _t.Till("OWN", "owner");                 // signing in puts the owner's PIN on the data key
            var supplier = (int)owner.Ok("suppliers", new { name = "සමාගම " + Person })["id"];
            var item = (int)owner.Ok("items", new { code = "සිං-1", name = Item, generic_name = "පැරසිටමෝල්" })["id"];
            var grn = (int)owner.Ok("grns", new
            {
                supplier_id = supplier, invoice_no = "ඉන්වොයිස්-1", invoice_date = TestService.Date(0),
                invoice_gross_cents = 1000, invoice_discount_cents = 0, invoice_total_cents = 1000,
                lines = new[] { new { item_id = item, batch_no = "කාණ්ඩ-1", expiry_date = TestService.Date(300), ordered_qty = 10, received_qty = 10,
                                      unit_cost_cents = 100, selling_price_cents = 150, wholesale_price_cents = 140 } }
            })["id"];
            owner.Ok($"grns/{grn}/confirm");
            int batch = (int)_t.Count($"SELECT id FROM batches WHERE item_id={item}");
            var customer = (int)Hunt3.Customer(owner, Person, phone: "0771234567")["id"];
            var slip = owner.Ok("slips", new { lines = new[] { TestService.Line((item, batch), 1, 150) }, customer_id = customer });
            var bill = (int)owner.Ok("bills", new { slip_id = (int)slip["id"], payments = TestService.Cash(150) })["id"];

            void ReadsBack(Session s)
            {
                foreach (var q in new[] { "පැරසිට", "ශ්‍රී", "💊", "%_", "සිං-1" })
                    Assert.Equal(Item, (string)Assert.Single(s.Get("items/search?q=" + Uri.EscapeDataString(q)).Body["items"])["name"]);
                var read = s.Get("bills/" + bill).Body;
                Assert.Equal(Item, (string)read["lines"][0]["name"]);
                Assert.Equal("කාණ්ඩ-1", (string)read["lines"][0]["batch_no"]);
                Assert.Equal(Person, (string)s.Get("customers/" + customer).Body["name"]);
                Assert.Equal(Person, (string)Assert.Single(s.Get("customers/search?q=" + Uri.EscapeDataString("නිමල්")).Body["customers"])["name"]);
                Assert.Contains(s.Get("suppliers").Body["suppliers"], x => (string)x["name"] == "සමාගම " + Person);
            }
            ReadsBack(owner);

            var want = _t.Sql(Hunt3.Dump);
            var made = owner.Post("backup/run");
            Assert.Equal("ok", (string)made.Body["state"]);
            string file = (string)made.Body["file"];
            _t.Stop();

            // another PC with no data key: a wrong PIN opens nothing and writes nothing
            string other = Folder();
            var wrong = Assert.Throws<InvalidOperationException>(() => Backup.Restore(other, file, left => "9999"));
            Assert.Contains("wrong PIN", wrong.Message);
            Assert.False(File.Exists(Path.Combine(other, "madara.db")));
            Assert.False(File.Exists(Path.Combine(other, "data.key")));
            // giving up at the question is the same
            Assert.Throws<InvalidOperationException>(() => Backup.Restore(other, file, left => null));
            Assert.Equal(new[] { "service.lock" }, Directory.GetFiles(other).Select(Path.GetFileName));

            Assert.Null(Backup.Restore(other, file, left => "1111"));
            using (var conn = new SQLiteConnection($"Data Source={Path.Combine(other, "madara.db")}"))
            {
                conn.Open();
                var got = Hunt3.Dump(conn);
                // the backup was made during the request that asked for it, before anything else it wrote
                Assert.Empty(want.Where(x => !x.StartsWith("audit_log|")).Except(got));
                Assert.Empty(got.Where(x => !x.StartsWith("audit_log|")).Except(want));
            }
            SQLiteConnection.ClearAllPools();

            var host = new ServiceHost();
            string url = "http://localhost:" + FreePort();
            using (host)
            {
                host.Start(other, url + "/", workers: false);
                var again = new Session(url, "NEW");
                again.Token = (string)again.Ok("auth/login", new { username = "owner", pin = "1111", station = "NEW" })["token"];
                ReadsBack(again);
            }
            SQLiteConnection.ClearAllPools();
        }
    }
}
