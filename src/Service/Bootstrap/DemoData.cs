using System;
using System.Collections.Generic;
using System.Data.SQLite;
using System.Globalization;
using System.IO;
using System.Linq;
using Madara.Shared;
using Newtonsoft.Json;

namespace Madara.Service
{
    /// <summary>
    /// Sample data for looking round the system: MadaraService --seed-demo [--days 90].
    /// Only runs on an empty database, never in the shop's default folder, and not where someone already has a login
    /// unless the seeder itself created that database (see <see cref="Marker"/>). The SQL mirrors the handlers (they stamp "now", so they cannot write history):
    /// if a handler changes what it stores, change it here too. Everything goes in one BEGIN IMMEDIATE transaction.
    /// Timestamps follow the handlers: UTC, ISO "…T…Z" where the column default applies, "yyyy-MM-dd HH:mm:ss"
    /// where a handler uses datetime('now').
    /// </summary>
    public static class DemoData
    {
        // username, role, PIN, display name. The first five are the documented demo logins.
        public static readonly (string User, string Role, string Pin, string Name)[] Users =
        {
            ("owner", "owner", "1111", "owner"), ("assistant", "assistant", "2222", "assistant"),
            ("cashier", "cashier", "3333", "cashier"), ("pharmacist", "pharmacist", "4444", "pharmacist"),
            ("preparer", "preparer", "5555", "preparer"),
            ("nimal", "assistant", "6666", "Nimal (demo)"), ("kumari", "cashier", "7777", "Kumari (demo)"),
            ("sanduni", "pharmacist", "8888", "Sanduni (demo)"),
        };

        /// <summary>Left beside a database that the seeder created.</summary>
        public const string Marker = "demo-data.marker";

