using System;
using System.Collections.Generic;
using System.Data.SQLite;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Madara.Service
{
    /// <summary>
    /// The Release 2 and 3 sample data, added after <see cref="DemoData"/> by --seed-demo. It goes through the service's
    /// own API, so it obeys the same rules as the counters; direct SQL only for what has no endpoint (past attendance and
    /// the age of old stock). Every call commits on its own: if one fails, the folder is half filled and is to be thrown away.
    /// </summary>
    internal static class DemoExtras
    {
        private const string Station = "DEMO";

        public static void Add(string dataDir)
        {
            var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            int port = ((IPEndPoint)listener.LocalEndpoint).Port;
            listener.Stop();
            using (var host = new ServiceHost())
            {
                // no workers: nothing expires, backs up or sends while the data is being made
                host.Start(dataDir, $"http://localhost:{port}/", workers: false);
                using (var conn = Db.Open())
                    new Builder(conn, $"http://localhost:{port}/api/v1/").Run();
            }
        }

        private class Builder
        {
            private readonly SQLiteConnection _conn;
            private readonly string _url;
            private readonly Dictionary<string, string> _tokens = new Dictionary<string, string>();

            public Builder(SQLiteConnection conn, string url)
            {
                _conn = conn;
                _url = url;
            }

            public void Run()
            {
                Customers(out var sold);
                PurchaseOrders();
                SlowAndExpiringStock();
                FreeReplacement();
                ChequesAndBanking();
                StockCount();
                Targets();
                Messages(sold.Customers);
                Claim(sold.ClaimBill);
                PriceChanges();        // after the sales, which are billed at the old prices
                Attendance();
            }

            // ── calling the service ──────────────────────────────────────────
            /// <summary>Signed in without a PIN: the owner may already have chosen one, and a login would clock in.</summary>
            private string Token(string user)
            {
                if (_tokens.TryGetValue(user, out var token)) return token;
                var u = _conn.Rows("SELECT id, display_name, role FROM users WHERE username=@u",
                    r => new { Id = r.Int(0), Name = r.Str(1), Role = r.Str(2) }, ("@u", user)).Single();
                return _tokens[user] = TokenStore.Issue(u.Id, user, u.Name, u.Role, new[] { u.Role }, Station, null);
            }

            private JObject Call(string user, string method, string path, object body = null)
            {
                var req = (HttpWebRequest)WebRequest.Create(_url + path);
                req.Method = method;
                req.Proxy = null;
                req.Headers["Authorization"] = "Bearer " + Token(user);
                req.Headers["X-Station"] = Station;
                if (method != "GET")
                {
                    byte[] bytes = Encoding.UTF8.GetBytes(JsonConvert.SerializeObject(body ?? new { }));
                    req.ContentType = "application/json; charset=utf-8";
                    using (var stream = req.GetRequestStream()) stream.Write(bytes, 0, bytes.Length);
                }
                try
                {
                    using (var res = req.GetResponse())
                    using (var reader = new StreamReader(res.GetResponseStream(), Encoding.UTF8))
                        return JsonConvert.DeserializeObject<JObject>(reader.ReadToEnd(),
                            new JsonSerializerSettings { DateParseHandling = DateParseHandling.None });
                }
                catch (WebException ex) when (ex.Response != null)
                {
                    using (var reader = new StreamReader(ex.Response.GetResponseStream(), Encoding.UTF8))
                        throw new InvalidOperationException($"sample data: {method} {path} was refused: {reader.ReadToEnd()}");
                }
            }

            private JObject Get(string path, string user = "owner") => Call(user, "GET", path);
            private JObject Post(string path, object body = null, string user = "owner") => Call(user, "POST", path, body);
            private JObject Put(string path, object body, string user = "owner") => Call(user, "PUT", path, body);

            private static string Date(int daysFromToday)
                => DateTime.Today.AddDays(daysFromToday).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

            private long UserId(string user) => _conn.Long("SELECT id FROM users WHERE username=@u", ("@u", user));

            // ── customers, pay later and loyalty ─────────────────────────────
            /// <summary>
            /// A sale of about the given value, dispensed, from stock that stays above its minimum level after it, so the
            /// low and out of stock lists are as before.
            /// </summary>
            private (long Id, long Net) Sell(long customer, long aboutCents, string method, long redeem = 0)
            {
                var stock = _conn.Rows(@"
                    SELECT b.item_id, b.id,
                           b.remaining_qty - COALESCE((SELECT SUM(qty) FROM stock_reservations r WHERE r.batch_id=b.id AND r.released_at IS NULL),0),
                           p.selling_price_cents
                    FROM batches b JOIN items i ON i.id=b.item_id
                    JOIN item_prices p ON p.id=(SELECT MAX(id) FROM item_prices WHERE item_id=i.id)
                    WHERE i.active=1 AND i.is_schedule3=0 AND b.expiry_date > @d AND p.selling_price_cents BETWEEN 100 AND @max
                      AND (SELECT SUM(remaining_qty) FROM batches WHERE item_id=i.id) - i.min_stock >= 40 AND b.remaining_qty >= 40
                    ORDER BY p.selling_price_cents DESC, b.id",
                    r => new { Item = r.Int(0), Batch = r.Int(1), Free = r.Int(2), Price = r.Num(3) },
                    ("@d", Date(90)), ("@max", Math.Max(100, aboutCents / 3)));
                var lines = new List<object>();
                long gross = 0;
                foreach (var s in stock.GroupBy(s => s.Item).Select(g => g.First()))
                {
                    int qty = (int)Math.Min(Math.Min(30, s.Free / 4), (aboutCents - gross + s.Price - 1) / s.Price);
                    if (qty <= 0) continue;
                    lines.Add(new { item_id = s.Item, batch_id = s.Batch, qty, unit_price_cents = s.Price });
                    gross += qty * s.Price;
                    if (gross >= aboutCents || lines.Count == 8) break;
                }
                long slip = (long)Post("slips", new { customer_id = customer, lines }, "assistant")["id"];
                long discount = redeem * Db.GetIntSetting(_conn, "loyalty_point_value_cents", 0);
                var bill = Post("bills", new
                {
                    slip_id = slip,
                    discount_type = redeem > 0 ? "loyalty" : null,
                    discount_value = redeem,
                    payments = new[] { new { method, amount_cents = gross - discount } }
                }, "cashier");
                long id = (long)bill["id"];
                Post($"bills/{id}/dispense", user: "pharmacist");
                return (id, gross - discount);
            }

            private void Customers(out (List<long> Customers, long ClaimBill) sold)
            {
                Put("settings/loyalty_cents_per_point", new { value = "10000" });     // a point for every Rs 100
                Put("settings/loyalty_point_value_cents", new { value = "100" });     // worth Rs 1
                Put("settings/owner_phone", new { value = "0770000000" });

                long Customer(string name, int n, string tier = null, long limit = 0, bool promo = true, bool refill = true)
                {
                    long id = (long)Post("customers", new
                    {
                        name, phone = $"077000{n:D4}", address = $"No. {n}, Sample Road, Kuliyapitiya",
                        consent_history = true, consent_refill = refill, consent_promo = promo,
                        tier, credit_allowed = limit > 0 ? true : (bool?)null, credit_limit_cents = limit > 0 ? limit : (long?)null
                    })["id"];
                    return id;
                }
                var all = new List<long>
                {
                    Customer("නිමල් පෙරේරා", 1, "gold", 2_500_000),
                    Customer("සුනිල් ජයවර්ධන", 2, limit: 1_500_000),
                    Customer("Mohamed Rizwan", 3, "silver", 2_000_000, promo: false),
                    Customer("කුමාරි සිල්වා", 4),
                    Customer("Saroja Selvam", 5, "preferred", refill: false),
                    Customer("Tharindu Fernando", 6),
                };

                // pay later: three owe money; one has paid part in cash and one part by cheque
                Sell(all[0], 650_000, "credit");
                Sell(all[1], 320_000, "credit");
                var third = Sell(all[2], 480_000, "credit");
                void Settle(long customer, long cents, string method, string chequeNo = null, string bank = null)
                    => Post($"customers/{customer}/payments",
                        new { amount_cents = cents, method, cheque_no = chequeNo, cheque_date = chequeNo == null ? null : Date(10), bank,
                              request_id = Guid.NewGuid().ToString() }, "cashier");
                Settle(all[0], 250_000, "cash");
                Settle(all[2], third.Net / 2, "cheque", "600101", "People's Bank");

                // points earned, then some of them used
                Sell(all[3], 600_000, "cash");
                var redeemed = Sell(all[3], 250_000, "cash", redeem: 20);
                Sell(all[4], 400_000, "cash");
                Sell(all[5], 150_000, "cash");
                sold = (all, redeemed.Id);
            }

            // ── purchasing ───────────────────────────────────────────────────
            private void PurchaseOrders()
            {
                var suppliers = _conn.Rows("SELECT id FROM suppliers WHERE active=1 ORDER BY id LIMIT 3", r => r.Num(0));
                // items the reorder list does not ask for, so that it still has something to suggest afterwards
                var wanted = new HashSet<long>(Get("reorder-suggestions")["items"].Select(x => (long)x["item_id"]));
                long Order(long supplier, out List<object> lines)
                {
                    var items = _conn.Rows(@"SELECT DISTINCT l.item_id FROM grn_lines l JOIN grns g ON g.id=l.grn_id
                                             WHERE g.supplier_id=@s ORDER BY l.item_id", r => r.Num(0), ("@s", supplier))
                        .Where(i => !wanted.Contains(i)).Take(4).ToList();
                    lines = items.Select((item, k) => (object)new { item_id = item, qty = 100 + 50 * k }).ToList();
                    return (long)Post("purchase-orders", new { supplier_id = supplier, note = "Monthly order", lines })["id"];
                }
                Order(suppliers[0], out _);                                  // stays a draft
                Post($"purchase-orders/{Order(suppliers[1], out _)}/send");
                long part = Order(suppliers[2], out _);
                Post($"purchase-orders/{part}/send");
                var arrived = Get($"purchase-orders/{part}")["lines"].Take(2)
                    .Select(l => (Item: (long)l["item_id"], Qty: (int)l["qty"] / 2, Cost: (long)l["unit_cost_cents"])).ToList();
                Receive(suppliers[2], "PO-DEMO-1", Date(0), arrived.Select(a => (a.Item, a.Qty, a.Cost, a.Cost * 5 / 4, 420)).ToList(), part);
            }

            private long Receive(long supplier, string invoice, string date,
                                 List<(long Item, int Qty, long Cost, long Price, int ExpiryDays)> lines, long? order = null)
            {
                long total = lines.Sum(l => l.Qty * l.Cost);
                long grn = (long)Post("grns", new
                {
                    supplier_id = supplier, invoice_no = invoice, invoice_date = date, purchase_order_id = order,
                    invoice_gross_cents = total, invoice_discount_cents = 0, invoice_total_cents = total,
                    lines = lines.Select((l, k) => new
                    {
                        item_id = l.Item, batch_no = $"{invoice}-{k + 1}", expiry_date = Date(l.ExpiryDays), ordered_qty = l.Qty,
                        received_qty = l.Qty, free_qty = 0, unit_cost_cents = l.Cost, selling_price_cents = l.Price,
                        wholesale_price_cents = l.Price * 95 / 100
                    })
                })["id"];
                Post($"grns/{grn}/confirm");
                return grn;
            }

            /// <summary>Lines received four months ago and never sold, expiring in each of the alert bands.</summary>
            private void SlowAndExpiringStock()
            {
                var rows = new (string Name, int Qty, long Cost, long Price, int ExpiryDays)[]
                {
                    ("Nebuliser Mask Adult", 12, 28_000, 39_000, 15), ("Glucose Test Strips 25s", 8, 145_000, 185_000, 45),
                    ("Herbal Cough Lozenges Tin", 30, 18_000, 25_000, 75), ("Elbow Support Medium", 6, 65_000, 89_000, 150),
                    ("Folding Walking Stick", 4, 180_000, 245_000, 300), ("Hot Water Bag 2L", 10, 72_000, 98_000, 700),
                };
                var lines = rows.Select((x, k) => (
                    Item: (long)Post("items", new { code = $"SLOW{k + 1:D2}", name = x.Name, unit_name = "unit", pack_size = 1 })["id"],
                    x.Qty, x.Cost, x.Price, x.ExpiryDays)).ToList();
                long grn = Receive(_conn.Long("SELECT MIN(id) FROM suppliers"), "OLD-DEMO-1", Date(-120), lines);
                // goods received stamps "now": make the stock as old as its invoice
                string then = DateTime.UtcNow.AddDays(-120).ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture);
                _conn.Exec("UPDATE grns SET received_at=@t WHERE id=@g", ("@t", then), ("@g", grn));
                _conn.Exec("UPDATE batches SET created_at=@t WHERE grn_id=@g", ("@t", then), ("@g", grn));
            }

            /// <summary>A rep's free units for an expired batch, when the demo shop has one.</summary>
            private void FreeReplacement()
            {
                var old = _conn.Rows(@"SELECT id, item_id, supplier_id FROM batches
                                       WHERE expiry_date<@t AND remaining_qty>0 AND supplier_id IS NOT NULL ORDER BY id LIMIT 1",
                    r => new { Id = r.Num(0), Item = r.Num(1), Supplier = r.Num(2) }, ("@t", Date(0))).FirstOrDefault();
                if (old != null)
                    Post("free-stock", new
                    {
                        item_id = old.Item, batch_no = "REP-DEMO-1", expiry_date = Date(400), qty = 10, supplier_id = old.Supplier,
                        rep_name = "Demo rep", replaces_batch_id = old.Id, note = "Free replacement for expired stock"
                    });
            }

            // ── cheques and banking ──────────────────────────────────────────
            private void ChequesAndBanking()
            {
                long Account(string bank, string branch, string number)
                    => (long)Post("bank-accounts", new { bank, branch, account_name = "Madara Pharmacy", account_no = number })["id"];
                long boc = Account("Bank of Ceylon", "Kuliyapitiya", "0000123401");
                Account("People's Bank", "Kuliyapitiya", "0000567802");
                Post("bank-deposits", new { account_id = boc, date = Date(0), method = "cash", amount_cents = 8_500_000, slip_no = "DEMO-001" });

                long Received(string party, string number, int dueDays, long cents)
                    => (long)Post("cheques", new { party, cheque_no = number, bank = "Commercial Bank", due_date = Date(dueDays), amount_cents = cents })["id"];
                void Status(long cheque, string status, long? account = null)
                    => Post($"cheques/{cheque}/status", new { status, date = Date(0), account_id = account, note = status == "bounced" ? "no funds" : null });
                Received("Wasana Stores (demo)", "700201", 5, 1_875_000);                    // pending
                Status(Received("Perera Clinic (demo)", "700202", 0, 2_450_000), "deposited", boc);
                long bounced = Received("Lucky Traders (demo)", "700203", -3, 960_000);
                Status(bounced, "deposited", boc);
                Status(bounced, "bounced");

                // cheques given to suppliers are listed from their payments
                var given = Get("cheques?direction=given")["cheques"].Where(c => (string)c["status"] == "pending").ToList();
                if (given.Count > 1) Status((long)given[0]["id"], "deposited");
            }

            // ── stock count ──────────────────────────────────────────────────
            /// <summary>Left open with a few lines counted, one short, one over and one note, ready to review and post.</summary>
            private void StockCount()
            {
                string rack = _conn.Text(@"SELECT i.rack_location FROM items i JOIN batches b ON b.item_id=i.id AND b.remaining_qty>5
                                           WHERE i.rack_location IS NOT NULL GROUP BY i.rack_location ORDER BY COUNT(*) DESC, 1 LIMIT 1");
                long count = (long)Post("stock-counts", new { name = "Weekly count, rack " + rack, scope = "rack", rack })["id"];
                var lines = Get($"stock-counts/{count}/batches")["batches"].Take(4).Select((b, k) =>
                {
                    long system = _conn.Long("SELECT remaining_qty FROM batches WHERE id=@b", ("@b", (long)b["batch_id"]));
                    long counted = Math.Max(0, system + (k == 1 ? -2 : k == 2 ? 1 : 0));
                    return (object)new { batch_id = (long)b["batch_id"], counted_qty = counted, seen = (string)b["seen"] };
                }).ToList();
                lines.Add(new { note = "Two loose strips without a box behind the shelf", counted_qty = 2 });
                Put($"stock-counts/{count}/lines", new { lines });
            }

            // ── targets, messages, claim, prices ─────────────────────────────
            private void Targets()
            {
                string month = DateTime.Today.ToString("yyyy-MM", CultureInfo.InvariantCulture);
                foreach (var (user, cents, rate) in new[] { ((string)null, 180_000_000L, 0), ("cashier", 140_000_000L, 100),
                                                            ("kumari", 25_000_000L, 150) })
                {
                    long id = user == null ? 0 : UserId(user);
                    Put("targets", new { month, user_id = id, amount_cents = cents });
                    if (user != null) Put("commission/rates", new { user_id = id, rate_bps = rate });
                }
            }

            private void Messages(List<long> customers)
            {
                Post("messages", new { customer_id = customers[0], kind = "refill", body = "Your monthly medicines are ready to collect. Madara Pharmacy." });
                Post("messages", new { customer_id = customers[3], kind = "promotion", channel = "whatsapp", body = "10% off vitamins this week at Madara Pharmacy." });
                long id = (long)Post("messages", new { customer_id = customers[5], body = "Your order has arrived." })["id"];
                Post($"messages/{id}/cancel");
                Post("reports/closing-message/send");
            }

            private void Claim(long bill)
            {
                Post("claims", new { bill_id = bill, patient_name = "කුමාරි සිල්වා", patient_age = 46, doctor = "Dr. Demo A" });
            }

            private void PriceChanges()
            {
                var makers = Get("prices/bulk-filters")["manufacturers"].Select(m => (string)m).Take(2).ToList();
                foreach (var (maker, bps) in makers.Zip(new[] { 500, -200 }, (m, b) => (m, b)))
                {
                    var preview = Post("prices/bulk-preview", new { manufacturer = maker, mode = "percent", selling_bps = bps, round_to_cents = 100 });
                    Post("prices/bulk-apply", new { manufacturer = maker, mode = "percent", selling_bps = bps, round_to_cents = 100, token = (string)preview["token"] });
                }
            }

            // ── attendance ───────────────────────────────────────────────────
            /// <summary>The last fourteen days; there is no endpoint that records the past. Each person has a weekly day off.</summary>
            private void Attendance()
            {
                string Iso(DateTime local) => local.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture);
                var users = DemoData.Users.Select(u => UserId(u.User)).ToList();
                Db.WithImmediate(_conn, () =>
                {
                    for (int back = 13; back >= 0; back--)
                    {
                        var day = DateTime.Today.AddDays(-back);
                        for (int u = 0; u < users.Count; u++)
                        {
                            if (back > 0 && (back + u) % 7 == 0) continue;
                            var start = day.AddHours(8).AddMinutes((u * 7 + back * 3) % 25);
                            DateTime? end = day.AddHours(17 + u % 3).AddMinutes((u * 11 + back * 5) % 40);
                            if (back == 0)       // still at work; nothing is dated in the future
                            {
                                if (start > DateTime.Now) start = day;
                                end = null;
                            }
                            _conn.Exec("INSERT INTO attendance(user_id,work_date,clock_in,clock_out,station) VALUES(@u,@d,@i,@o,@s)",
                                ("@u", users[u]), ("@d", day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)), ("@i", Iso(start)),
                                ("@o", end == null ? null : Iso(end.Value)), ("@s", Station));
                        }
                    }
                });
            }
        }
    }
}
