using System;
using System.Collections.Generic;
using System.Data.SQLite;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using Madara.Service;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Xunit;

// the service keeps its database and tokens in statics, so tests run one at a time
[assembly: CollectionBehavior(DisableTestParallelization = true)]

namespace Madara.Tests
{
    public class Reply
    {
        public int Status;
        public JObject Body;
        public string Code => (string)Body?["code"] ?? (string)Body?["Code"];
    }

    public class Session
    {
        private static readonly HttpClient Http = new HttpClient();
        private readonly string _base;
        public string Token, Station;
        public int UserId;

        public Session(string baseUrl, string station) { _base = baseUrl; Station = station; }

        public Reply Send(string method, string path, object body = null)
        {
            var req = new HttpRequestMessage(new HttpMethod(method), _base + path);
            if (Token != null) req.Headers.Add("Authorization", "Bearer " + Token);
            if (Station != null) req.Headers.Add("X-Station", Station);
            if (body != null)
                req.Content = new StringContent(body as string ?? JsonConvert.SerializeObject(body), Encoding.UTF8, "application/json");
            var res = Http.SendAsync(req).GetAwaiter().GetResult();
            string text = res.Content.ReadAsStringAsync().GetAwaiter().GetResult();
            return new Reply
            {
                Status = (int)res.StatusCode,
                Body = string.IsNullOrEmpty(text) ? null
                     : JsonConvert.DeserializeObject<JObject>(text, new JsonSerializerSettings { DateParseHandling = DateParseHandling.None })
            };
        }

        public Reply Get(string path) => Send("GET", "/api/v1/" + path);
        public Reply Post(string path, object body = null) => Send("POST", "/api/v1/" + path, body ?? new { });

        /// <summary>POST that must succeed.</summary>
        public JObject Ok(string path, object body = null)
        {
            var r = Post(path, body);
            Assert.True(r.Status < 300, $"POST {path} -> {r.Status} {r.Body}");
            return r.Body;
        }
    }

    /// <summary>A real service on a free localhost port with its own temporary data folder.</summary>
    public sealed class TestService : IDisposable
    {
        /// <summary>The newest schema version (PRAGMA user_version) after all migrations. Raise it with each new upgrade.</summary>
        public const int LatestSchema = 15;

        public readonly string DataDir;
        public readonly string Url;
        private ServiceHost _host;

        public static readonly Dictionary<string, string> Pins = new Dictionary<string, string>
        {
            { "owner", "1111" }, { "assistant", "2222" }, { "preparer", "3333" }, { "cashier", "4444" }, { "pharmacist", "5555" }
        };

        private static readonly Lazy<string> Template = new Lazy<string>(BuildTemplate);

        // the real count takes most of a second per sign-in
        static TestService() => OwnerKeys.FixedIterations = 1000;

        public TestService()
        {
            DataDir = NewDir();
            foreach (var f in Directory.GetFiles(Template.Value, "*", SearchOption.TopDirectoryOnly))
            {
                string name = Path.GetFileName(f);
                if (name == "madara.db" || name == "data.key") File.Copy(f, Path.Combine(DataDir, name));
            }
            Url = $"http://localhost:{FreePort()}";
            _host = new ServiceHost();
            _host.Start(DataDir, Url + "/", workers: false);
        }

        // hashing five PINs at cost 12 is slow, so do it once and copy the database
        private static string BuildTemplate()
        {
            string dir = NewDir();
            ServiceHost.OpenData(dir);
            using (var conn = Db.Open())
                foreach (var role in Pins.Keys)
                    conn.Exec("INSERT INTO users(username,display_name,pin_hash,role) VALUES(@u,@u,@h,@u)",
                        ("@u", role), ("@h", Credentials.Hash(Pins[role])));
            return dir;
        }