        public static int Run(string[] args)
        {
            int days = 90;
            int i = Array.IndexOf(args, "--days");
            if (i >= 0 && (i + 1 >= args.Length || !int.TryParse(args[i + 1], out days) || days < 1 || days > 730))
            {
                Console.WriteLine("--days must be a number from 1 to 730.");
                return 1;
            }

            // the shop's default folder is never seeded by accident: the demo PINs are public
            if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("MADARA_DATA")))
            {
                Console.WriteLine("Set MADARA_DATA to a demo folder first. Sample data is never written to the default data folder.");
                return 1;
            }
            string dir = ServiceHost.DefaultDataDir;
            string refused = Refusal(dir);
            if (refused != null)
            {
                Console.WriteLine(refused);
                return 1;
            }
            Console.WriteLine($"Writing {days} days of sample data to {dir} ...");
            var clock = System.Diagnostics.Stopwatch.StartNew();
            try
            {
                if (!File.Exists(Path.Combine(dir, "madara.db")))
                {
                    Directory.CreateDirectory(dir);
                    File.WriteAllText(Path.Combine(dir, Marker), "This folder holds sample data. The demo PINs are public: never use it for the shop.");
                }
                Console.WriteLine(Seed(dir, days));
                Console.WriteLine("Adding customers, purchase orders, cheques and the other sample records ...");
                DemoExtras.Add(dir);
            }
            catch (InvalidOperationException ex)
            {
                Console.WriteLine(ex.Message);
                // the trading data commits as one, the records added after it do not
                if (ex.Message.StartsWith("sample data:", StringComparison.Ordinal))
                    Console.WriteLine("The sample data is incomplete: start again with a new, empty data folder.");
                return 1;
            }
            Console.WriteLine($"Done in {clock.Elapsed.TotalSeconds:0.0} s.");
            return 0;
        }

        /// <summary>Why sample data must not go into this folder, or null when it may. Writes nothing.</summary>
        public static string Refusal(string dataDir)
        {
            string Full(string path) => Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            if (string.Equals(Full(dataDir), Full(ServiceHost.ProgramDataDir), StringComparison.OrdinalIgnoreCase))
                return "Refused: that is the shop's own data folder. Choose a demo folder. Nothing was changed.";

            string db = Path.Combine(dataDir, "madara.db");
            if (!File.Exists(db) || File.Exists(Path.Combine(dataDir, Marker))) return null;
            try
            {
                var source = new SQLiteConnectionStringBuilder { DataSource = Full(db), ReadOnly = true, Pooling = false };
                using (var conn = new SQLiteConnection(source.ConnectionString))
                {
                    conn.Open();
                    if (conn.Long("SELECT COUNT(*) FROM sqlite_master WHERE type='table' AND name='users'") == 0 ||
                        conn.Long("SELECT COUNT(*) FROM users") == 0) return null;
                }
            }
            catch (SQLiteException ex)
            {
                return $"Refused: the database in that folder could not be checked ({ex.Message}). Nothing was changed.";
            }
            return "Refused: the database in that folder already has users. Sample data only goes into a new, empty data folder. Nothing was changed.";
        }

        /// <summary>Fills an empty database and returns a printable summary. Throws InvalidOperationException if it is not empty.</summary>
        public static string Seed(string dataDir, int days) => Seed(dataDir, days, DateTime.Now);

        /// <summary>For tests: seeds as if the local time were <paramref name="now"/>.</summary>
        internal static string Seed(string dataDir, int days, DateTime now)
        {
            ServiceHost.OpenData(dataDir);
            using (var conn = Db.Open())
            {
                RequireEmpty(conn);
                // bcrypt is slow on purpose: hash before taking the write lock
                var hashes = Users.Select(u => Credentials.Hash(u.Pin)).ToArray();
                bool ownerExisted = false;
                Db.WithImmediate(conn, () =>
                {
                    RequireEmpty(conn);
                    ownerExisted = conn.Long("SELECT COUNT(*) FROM users WHERE username='owner'") > 0;
                    new Seeder(conn, days, hashes, now).Run();
                });
                return Summary(conn, ownerExisted);
            }
        }

        private static void RequireEmpty(SQLiteConnection conn)
        {
            var used = new[] { "bills", "items", "suppliers", "item_prices", "grns", "batches", "slips", "shifts",
                               "cash_movements", "prescriptions", "credit_notes", "customers" }
                .Where(t => conn.Long($"SELECT COUNT(*) FROM {t}") > 0).ToList();
            // --bootstrap leaves at most one user, the owner
            if (conn.Long("SELECT COUNT(*) FROM users") > 1 || conn.Long("SELECT COUNT(*) FROM users WHERE role<>'owner'") > 0)
                used.Add("users");
            if (used.Count > 0)
                throw new InvalidOperationException(
                    $"Refused: this database already has data ({string.Join(", ", used)}). Sample data only goes into a new, empty data folder. Nothing was changed.");
        }

        private static string Summary(SQLiteConnection conn, bool ownerExisted)
        {
            long N(string table, string where = "1=1") => conn.Long($"SELECT COUNT(*) FROM {table} WHERE {where}");
            var lines = new List<string>
            {
                $"Items {N("items")}, suppliers {N("suppliers")}, goods received {N("grns")}, batches {N("batches")}",
                $"Bills {N("bills")} ({N("bills", "status='dispensed'")} dispensed, {N("bills", "status='paid'")} waiting, " +
                    $"{N("bills", "status='cancelled'")} cancelled), credit notes {N("credit_notes")}",
                $"Shifts {N("shifts")}, prescriptions {N("prescriptions")}, open slips {N("slips", "status='open'")}",
                $"Sales (without cancelled bills) LKR {Money.Format(conn.Long("SELECT COALESCE(SUM(net_cents),0) FROM bills WHERE status<>'cancelled'"))}",
                "Demo logins (username / PIN):",
            };
            lines.AddRange(Users.Select(u => u.User == "owner" && ownerExisted
                ? "  owner / (the PIN you chose earlier, unchanged)"
                : $"  {u.User} / {u.Pin}  ({u.Role})"));
            return string.Join(Environment.NewLine, lines);
        }

        // ─────────────────────────────────────────────────────────────────────
        private enum Stock { Healthy, Out, Low, Expiring30, Expiring90, HasExpired }

        private class Item
        {
            public long Id, Price, Cost;
            public string Name, Generic, Maker, Unit, Rack;
            public char Form;
            public bool Schedule3, NonReturnable, Fast;
            public int Pack, Supplier, DiscountBps, MinStock, Weight;
            public Stock State;
            public readonly List<Batch> Batches = new List<Batch>();   // oldest delivery first = first expiry first
        }

        private class Batch { public long Id; public int Remaining, Reserved; public string Expiry; }

        private class Sale
        {
            public DateTime At;
            public readonly List<(Item Item, int Qty)> Wants = new List<(Item, int)>();
        }

        private class Line { public Item Item; public Batch Batch; public int Qty; public long SlipLineId; }

        private class Bill
        {
            public long Id, Net, Cash;
            public string No;
            public DateTime PaidAt;
            public bool Discounted;
            public List<Line> Lines;
        }

        private class Seeder
        {
            private readonly SQLiteConnection _conn;
            private readonly Random _rnd = new Random(20261230);   // fixed seed: same shop every run
            private readonly int _days;
            private readonly string[] _hashes;
            private readonly DateTime _now, _today;
            private readonly Dictionary<string, long> _users = new Dictionary<string, long>();
            private readonly List<Item> _items = new List<Item>();
            private readonly List<long> _suppliers = new List<long>();
            private readonly List<(DateTime At, Bill Bill)> _returns = new List<(DateTime, Bill)>();
            private int[] _cumulative;
            private long _grnCount, _batchCount, _billCount;

            public Seeder(SQLiteConnection conn, int days, string[] hashes, DateTime now)
            {
                _now = now;
                _today = now.Date;
                _conn = conn;
                _days = days;
                _hashes = hashes;
            }

            private DateTime FirstDay => _today.AddDays(1 - _days);

            /// <summary>As the shop prints them on its own report header.</summary>
            private void SetShopDetails()
            {
                foreach (var (key, value) in new[] { ("shop_name", "MADARA PHARMACY"), ("shop_address", "NO. 19, HETTIPOLA ROAD, KULIYAPITIYA."),
                                                     ("shop_phone", "0372281340"), ("shop_email", "madarapharmacy@gmail.com") })
                    _conn.Exec("UPDATE settings SET value=@v WHERE key=@k", ("@v", value), ("@k", key));
            }

            public void Run()
            {
                SetShopDetails();
                CreateUsers();
                CreateSuppliers();
                BuildItems();
                var plan = PlanSales();
                AssignStockStates();
                var deliveries = PlanDeliveries(plan);
                SaveItems();
                Trade(plan, deliveries);
                OpenSlips();
                SetDamagedAside();
                SetCreditLimits();
            }

            /// <summary>A few units of some batches are damaged, as the stock adjustment screen records it.</summary>
            private void SetDamagedAside()
            {
                long user = _users["preparer"];
                var batches = _conn.Rows(@"SELECT b.id, b.item_id, b.remaining_qty FROM batches b
                        WHERE b.expiry_date > @d AND b.remaining_qty - COALESCE((SELECT SUM(qty) FROM stock_reservations r
                              WHERE r.batch_id=b.id AND r.released_at IS NULL),0) >= 10 ORDER BY b.id LIMIT 6",
                    r => new { Id = r.Num(0), Item = r.Num(1), Remaining = r.Num(2) }, ("@d", Day(_today)));
                for (int k = 0; k < batches.Count; k++)
                {
                    var b = batches[k];
                    int qty = 1 + k % 3;
                    _conn.Exec("UPDATE batches SET remaining_qty=remaining_qty-@q, damaged_qty=damaged_qty+@q WHERE id=@b", ("@q", qty), ("@b", b.Id));
                    long id = _conn.Insert(@"INSERT INTO stock_adjustments(batch_id,item_id,qty_before,qty_after,qty_change,reason,note,adjusted_by,adjusted_at,damaged_change)
                                             VALUES(@b,@i,@o,@o-@q,-@q,'damaged','Broken in storage',@u,@at,@q)",
                        ("@b", b.Id), ("@i", b.Item), ("@o", b.Remaining), ("@q", qty), ("@u", user), ("@at", Iso(_now)));
                    Audit(user, "stock_adjust", "batch", b.Id, _now, new { damaged_qty = qty, id });
                }
            }

            /// <summary>Some suppliers have a credit limit; one of those owed money is already over it.</summary>
            private void SetCreditLimits()
            {
                var owed = _conn.Rows(@"SELECT s.id,
                          COALESCE((SELECT SUM(invoice_total_cents) FROM grns WHERE supplier_id=s.id AND status='confirmed'),0)
                        - COALESCE((SELECT SUM(total_cents) FROM supplier_returns WHERE supplier_id=s.id AND status='confirmed'),0)
                        - COALESCE((SELECT SUM(amount_cents) FROM supplier_payments WHERE supplier_id=s.id),0)
                        FROM suppliers s WHERE s.credit_days>0 ORDER BY 2 DESC, s.id",
                    r => new { Id = r.Num(0), Cents = r.Num(1) });
                for (int k = 0; k < owed.Count && k < 4; k++)
                {
                    // the first: four fifths of what is owed; the others: room to spare, in whole thousands of rupees
                    long limit = k == 0 && owed[k].Cents > 0 ? owed[k].Cents * 4 / 5
                        : (Math.Max(0, owed[k].Cents) / 100000 + 100) * 100000;
                    _conn.Exec("UPDATE suppliers SET credit_limit_cents=@l WHERE id=@s", ("@l", limit), ("@s", owed[k].Id));
                }
            }

            // ── master data ──────────────────────────────────────────────────
            private void CreateUsers()
            {
                var created = FirstDay.AddDays(-2).AddHours(9);
                for (int u = 0; u < Users.Length; u++)
                {
                    var user = Users[u];
                    var found = _conn.Scalar("SELECT id FROM users WHERE username=@u", ("@u", user.User));
                    long id;
                    if (found != null) id = Convert.ToInt64(found);
                    else
                    {
                        id = _conn.Insert("INSERT INTO users(username,display_name,pin_hash,role,active,created_at) VALUES(@u,@d,@p,@r,1,@at)",
                            ("@u", user.User), ("@d", user.Name), ("@p", _hashes[u]), ("@r", user.Role), ("@at", Iso(created)));
                        Audit(null, "user_create", "user", id, created, new { username = user.User, role = user.Role });
                    }
                    _users[user.User] = id;
                }
                // the preparer is the chosen person who enters goods received
                _conn.Exec("UPDATE users SET can_manage_stock=1 WHERE username='preparer'");
            }

            private void CreateSuppliers()
            {
                string[] names =
                {
                    "Lanka Medi Distributors (demo)", "Sunrise Pharma Agencies (demo)", "Hill Country Healthcare (demo)",
                    "Ocean View Medical Supplies (demo)", "Green Leaf Wellness (demo)", "Central Drug House (demo)",
                    "Blue Lotus Traders (demo)", "Southern Care Distributors (demo)", "City Surgical Stores (demo)",
                    "Little Star Baby Products (demo)",
                };
                var at = FirstDay.AddDays(-2).AddHours(10);
                for (int s = 0; s < names.Length; s++)
                {
                    long id = _conn.Insert(@"INSERT INTO suppliers(name,phone,address,rep_name,rep_phone,payment_terms,credit_days,cheque_payee,created_at)
                                             VALUES(@n,@p,@a,@rn,@rp,@t,@cr,@n,@at)",
                        ("@n", names[s]), ("@p", $"011-000{s:D4}"), ("@a", $"{12 + s} Sample Road, Colombo"),
                        ("@rn", "Demo Rep " + (char)('A' + s)), ("@rp", $"070-000{s:D4}"), ("@t", s % 3 == 0 ? "Cash" : "30 days"), ("@cr", s % 3 == 0 ? 0 : 30),
                        ("@at", Iso(at)));
                    _suppliers.Add(id);
                    Audit(_users["preparer"], "supplier_create", "supplier", id, at, new { name = names[s] });
                }
            }

            private void BuildItems()
            {
                var shelf = new Dictionary<char, int>();
                foreach (var row in DemoCatalogue.Rows)
                {
                    var f = row.Split('|');
                    var item = new Item
                    {
                        Name = f[0], Generic = f[1], Maker = f[2], Form = f[3][0], Price = long.Parse(f[4], CultureInfo.InvariantCulture),
                        Schedule3 = f[3].Contains("3"), NonReturnable = f[3].Contains("N"), Fast = f[3].Contains("*"),
                    };
                    item.Cost = item.Price * _rnd.Next(68, 86) / 100;
                    item.Unit = item.Form == 'T' ? "tablet" : item.Form == 'C' ? "capsule" : item.Form == 'S' || item.Form == 'D' ? "bottle"
                              : item.Form == 'K' ? "sachet" : item.Form == 'O' ? "tube" : item.Form == 'I' ? "unit" : "pack";
                    item.Pack = item.Form == 'T' || item.Form == 'C' ? (item.Price > 2000 ? 30 : 100) : item.Form == 'K' ? 25 : 1;
                    shelf.TryGetValue(item.Form, out int n);
                    shelf[item.Form] = n + 1;
                    item.Rack = $"{"ABCDEFGH"["TCSIKODB".IndexOf(item.Form)]}{n / 12 + 1}-{n % 12 + 1}";
                    item.Supplier = _rnd.Next(10);
                    item.DiscountBps = _rnd.Next(100) < 30 ? new[] { 300, 500, 800, 1000 }[_rnd.Next(4)] : 0;
                    item.Weight = item.Schedule3 ? 2 : item.Price > 100000 ? 1 : item.Fast ? _rnd.Next(30, 60) : _rnd.Next(3, 16);
                    _items.Add(item);
                }
                _cumulative = new int[_items.Count];
                for (int k = 0, sum = 0; k < _items.Count; k++) _cumulative[k] = sum += _items[k].Weight;
            }

            private Item PickItem()
            {
                int at = Array.BinarySearch(_cumulative, _rnd.Next(_cumulative[_cumulative.Length - 1]) + 1);
                return _items[at < 0 ? ~at : at];
            }

            private int PickQty(Item item)
            {
                switch (item.Form)
                {
                    case 'T': case 'C': return item.Price > 2000 ? _rnd.Next(1, 4) * 5 : new[] { 6, 10, 10, 12, 20, 20, 30, 60 }[_rnd.Next(8)];
                    case 'K': return _rnd.Next(1, 6);
                    default: return _rnd.Next(100) < 88 ? 1 : 2;
                }
            }

            // ── what will be sold, decided first so that stock never runs short ──
            private List<Sale>[] PlanSales()
            {
                var plan = new List<Sale>[_days];
                for (int d = 0; d < _days; d++)
                {
                    var date = FirstDay.AddDays(d);
                    var from = date.AddHours(8);
                    var to = date.AddHours(21).AddMinutes(30);
                    double share = 1;
                    if (date == _today)
                    {
                        // nothing in the future; seeding early in the morning still leaves some bills "today"
                        if (_now < from.AddHours(1)) from = date;
                        if (_now < to) to = _now;
                        share = Math.Min(1, Math.Max(0, (to - from).TotalHours / 13.5));
                    }
                    double month = 1 + 0.18 * Math.Sin(date.DayOfYear / 58.0);
                    double weekend = date.DayOfWeek == DayOfWeek.Saturday || date.DayOfWeek == DayOfWeek.Sunday ? 1.3 : 1;
                    int count = (int)Math.Max(25, Math.Min(70, _rnd.Next(30, 52) * month * weekend));
                    if (date == _today) count = Math.Max(8, (int)(count * share));

                    var sales = new List<Sale>();
                    for (int b = 0; b < count; b++)
                    {
                        // half the trade is in the evening
                        double hours = _rnd.Next(100) < 50 ? 8.5 + _rnd.NextDouble() * 4.5 : _rnd.NextDouble() * 13.5;
                        double part = date == _today ? _rnd.NextDouble() : hours / 13.5;
                        var sale = new Sale { At = from.AddSeconds((date == _today ? to - from : TimeSpan.FromHours(13.5)).TotalSeconds * part) };
                        int roll = _rnd.Next(100);
                        int wanted = roll < 30 ? 1 : roll < 55 ? 2 : roll < 75 ? 3 : roll < 87 ? 4 : roll < 95 ? 5 : 6;
                        while (sale.Wants.Count < wanted)
                        {
                            var item = PickItem();
                            if (sale.Wants.All(w => w.Item != item)) sale.Wants.Add((item, PickQty(item)));
                        }
                        sales.Add(sale);
                    }
                    plan[d] = sales.OrderBy(s => s.At).ToList();
                }
                return plan;
            }

            private void AssignStockStates()
            {
                var pool = _items.Where(i => !i.Schedule3).OrderBy(_ => _rnd.Next()).ToList();
                int next = 0;
                foreach (var (state, count) in new[] { (Stock.Out, 8), (Stock.Low, 16), (Stock.Expiring30, 10),
                                                       (Stock.Expiring90, 18), (Stock.HasExpired, 6) })
                    for (int k = 0; k < count; k++) pool[next++].State = state;
            }

            private class Delivery { public Item Item; public int Qty; public string Expiry; public bool Dead; }

            /// <summary>Per day index (-1 = opening stock) and supplier: what arrives. Quantities cover the planned sales.</summary>
            private SortedDictionary<(int Day, int Supplier), List<Delivery>> PlanDeliveries(List<Sale>[] plan)
            {
                var demand = _items.ToDictionary(i => i, _ => new int[_days]);
                for (int d = 0; d < _days; d++)
                    foreach (var want in plan[d].SelectMany(s => s.Wants))
                        demand[want.Item][d] += want.Qty;

                var result = new SortedDictionary<(int, int), List<Delivery>>();
                void Add(int day, Delivery x)
                {
                    var key = (day, x.Item.Supplier);
                    if (!result.TryGetValue(key, out var list)) result[key] = list = new List<Delivery>();
                    list.Add(x);
                }

                foreach (var item in _items)
                {
                    int total = demand[item].Sum();
                    item.MinStock = item.State == Stock.Low || _rnd.Next(100) < 88
                        ? Math.Max(item.Form == 'T' || item.Form == 'C' ? 30 : 3, total * 6 / _days) : 0;
                    int left = item.State == Stock.Out ? 0
                             : item.State == Stock.Low ? _rnd.Next(1, item.MinStock + 1)
                             : (int)(item.MinStock * (1.5 + _rnd.NextDouble() * 2.5)) + (item.Form == 'T' || item.Form == 'C' ? 60 : 8);

                    // the supplier calls every 14 days; slow lines are reordered every other visit
                    int step = item.Fast ? 14 : 28;
                    var days = new List<int> { -1 };
                    for (int d = 3 + item.Supplier; d < _days - 1; d += step) days.Add(d);
                    var quantities = days.Select((day, k) =>
                    {
                        int from = Math.Max(0, day), to = k + 1 < days.Count ? days[k + 1] : _days;
                        return demand[item].Skip(from).Take(to - from).Sum();
                    }).ToList();
                    int last = quantities.FindLastIndex(q => q > 0);
                    quantities[Math.Max(0, last)] += left;

                    int expiry = item.State == Stock.Expiring30 ? _rnd.Next(5, 30)
                               : item.State == Stock.Expiring90 ? _rnd.Next(35, 90) : _rnd.Next(200, 600);
                    for (int k = 0; k < days.Count; k++)
                    {
                        if (quantities[k] == 0) continue;
                        Add(days[k], new Delivery { Item = item, Qty = quantities[k], Expiry = Day(_today.AddDays(expiry)) });
                        if (item.State != Stock.Expiring30 && item.State != Stock.Expiring90)
                            expiry = Math.Min(730, expiry + _rnd.Next(5, 40));
                    }
                    // old stock nobody rotated: received with the opening stock, never sold, now past its date
                    if (item.State == Stock.HasExpired)
                        Add(-1, new Delivery { Item = item, Qty = _rnd.Next(6, 30), Dead = true,
                                               Expiry = Day(_today.AddDays(-_rnd.Next(1, Math.Max(2, Math.Min(45, _days))))) });
                }
                return result;
            }

            private void SaveItems()
            {
                var at = FirstDay.AddDays(-2).AddHours(11);
                int n = 0;
                foreach (var i in _items)
                {
                    n++;
                    i.Id = _conn.Insert(@"INSERT INTO items(code,name,generic_name,manufacturer,rack_location,pack_size,unit_name,order_pack_size,
                                            order_price_cents,min_stock,max_stock,is_schedule3,is_non_returnable,created_at,updated_at)
                                          VALUES(@c,@n,@g,@m,@r,@p,@u,@p,@op,@min,@max,@s,@nr,@at,@at)",
                        ("@c", $"P{n:D4}"), ("@n", i.Name), ("@g", i.Generic), ("@m", i.Maker), ("@r", i.Rack), ("@p", i.Pack), ("@u", i.Unit),
                        ("@op", checked(i.Cost * i.Pack)), ("@min", i.MinStock), ("@max", i.MinStock * 5), ("@s", i.Schedule3 ? 1 : 0),
                        ("@nr", i.NonReturnable ? 1 : 0), ("@at", Iso(at)));
                    _conn.Exec("INSERT INTO item_barcodes(item_id,barcode) VALUES(@i,@b)", ("@i", i.Id), ("@b", Barcode(n)));
                    // priced from the start: a line with no planned sales gets no delivery to price it
                    _conn.Exec(@"INSERT INTO item_prices(item_id,effective_from,cost_cents,selling_price_cents,wholesale_price_cents,
                                   margin_pct,allowed_discount_pct,created_by) VALUES(@i,@at,@c,@s,@w,0,@d,@u)",
                        ("@i", i.Id), ("@at", Iso(at)), ("@c", i.Cost), ("@s", i.Price), ("@w", i.Price * 95 / 100),
                        ("@d", i.DiscountBps), ("@u", _users["preparer"]));
                    Audit(_users["preparer"], "item_create", "item", i.Id, at, new { code = $"P{n:D4}", name = i.Name });
                }
            }

            /// <summary>Sample EAN-13 in the Sri Lankan 479 range.</summary>
            private static string Barcode(int n)
            {
                string body = "479" + n.ToString("D9", CultureInfo.InvariantCulture);
                int sum = body.Select((c, k) => (c - '0') * (k % 2 == 0 ? 1 : 3)).Sum();
                return body + (10 - sum % 10) % 10;
            }

            private void Receive(int supplier, List<Delivery> lines, DateTime at)
            {
                long user = _users["preparer"];
                long grn = _conn.Insert(@"INSERT INTO grns(supplier_id,invoice_no,invoice_date,status,received_by,received_at)
                                          VALUES(@s,@i,@d,'confirmed',@u,@at)",
                    ("@s", _suppliers[supplier]), ("@i", $"INV-{1000 + ++_grnCount}"), ("@d", Day(at)), ("@u", user), ("@at", Iso(at)));
                long value = 0;
                foreach (var x in lines)
                {
                    var i = x.Item;
                    string batchNo = $"B{at:yyMM}-{++_batchCount:D4}";
                    int free = x.Qty >= 100 && _rnd.Next(100) < 10 ? x.Qty / 20 : 0;
                    long wholesale = i.Price * 95 / 100;
                    _conn.Exec(@"INSERT INTO grn_lines(grn_id,item_id,batch_no,expiry_date,ordered_qty,received_qty,free_qty,
                                   unit_cost_cents,selling_price_cents,wholesale_price_cents,pack_size,line_total_cents,retail_price_cents)
                                 VALUES(@g,@i,@b,@e,@q,@q,@f,@c,@s,@w,@ps,@lt,@rp)",
                        ("@ps", i.Pack), ("@lt", (x.Qty - free) * i.Cost), ("@rp", i.Price * i.Pack), ("@g", grn), ("@i", i.Id), ("@b", batchNo), ("@e", x.Expiry), ("@q", x.Qty - free), ("@f", free),
                        ("@c", i.Cost), ("@s", i.Price), ("@w", wholesale));
                    long batch = _conn.Insert(@"INSERT INTO batches(item_id,batch_no,expiry_date,received_qty,remaining_qty,free_qty,cost_cents,
                                                  supplier_id,grn_id,created_at) VALUES(@i,@b,@e,@q,@q,@f,@c,@s,@g,@at)",
                        ("@f", free), ("@i", i.Id), ("@b", batchNo), ("@e", x.Expiry), ("@q", x.Qty), ("@c", i.Cost),
                        ("@s", _suppliers[supplier]), ("@g", grn), ("@at", Iso(at)));
                    _conn.Exec(@"INSERT INTO item_prices(item_id,effective_from,cost_cents,selling_price_cents,wholesale_price_cents,
                                   margin_pct,allowed_discount_pct,created_by) VALUES(@i,@at,@c,@s,@w,0,@d,@u)",
                        ("@i", i.Id), ("@at", Iso(at)), ("@c", i.Cost), ("@s", i.Price), ("@w", wholesale), ("@d", i.DiscountBps), ("@u", user));
                    if (!x.Dead) i.Batches.Add(new Batch { Id = batch, Remaining = x.Qty, Expiry = x.Expiry });
                    value += (x.Qty - free) * i.Cost;
                }
                // as goods received records it: free units cost nothing, and the due date follows the supplier's credit days
                // every fifth invoice shows VAT on top; the cash suppliers (every third) are paid as the goods arrive
                long vat = _grnCount % 5 == 0 ? value * 18 / 100 : 0;
                bool paidNow = supplier % 3 == 0;
                _conn.Exec(@"UPDATE grns SET invoice_gross_cents=@v, invoice_discount_cents=0, invoice_total_cents=@v+@vat,
                               vat_cents=@vat, cash_bill=@cash,
                               due_date=(SELECT CASE WHEN credit_days>0 THEN date(grns.invoice_date, '+'||credit_days||' days') END
                                         FROM suppliers WHERE id=grns.supplier_id)
                             WHERE id=@g", ("@v", value), ("@vat", vat), ("@cash", paidNow && value + vat < 1000000 ? 1 : 0), ("@g", grn));
                Audit(user, "grn_confirm", "grn", grn, at, new { lines = lines.Count });
                if (paidNow) PayOnReceipt(_suppliers[supplier], grn, value + vat, _grnCount % 2 == 0, user, at);
            }

            /// <summary>Same writes as SupplierHandler.PayOnReceipt.</summary>
            private void PayOnReceipt(long supplier, long grn, long net, bool cheque, long user, DateTime at)
            {
                string chequeNo = cheque ? $"{100000 + grn}" : null;
                long id = _conn.Insert(@"INSERT INTO supplier_payments(supplier_id,amount_cents,method,cheque_no,cheque_date,note,paid_by,paid_at,payee)
                                         VALUES(@s,@a,@m,@cn,@cd,@n,@u,@at,(SELECT cheque_payee FROM suppliers WHERE id=@s AND @m='cheque'))",
                    ("@s", supplier), ("@a", net), ("@m", cheque ? "cheque" : "cash"), ("@cn", chequeNo), ("@cd", cheque ? Day(at) : null),
                    ("@n", "Paid on receipt, GRN " + grn), ("@u", user), ("@at", Iso(at)));
                _conn.Exec("INSERT INTO supplier_payment_allocations(payment_id,grn_id,amount_cents) VALUES(@p,@g,@a)",
                    ("@p", id), ("@g", grn), ("@a", net));
                Audit(user, "supplier_payment", "supplier_payment", id, at, new { supplier_id = supplier, amount_cents = net, cheque_no = chequeNo });
            }

            // ── day by day trading ───────────────────────────────────────────
            private void Trade(List<Sale>[] plan, SortedDictionary<(int Day, int Supplier), List<Delivery>> deliveries)
            {
                foreach (var g in deliveries.Where(x => x.Key.Day < 0))
                    Receive(g.Key.Supplier, g.Value, FirstDay.AddDays(-1).AddHours(14).AddMinutes(g.Key.Supplier * 10));

                for (int d = 0; d < _days; d++)
                {
                    var date = FirstDay.AddDays(d);
                    bool today = date == _today;
                    var sales = plan[d];
                    var opens = date.AddHours(7).AddMinutes(45 + _rnd.Next(14));
                    if (sales.Count > 0 && opens >= sales[0].At) opens = sales[0].At.AddSeconds(-30);
                    if (opens > _now) opens = _now;
                    var closes = date.AddHours(21).AddMinutes(35 + _rnd.Next(20));

                    foreach (var g in deliveries.Where(x => x.Key.Day == d))
                        Receive(g.Key.Supplier, g.Value, opens.AddSeconds(g.Key.Supplier));

                    // one till; a second cashier covers one day a week, never today
                    long cashier = _users[!today && d % 7 == 3 ? "kumari" : "cashier"];
                    long opening = 500000;
                    long shift = _conn.Insert("INSERT INTO shifts(opened_by,opened_at,opening_cash_cents) VALUES(@u,@at,@c)",
                        ("@u", cashier), ("@at", Iso(opens)), ("@c", opening));
                    Audit(cashier, "shift_open", "shift", shift, opens, new { OpeningCashCents = opening });

                    var events = new List<(DateTime At, Action Do)>();
                    for (int k = 0; k < sales.Count; k++)
                    {
                        var sale = sales[k];
                        bool waiting = today && k >= sales.Count - 5;       // still to be dispensed
                        events.Add((sale.At, () => Sell(sale, shift, cashier, waiting, today ? _now : closes, events)));
                    }
                    var open = today ? _now : closes;
                    DateTime During() => opens.AddSeconds(Math.Max(0, (open - opens).TotalSeconds) * _rnd.NextDouble());
                    void Move(int chance, string type, int fromRupees, int toRupees, string reason)
                    {
                        if (_rnd.Next(100) >= chance) return;
                        var at = During();
                        long cents = _rnd.Next(fromRupees / 50, toRupees / 50 + 1) * 5000L;
                        events.Add((at, () => Movement(shift, cashier, type, cents, reason, at)));
                    }
                    Move(20, "paid_in", 500, 2000, "Small change added to the drawer");
                    Move(45, "petty", 100, 600, "Tea and cleaning supplies");
                    Move(12, "expense", 300, 1500, "Delivery three-wheeler hire");
                    Move(8, "paid_out", 1000, 3000, "Paid supplier rep in cash");

                    foreach (var r in _returns.Where(r => r.At.Date == date && r.At <= _now).ToList())
                        events.Add((r.At, () => Return(r.Bill, shift, cashier, r.At)));

                    // an abandoned slip now and then, so the slip history has more than paid ones
                    if (sales.Count > 0 && _rnd.Next(100) < 25)
                    {
                        var at = sales[_rnd.Next(sales.Count)].At;
                        events.Add((at, () => AbandonedSlip(at, _rnd.Next(2) == 0 ? "cancelled" : "expired")));
                    }

                    // events can add later ones (a cancellation), so take the earliest each time
                    while (events.Count > 0)
                    {
                        int first = 0;
                        for (int k = 1; k < events.Count; k++) if (events[k].At < events[first].At) first = k;
                        var next = events[first];
                        events.RemoveAt(first);
                        next.Do();
                    }

                    if (!today) CloseShift(shift, cashier, closes);
                }
            }

            private List<Line> TakeStock(List<(Item Item, int Qty)> wants)
            {
                var lines = new List<Line>();
                foreach (var (item, qty) in wants)
                {
                    int need = qty;
                    foreach (var batch in item.Batches)
                    {
                        int take = Math.Min(need, batch.Remaining - batch.Reserved);
                        if (take <= 0) continue;
                        lines.Add(new Line { Item = item, Batch = batch, Qty = take });
                        if ((need -= take) == 0) break;
                    }
                }
                return lines;
            }

            private (long Id, string No) Slip(List<Line> lines, long by, DateTime at, DateTime expires, string status, long? rx, DateTime? released)
            {
                long id = _conn.Insert(@"INSERT INTO slips(slip_no,prescription_id,status,created_by,created_at,expires_at)
                                         VALUES('tmp-'||hex(randomblob(8)),@rx,@st,@u,@at,@e)",
                    ("@rx", rx), ("@st", status), ("@u", by), ("@at", Iso(at)), ("@e", Sql(expires)));
                string no = $"SL{id:D6}";
                _conn.Exec("UPDATE slips SET slip_no=@n WHERE id=@id", ("@n", no), ("@id", id));
                foreach (var l in lines)
                {
                    l.SlipLineId = _conn.Insert(@"INSERT INTO slip_lines(slip_id,item_id,batch_id,qty,unit_price_cents,line_total_cents)
                                                  VALUES(@s,@i,@b,@q,@p,@t)",
                        ("@s", id), ("@i", l.Item.Id), ("@b", l.Batch.Id), ("@q", l.Qty), ("@p", l.Item.Price), ("@t", checked(l.Item.Price * l.Qty)));
                    _conn.Exec(@"INSERT INTO stock_reservations(slip_id,batch_id,qty,reserved_at,expires_at,released_at)
                                 VALUES(@s,@b,@q,@at,@e,@r)",
                        ("@s", id), ("@b", l.Batch.Id), ("@q", l.Qty), ("@at", Iso(at)), ("@e", Sql(expires)),
                        ("@r", released.HasValue ? Sql(released.Value) : null));
                }
                return (id, no);
            }

            private int SlipMinutes => Db.GetIntSetting(_conn, "slip_expiry_minutes", 30);

            private long Counter() => _users[_rnd.Next(3) == 0 ? "nimal" : "assistant"];

            private long Prescription(List<Line> lines, DateTime at)
            {
                long by = _users[_rnd.Next(4) == 0 ? "sanduni" : "pharmacist"];
                int n = _rnd.Next(1, 61);
                long id = _conn.Insert(@"INSERT INTO prescriptions(patient_name_enc,patient_age,doctor_name,slmc_no,notes_enc,created_at,created_by)
                                         VALUES(@n,@a,@d,@s,@no,@at,@u)",
                    ("@n", Crypto.Encrypt($"Demo Patient {n:D2}")), ("@a", 18 + n), ("@d", $"Dr. Demo {(char)('A' + n % 8)}"),
                    ("@s", $"DEMO-{1000 + n % 8}"), ("@no", Crypto.Encrypt(_rnd.Next(4) == 0 ? "Sample note: review in one month" : null)),
                    ("@at", Iso(at)), ("@u", by));
                foreach (var l in lines.GroupBy(l => l.Item).Select(g => g.Key))
                    _conn.Exec(@"INSERT INTO prescription_lines(prescription_id,item_id,dose,duration_days,instructions)
                                 VALUES(@p,@i,@d,@du,@ins)",
                        ("@p", id), ("@i", l.Id), ("@d", l.Form == 'T' || l.Form == 'C' ? "1 twice daily" : "As directed"),
                        ("@du", new[] { 3, 5, 7, 14, 30 }[_rnd.Next(5)]), ("@ins", "After meals"));
                Audit(by, "prescription_create", "prescription", id, at);
                return id;
            }

            private void Sell(Sale sale, long shift, long cashier, bool waiting, DateTime limit, List<(DateTime, Action)> events)
            {
                var lines = TakeStock(sale.Wants);
                if (lines.Count == 0) return;
                var paid = sale.At;
                var made = paid.AddSeconds(-_rnd.Next(30, 240));
                long? rx = null;
                if (lines.Any(l => l.Item.Schedule3) || _rnd.Next(1000) < 8) rx = Prescription(lines, made.AddSeconds(-60));
                var slip = Slip(lines, Counter(), made, made.AddMinutes(SlipMinutes), "paid", rx, paid);

                long gross = lines.Sum(l => checked(l.Item.Price * l.Qty));
                string type = "none", reason = null;
                long value = 0, discount = 0;
                string approvedBy = null;
                if (_rnd.Next(100) < 9)
                {
                    long fallback = Db.GetIntSetting(_conn, "max_discount_pct_bps", 500);
                    long allowed = lines.Min(l => l.Item.DiscountBps > 0 ? l.Item.DiscountBps : fallback);
                    bool approval = _rnd.Next(100) < 6;
                    long bps = approval ? allowed + 500 : Math.Min(allowed, new[] { 200, 300, 500 }[_rnd.Next(3)]);
                    if (approval || _rnd.Next(3) != 0) { type = "pct"; value = bps; discount = gross * bps / 10000; }
                    else { type = "amount"; value = gross * bps / 10000 / 100 * 100; discount = value; }
                    if (discount == 0) { type = "none"; value = 0; }
                    else
                    {
                        reason = new[] { "Regular customer", "Senior citizen", "Staff family", "Large prescription" }[_rnd.Next(4)];
                        if (approval) { approvedBy = "owner"; reason += " [approved by owner]"; }
                    }
                }
                long net = gross - discount;

                var payments = Payments(net);
                long tendered = payments.Sum(p => p.Amount), change = tendered - net;
                long id = _conn.Insert(@"
                    INSERT INTO bills(bill_no,slip_id,cashier_id,shift_id,type,status,gross_cents,discount_type,
                                      discount_value,discount_reason,net_cents,paid_cents,change_cents,paid_at,created_at,order_date,order_no)
                    VALUES('tmp-'||hex(randomblob(8)),@sl,@ca,@sh,'normal','paid',@g,@dt,@dv,@dr,@n,@p,@c,@at,@iso,@od,
                           (SELECT COALESCE(MAX(order_no),0)+1 FROM bills WHERE order_date=@od))",
                    ("@sl", slip.Id), ("@ca", cashier), ("@sh", shift), ("@g", gross), ("@dt", type), ("@dv", value), ("@dr", reason),
                    ("@n", net), ("@p", tendered), ("@c", change), ("@at", Sql(paid)), ("@iso", Iso(paid)), ("@od", Day(paid)));
                string billNo = $"BL{id:D6}";
                _conn.Exec("UPDATE bills SET bill_no=@n WHERE id=@id", ("@n", billNo), ("@id", id));
                _billCount++;

                foreach (var l in lines)
                {
                    _conn.Exec(@"INSERT INTO bill_lines(bill_id,slip_line_id,item_id,batch_id,qty,unit_price_cents,line_total_cents)
                                 VALUES(@b,@s,@i,@ba,@q,@u,@t)",
                        ("@b", id), ("@s", l.SlipLineId), ("@i", l.Item.Id), ("@ba", l.Batch.Id), ("@q", l.Qty),
                        ("@u", l.Item.Price), ("@t", l.Item.Price * l.Qty));
                    if (_conn.Exec("UPDATE batches SET remaining_qty=remaining_qty-@q WHERE id=@id AND remaining_qty>=@q",
                            ("@q", l.Qty), ("@id", l.Batch.Id)) != 1)
                        throw new InvalidOperationException("sample data bug: stock ran short");
                    l.Batch.Remaining -= l.Qty;
                }
                foreach (var p in payments)
                    _conn.Exec("INSERT INTO bill_payments(bill_id,method,amount_cents,reference,card_last4,card_company) VALUES(@b,@m,@a,@r,@c,@co)",
                        ("@b", id), ("@m", p.Method), ("@a", p.Amount), ("@r", p.Reference), ("@c", p.Last4),
                        // by bill number, so the random figures of the demo stay as they were
                        ("@co", p.Method == "card" ? new[] { "Visa", "Mastercard", "Visa", "Amex", "Other" }[id % 5] : null));
                Audit(cashier, "bill_create", "bill", id, paid,
                    new { bill_no = billNo, net_cents = net, discount_cents = discount, approved_by = approvedBy });

                var bill = new Bill
                {
                    Id = id, No = billNo, Net = net, PaidAt = paid, Lines = lines, Discounted = discount > 0,
                    Cash = payments.Where(p => p.Method == "cash").Sum(p => p.Amount) - change
                };

                // only the waiting ones stay undispensed: a sale made just before "now" is dispensed by now, not in the future
                var dispensed = paid.AddMinutes(1 + _rnd.Next(10));
                if (dispensed > _now) dispensed = _now;
                bool isDispensed = !waiting;
                if (isDispensed)
                {
                    long pharmacist = _users[_rnd.Next(4) == 0 ? "sanduni" : "pharmacist"];
                    _conn.Exec("UPDATE bills SET status='dispensed',dispensed_at=@at,pharmacist_id=@p WHERE id=@id",
                        ("@at", Sql(dispensed)), ("@p", pharmacist), ("@id", id));
                    Audit(pharmacist, "bill_dispense", "bill", id, dispensed);
                }

                // every so often one is cancelled by the owner, or something comes back later
                var later = paid.AddMinutes(12 + _rnd.Next(90));
                if (!waiting && _billCount % 140 == 17 && later <= limit)
                    events.Add((later, () => Cancel(bill, isDispensed ? "dispensed" : "paid", shift, cashier, later)));
                else if (!waiting && _billCount % 90 == 41 && !bill.Discounted)
                {
                    // same day if the shop is still open, otherwise a morning a few days later
                    int after = _rnd.Next(0, 5);
                    var at = after == 0 ? later : paid.Date.AddDays(after).AddHours(9).AddMinutes(_rnd.Next(60, 600));
                    if (after == 0 && later > limit) at = paid.Date.AddDays(1).AddHours(10);
                    _returns.Add((at, bill));
                    // same-day returns must join the events of the day being processed
                    if (at.Date == paid.Date && at <= _now) events.Add((at, () => Return(bill, shift, cashier, at)));
                }
            }

            private List<(string Method, long Amount, string Reference, string Last4)> Payments(long net)
            {
                var list = new List<(string, long, string, string)>();
                string Code(string prefix) => prefix + _rnd.Next(100000, 999999).ToString(CultureInfo.InvariantCulture);
                string Last4() => _rnd.Next(10000).ToString("D4", CultureInfo.InvariantCulture);
                int roll = _rnd.Next(100);
                if (roll < 76)
                {
                    long note = new long[] { 1, 5000, 10000, 50000, 100000 }[_rnd.Next(5)];
                    list.Add(("cash", (net + note - 1) / note * note, null, null));
                }
                else if (roll < 89) list.Add(("card", net, Code("APR"), Last4()));
                else if (roll < 96) list.Add(("lankaQR", net, Code("QR"), null));
                else if (roll < 98) list.Add(("transfer", net, Code("TR"), null));
                else
                {
                    long card = net / 2;
                    if (card > 0) list.Add(("card", card, Code("APR"), Last4()));
                    list.Add(("cash", net - card, null, null));
                }
                return list;
            }

            /// <summary>Same writes as CreditNoteHandler.Issue.</summary>
            private (long Id, string No) Credit(long billId, long user, string reason, long total,
                                                List<(Line Line, int Qty, bool Back)> lines, DateTime at)
            {
                long id = _conn.Insert(@"INSERT INTO credit_notes(cn_no,original_bill_id,reason,total_cents,status,issued_by,issued_at)
                                         VALUES('tmp-'||hex(randomblob(8)),@b,@r,@t,'open',@u,@at)",
                    ("@b", billId), ("@r", reason), ("@t", total), ("@u", user), ("@at", Iso(at)));
                string no = $"CN{id:D6}";
                _conn.Exec("UPDATE credit_notes SET cn_no=@n WHERE id=@id", ("@n", no), ("@id", id));
                foreach (var (line, qty, back) in lines)
                {
                    _conn.Exec(@"INSERT INTO credit_note_lines(credit_note_id,item_id,batch_id,qty,unit_price_cents,return_stock)
                                 VALUES(@c,@i,@b,@q,@p,@r)",
                        ("@c", id), ("@i", line.Item.Id), ("@b", line.Batch.Id), ("@q", qty), ("@p", line.Item.Price), ("@r", back ? 1 : 0));
                    if (!back) continue;
                    _conn.Exec("UPDATE batches SET remaining_qty=remaining_qty+@q WHERE id=@b", ("@q", qty), ("@b", line.Batch.Id));
                    line.Batch.Remaining += qty;
                }
                return (id, no);
            }

            // items shown as out of or low on stock must stay that way
            private static bool CanRestock(Item i) => i.State != Stock.Out && i.State != Stock.Low;

            private void Cancel(Bill bill, string status, long shift, long cashier, DateTime at)
            {
                long owner = _users["owner"];
                bool back = bill.Lines.All(l => CanRestock(l.Item));
                string reason = new[] { "Wrong item billed", "Customer changed mind at the counter", "Duplicate bill" }[_rnd.Next(3)];
                var note = Credit(bill.Id, owner, reason, bill.Net, bill.Lines.Select(l => (l, l.Qty, back)).ToList(), at);
                _conn.Exec("UPDATE bills SET status='cancelled' WHERE id=@id", ("@id", bill.Id));
                Audit(owner, "bill_cancel", "bill", bill.Id, at,
                    new { status = "cancelled", credit_note = note.No, reason, returned_to_stock = back },
                    new { bill_no = bill.No, status, net_cents = bill.Net });
                // OQ-23: the cash refund is a paid_out movement
                if (bill.Cash > 0) Movement(shift, cashier, "paid_out", Math.Min(bill.Cash, bill.Net), "Cash refund " + note.No, at.AddSeconds(30));
            }

            private void Return(Bill bill, long shift, long cashier, DateTime at)
            {
                var line = bill.Lines.FirstOrDefault(l => !l.Item.NonReturnable && !l.Item.Schedule3 && CanRestock(l.Item));
                if (line == null) return;
                int qty = Math.Max(1, line.Qty / 2);
                long total = checked(line.Item.Price * qty);
                string reason = new[] { "Doctor changed the prescription", "Wrong strength bought", "Unopened, not needed" }[_rnd.Next(3)];
                var note = Credit(bill.Id, cashier, reason, total, new List<(Line, int, bool)> { (line, qty, true) }, at);
                Audit(cashier, "credit_note_create", "credit_note", note.Id, at,
                    new { CnNo = note.No, total_cents = total, original_bill_id = bill.Id, reason });
                if (bill.Cash >= total) Movement(shift, cashier, "paid_out", total, "Cash refund " + note.No, at.AddSeconds(30));
            }

            private void Movement(long shift, long user, string type, long cents, string reason, DateTime at)
            {
                _conn.Exec("INSERT INTO cash_movements(shift_id,type,amount_cents,reason,by_user_id,at) VALUES(@s,@t,@a,@r,@u,@at)",
                    ("@s", shift), ("@t", type), ("@a", cents), ("@r", reason), ("@u", user), ("@at", Iso(at)));
                Audit(user, "cash_movement", "shift", shift, at, new { Type = type, AmountCents = cents, Reason = reason });
            }

            private void CloseShift(long shift, long cashier, DateTime at)
            {
                // same sum as ShiftHandler.ExpectedCash
                long expected = _conn.Long(@"
                    SELECT s.opening_cash_cents
                      + COALESCE((SELECT SUM(p.amount_cents) FROM bill_payments p JOIN bills b ON b.id=p.bill_id
                                   WHERE b.shift_id=s.id AND p.method='cash'),0)
                      - COALESCE((SELECT SUM(b.change_cents) FROM bills b WHERE b.shift_id=s.id),0)
                      + COALESCE((SELECT SUM(CASE WHEN type='paid_in' THEN amount_cents ELSE -amount_cents END)
                                    FROM cash_movements WHERE shift_id=s.id),0)
                    FROM shifts s WHERE s.id=@id", ("@id", shift));
                int roll = _rnd.Next(100);
                long off = roll < 80 ? 0 : (roll < 92 ? -1 : 1) * _rnd.Next(1, 16) * 1000L;
                long counted = Math.Max(0, expected + off), variance = counted - expected;
                _conn.Exec(@"UPDATE shifts SET closed_at=@at, closed_by=@u, counted_cash_cents=@c,
                               expected_cash_cents=@e, variance_cents=@v, notes=@n WHERE id=@id",
                    ("@at", Sql(at)), ("@u", cashier), ("@c", counted), ("@e", expected), ("@v", variance),
                    ("@n", variance == 0 ? "" : $"variance_cents={variance}"), ("@id", shift));
                Audit(cashier, "shift_close", "shift", shift, at, new { expected, counted, variance });
            }

            private List<(Item, int)> Basket(int count)
            {
                var wants = new List<(Item, int)>();
                while (wants.Count < count)
                {
                    var item = PickItem();
                    int qty = PickQty(item);
                    if (item.State == Stock.Healthy && !item.Schedule3 && wants.All(w => w.Item1 != item) &&
                        item.Batches.Sum(b => b.Remaining - b.Reserved) >= qty)
                        wants.Add((item, qty));
                }
                return wants;
            }

            private void AbandonedSlip(DateTime at, string status)
            {
                var lines = new List<Line>();
                foreach (var item in _items.Where(i => i.Fast).OrderBy(_ => _rnd.Next()))
                {
                    var batch = item.Batches.FirstOrDefault(b => b.Remaining > 0);
                    if (batch == null) continue;
                    lines.Add(new Line { Item = item, Batch = batch, Qty = 1 });
                    if (lines.Count == 2) break;
                }
                if (lines.Count == 0) return;
                var expires = at.AddMinutes(SlipMinutes);
                var released = status == "expired" ? expires : at.AddMinutes(3);
                if (released > _now) return;
                var by = Counter();
                var slip = Slip(lines, by, at, expires, status, null, released);
                if (status == "cancelled")
                    Audit(by, "slip_cancel", "slip", slip.Id, released, new { reason = "Customer left" });
            }

            /// <summary>Unpaid slips for the cashier's waiting list. They stay open for 12 hours, not the usual 30 minutes.</summary>
            private void OpenSlips()
            {
                for (int k = 6; k >= 1; k--)
                {
                    var lines = TakeStock(Basket(_rnd.Next(1, 5)));
                    foreach (var l in lines) l.Batch.Reserved += l.Qty;
                    var at = _now.AddMinutes(-k * 2);
                    if (at < _today) at = _today;
                    Slip(lines, Counter(), at, _now.AddHours(12), "open", null, null);
                }
            }

            private void Audit(long? user, string action, string entity, long id, DateTime at, object after = null, object before = null)
                => _conn.Exec(@"INSERT INTO audit_log(user_id,action,entity_type,entity_id,old_json,new_json,logged_at)
                                VALUES(@u,@a,@t,@i,@o,@n,@at)",
                    ("@u", user), ("@a", action), ("@t", entity), ("@i", id),
                    ("@o", before == null ? null : JsonConvert.SerializeObject(before)),
                    ("@n", after == null ? null : JsonConvert.SerializeObject(after)), ("@at", Iso(at)));

            private static string Iso(DateTime local)
                => local.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture);

            private static string Sql(DateTime local)
                => local.ToUniversalTime().ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);

            private static string Day(DateTime local) => local.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        }
    }
}