        private static string NewDir()
        {
            string dir = Path.Combine(Path.GetTempPath(), "madara-tests", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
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

        /// <summary>Stops the service; <see cref="Restart"/> starts it again.</summary>
        public void Stop()
        {
            _host.Dispose();
            SQLiteConnection.ClearAllPools();
        }

        /// <summary>Stops the service and starts it again on the same data.</summary>
        public void Restart()
        {
            _host.Dispose();
            SQLiteConnection.ClearAllPools();
            _host = new ServiceHost();
            _host.Start(DataDir, Url + "/", workers: false);
        }

        public Session Anonymous(string station = "T1") => new Session(Url, station);

        public Session Login(string username, string station = "T1", string pin = null)
        {
            var s = Anonymous(station);
            var body = s.Ok("auth/login", new { username, pin = pin ?? Pins[username], station });
            s.Token = (string)body["token"];
            s.UserId = (int)body["user"]["id"];
            return s;
        }

        /// <summary>A signed-in seller with a shift open, as a bill needs one.</summary>
        public Session Till(string station = "T1", string user = "cashier")
        {
            var s = Login(user, station);
            var r = s.Post("shifts/open", new { opening_cash_cents = 0 });
            Assert.True(r.Status == 201 || r.Status == 409, $"shifts/open -> {r.Status} {r.Body}");     // 409: already open
            return s;
        }

        /// <summary>Direct database access for arranging time-based cases and checking what was stored.</summary>
        public T Sql<T>(Func<SQLiteConnection, T> work)
        {
            using (var conn = Db.Open()) return work(conn);
        }

        public void Sql(string statement) => Sql(c => c.Exec(statement));
        public long Count(string query) => Sql(c => c.Long(query));

        public static string Date(int daysFromToday) => DateTime.Today.AddDays(daysFromToday).ToString("yyyy-MM-dd");

        private int _seq;

        /// <summary>Creates an item with stock through the real GRN flow.</summary>
        public (int Item, int Batch) Stock(int qty = 10, long price = 2500, long cost = 2000, int expiryDays = 365,
                                           bool schedule3 = false, bool nonReturnable = false, string barcode = null, int discountBps = 0)
        {
            var owner = Login("owner", "SEED");
            int n = ++_seq;
            var sup = owner.Get("suppliers").Body["suppliers"];
            int supplier = ((JArray)sup).Count > 0 ? (int)sup[0]["id"] : (int)owner.Ok("suppliers", new { name = "Supplier" })["id"];
            int item = (int)owner.Ok("items", new
            {
                code = "IT" + n, name = "Medicine " + n, is_schedule3 = schedule3, is_non_returnable = nonReturnable,
                barcode, allowed_discount_bps = discountBps
            })["id"];
            var grn = owner.Ok("grns", new
            {
                supplier_id = supplier, invoice_no = "INV" + n, invoice_date = Date(0),
                invoice_gross_cents = qty * cost, invoice_discount_cents = 0, invoice_total_cents = qty * cost,
                lines = new[] { new { item_id = item, batch_no = "B" + n, expiry_date = Date(Math.Max(expiryDays, 0)), ordered_qty = qty, received_qty = qty,
                                      free_qty = 0, unit_cost_cents = cost, selling_price_cents = price, wholesale_price_cents = price } }
            });
            owner.Ok($"grns/{grn["id"]}/confirm");
            if (expiryDays < 0) Sql($"UPDATE batches SET expiry_date='{Date(expiryDays)}' WHERE item_id={item}");
            return (item, (int)Count($"SELECT id FROM batches WHERE item_id={item}"));
        }

        public static object Line((int Item, int Batch) s, int qty = 1, long price = 2500)
            => new { item_id = s.Item, batch_id = s.Batch, qty, unit_price_cents = price };

        public static object Cash(long cents) => new[] { new { method = "cash", amount_cents = cents } };

        public int Remaining((int Item, int Batch) s) => (int)Count($"SELECT remaining_qty FROM batches WHERE id={s.Batch}");

        public void Dispose()
        {
            _host.Dispose();
            SQLiteConnection.ClearAllPools();
            try { Directory.Delete(DataDir, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }
}
