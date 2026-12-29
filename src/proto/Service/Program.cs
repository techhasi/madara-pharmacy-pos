using System;
using System.Collections.Generic;
using System.Data;
using System.Diagnostics;
using System.Net;
using System.Text;
using System.Threading;
using System.Data.SQLite;
using Newtonsoft.Json;

// ── Database ─────────────────────────────────────────────────────────────────

static class Db
{
    static SQLiteConnection _cn;

    public static void Open(string path)
    {
        _cn = new SQLiteConnection($"Data Source={path};Version=3;");
        _cn.Open();
        Exec("PRAGMA journal_mode=WAL");
        Exec("PRAGMA synchronous=FULL");
        Exec("PRAGMA cache_size=-8000");
        Exec(@"CREATE TABLE IF NOT EXISTS items (
            id         INTEGER PRIMARY KEY,
            code       TEXT NOT NULL,
            name       TEXT NOT NULL,
            barcode    TEXT,
            unit_cents INTEGER NOT NULL,
            stock      INTEGER NOT NULL DEFAULT 0
        )");
        Exec("CREATE INDEX IF NOT EXISTS ix_name ON items(name COLLATE NOCASE)");
        Exec("CREATE INDEX IF NOT EXISTS ix_code ON items(code)");
        Exec(@"CREATE TABLE IF NOT EXISTS bills (
            id         INTEGER PRIMARY KEY AUTOINCREMENT,
            created_at TEXT NOT NULL,
            total_cents INTEGER NOT NULL
        )");
        Exec(@"CREATE TABLE IF NOT EXISTS bill_lines (
            id          INTEGER PRIMARY KEY AUTOINCREMENT,
            bill_id     INTEGER NOT NULL REFERENCES bills(id),
            item_id     INTEGER NOT NULL REFERENCES items(id),
            qty         INTEGER NOT NULL,
            unit_cents  INTEGER NOT NULL,
            line_cents  INTEGER NOT NULL
        )");
    }

    static void Exec(string sql)
    {
        using var cmd = _cn.CreateCommand();
        cmd.CommandText = sql;
        cmd.ExecuteNonQuery();
    }

    public static long CountItems()
    {
        using var cmd = _cn.CreateCommand();
        cmd.CommandText = "SELECT COUNT(*) FROM items";
        return (long)cmd.ExecuteScalar();
    }

    public static void SeedItems(int target = 9000)
    {
        string[] roots = {
            "Paracetamol","Amoxicillin","Metformin","Ibuprofen","Omeprazole",
            "Aspirin","Atorvastatin","Amlodipine","Metoprolol","Lisinopril",
            "Cetirizine","Loratadine","Pantoprazole","Ranitidine","Metronidazole",
            "Ciprofloxacin","Doxycycline","Azithromycin","Ampicillin","Cloxacillin",
            "Diazepam","Alprazolam","Clonazepam","Haloperidol","Risperidone",
            "Glibenclamide","Glipizide","Sitagliptin","Vildagliptin","Empagliflozin",
            "Furosemide","Spironolactone","Hydrochlorothiazide","Ramipril","Enalapril",
            "Simvastatin","Rosuvastatin","Fenofibrate","Colchicine","Allopurinol",
            "Prednisolone","Dexamethasone","Hydrocortisone","Betamethasone","Triamcinolone",
            "Salbutamol","Ipratropium","Montelukast","Fexofenadine","Chlorphenamine",
            "Tramadol","Codeine","Diclofenac","Naproxen","Mefenamic Acid",
            "Warfarin","Clopidogrel","Enoxaparin","Rivaroxaban","Dabigatran",
            "Levothyroxine","Carbimazole","Methimazole","Propylthiouracil","Liothyronine",
            "Zinc Sulphate","Ferrous Sulphate","Calcium Carbonate","Magnesium Sulphate","Vitamin D3",
            "Vitamin B12","Folic Acid","Biotin","Vitamin C","Multivitamin",
            "Domperidone","Ondansetron","Metoclopramide","Loperamide","Bisacodyl",
            "Lactulose","Senna","Docusate","Glycerin","Sorbitol",
            "Clotrimazole","Fluconazole","Ketoconazole","Terbinafine","Nystatin",
            "Acyclovir","Oseltamivir","Valacyclovir","Ganciclovir","Famciclovir",
            "Insulin Glargine","Insulin Regular","Insulin NPH","Insulin Detemir","Insulin Aspart",
            "Morphine","Pethidine","Buprenorphine","Fentanyl","Pentazocine",
            "Erythromycin","Clarithromycin","Clindamycin","Linezolid","Vancomycin",
            "Cephalexin","Cefuroxime","Ceftriaxone","Cefixime","Cefpodoxime",
            "Meropenem","Imipenem","Piperacillin","Colistin","Polymyxin B",
            "Propranolol","Atenolol","Bisoprolol","Carvedilol","Nebivolol",
            "Nifedipine","Diltiazem","Verapamil","Felodipine","Lercanidipine",
            "Losartan","Valsartan","Olmesartan","Telmisartan","Candesartan",
            "Sildenafil","Tadalafil","Tamsulosin","Finasteride","Dutasteride",
            "Prochlorperazine","Promethazine","Diphenhydramine","Hydroxyzine","Buspirone",
        };
        string[] forms = { "Tab","Cap","Syp","Susp","Inj","Cream","Gel","Drops","Patch","Supp" };
        string[] strengths = {
            "50mg","100mg","150mg","200mg","250mg","400mg","500mg","750mg","1g",
            "5mg","10mg","20mg","25mg","40mg","75mg","2.5mg",
            "5mcg","10mcg","50mcg","100mcg","2mg","4mg","8mg","12mg"
        };
        string[] packs = { "10s","20s","30s","60s","100s","200s","10ml","30ml","60ml","100ml","200ml" };

        var rng = new Random(42);
        int id = 1;

        using var tx = _cn.BeginTransaction();
        using var cmd = _cn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = @"INSERT INTO items(id,code,name,barcode,unit_cents,stock)
            VALUES(@id,@code,@name,@bar,@uc,@stk)";
        var pId   = new SQLiteParameter("@id",   DbType.Int64); cmd.Parameters.Add(pId);
        var pCode = new SQLiteParameter("@code", DbType.String);    cmd.Parameters.Add(pCode);
        var pName = new SQLiteParameter("@name", DbType.String);    cmd.Parameters.Add(pName);
        var pBar  = new SQLiteParameter("@bar",  DbType.String);    cmd.Parameters.Add(pBar);
        var pUc   = new SQLiteParameter("@uc",   DbType.Int64); cmd.Parameters.Add(pUc);
        var pStk  = new SQLiteParameter("@stk",  DbType.Int64); cmd.Parameters.Add(pStk);

        foreach (var root in roots)
        foreach (var form in forms)
        foreach (var str  in strengths)
        {
            if (id > target) goto done;
            string pack = packs[rng.Next(packs.Length)];
            pId.Value   = id;
            pCode.Value = $"M{id:D5}";
            pName.Value = $"{root} {str} {form} {pack}";
            pBar.Value  = $"88{id:D10}";
            pUc.Value   = (long)rng.Next(50, 500000);
            pStk.Value  = rng.Next(0, 501);
            cmd.ExecuteNonQuery();
            id++;
        }
        done:
        tx.Commit();
        Console.WriteLine($"Seeded {id - 1} items.");
    }

    public static (List<ItemDto> items, long ms) SearchItems(string q, int limit = 20)
    {
        var sw = Stopwatch.StartNew();
        using var cmd = _cn.CreateCommand();
        cmd.CommandText = @"SELECT id,code,name,unit_cents,stock
            FROM items
            WHERE name LIKE @q OR code LIKE @q OR barcode = @exact
            ORDER BY name COLLATE NOCASE
            LIMIT @lim";
        cmd.Parameters.AddWithValue("@q",     $"%{q}%");
        cmd.Parameters.AddWithValue("@exact", q);
        cmd.Parameters.AddWithValue("@lim",   limit);
        var list = new List<ItemDto>();
        using var r = cmd.ExecuteReader();
        while (r.Read())
            list.Add(new ItemDto {
                id = r.GetInt64(0), code = r.GetString(1), name = r.GetString(2),
                unit_cents = r.GetInt64(3), stock = r.GetInt64(4)
            });
        return (list, sw.ElapsedMilliseconds);
    }

    public static (long billId, long ms) SaveBill(BillSaveDto dto)
    {
        var sw = Stopwatch.StartNew();
        using var tx = _cn.BeginTransaction();
        try
        {
            long billId;
            long total = 0;
            foreach (var l in dto.lines) total += l.qty * l.unit_cents;

            using (var cmd = _cn.CreateCommand())
            {
                cmd.Transaction = tx;
                cmd.CommandText = @"INSERT INTO bills(created_at,total_cents)
                    VALUES(@at,@tc); SELECT last_insert_rowid()";
                cmd.Parameters.AddWithValue("@at", DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
                cmd.Parameters.AddWithValue("@tc", total);
                billId = (long)cmd.ExecuteScalar();
            }
            using (var cmd = _cn.CreateCommand())
            {
                cmd.Transaction = tx;
                cmd.CommandText = @"INSERT INTO bill_lines(bill_id,item_id,qty,unit_cents,line_cents)
                    VALUES(@bid,@iid,@qty,@uc,@lc)";
                var pBid = new SQLiteParameter("@bid", DbType.Int64) { Value = billId }; cmd.Parameters.Add(pBid);
                var pIid = new SQLiteParameter("@iid", DbType.Int64); cmd.Parameters.Add(pIid);
                var pQty = new SQLiteParameter("@qty", DbType.Int64); cmd.Parameters.Add(pQty);
                var pUc  = new SQLiteParameter("@uc",  DbType.Int64); cmd.Parameters.Add(pUc);
                var pLc  = new SQLiteParameter("@lc",  DbType.Int64); cmd.Parameters.Add(pLc);
                foreach (var l in dto.lines)
                {
                    pIid.Value = l.item_id;
                    pQty.Value = l.qty;
                    pUc.Value  = l.unit_cents;
                    pLc.Value  = l.qty * l.unit_cents;
                    cmd.ExecuteNonQuery();
                }
            }
            tx.Commit();
            return (billId, sw.ElapsedMilliseconds);
        }
        catch { tx.Rollback(); throw; }
    }
}

// ── DTOs ─────────────────────────────────────────────────────────────────────

class ItemDto  { public long id, unit_cents, stock; public string code, name; }
class BillLineDto { public long item_id, qty, unit_cents; }
class BillSaveDto { public List<BillLineDto> lines; }

// ── HTTP server ───────────────────────────────────────────────────────────────

static class HttpServer
{
    static HttpListener _listener;

    public static void Start(string prefix)
    {
        _listener = new HttpListener();
        _listener.Prefixes.Add(prefix);
        _listener.Start();
        Console.WriteLine($"Listening on {prefix}");
        ThreadPool.QueueUserWorkItem(_ => Accept());
    }

    public static void Stop() { try { _listener?.Stop(); } catch { } }

    static void Accept()
    {
        while (_listener.IsListening)
        {
            try
            {
                var ctx = _listener.GetContext();
                ThreadPool.QueueUserWorkItem(_ => Handle(ctx));
            }
            catch { break; }
        }
    }

    static void Handle(HttpListenerContext ctx)
    {
        string json = null;
        try
        {
            var req = ctx.Request;
            var res = ctx.Response;
            res.ContentType = "application/json; charset=utf-8";

            string path = req.Url.AbsolutePath.TrimEnd('/');

            if (path == "/api/ping" && req.HttpMethod == "GET")
            {
                json = "{\"ok\":true}";
            }
            else if (path == "/api/items" && req.HttpMethod == "GET")
            {
                string q = req.QueryString["q"] ?? "";
                var (items, ms) = Db.SearchItems(q);
                json = JsonConvert.SerializeObject(new { ms, results = items });
            }
            else if (path == "/api/bills" && req.HttpMethod == "POST")
            {
                using var sr = new System.IO.StreamReader(req.InputStream, req.ContentEncoding);
                var dto = JsonConvert.DeserializeObject<BillSaveDto>(sr.ReadToEnd());
                var (billId, ms) = Db.SaveBill(dto);
                json = JsonConvert.SerializeObject(new { ms, bill_id = billId });
            }
            else
            {
                ctx.Response.StatusCode = 404;
                json = "{\"error\":\"not found\"}";
            }

            byte[] buf = Encoding.UTF8.GetBytes(json);
            ctx.Response.ContentLength64 = buf.Length;
            ctx.Response.OutputStream.Write(buf, 0, buf.Length);
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"[ERR] {ex.Message}");
            try
            {
                byte[] buf = Encoding.UTF8.GetBytes("{\"error\":\"internal\"}");
                ctx.Response.StatusCode = 500;
                ctx.Response.ContentLength64 = buf.Length;
                ctx.Response.OutputStream.Write(buf, 0, buf.Length);
            }
            catch { }
        }
        finally { try { ctx.Response.OutputStream.Close(); } catch { } }
    }
}

// ── Entry point ───────────────────────────────────────────────────────────────

class Program
{
    static void Main()
    {
        string dbPath = System.IO.Path.Combine(
            AppDomain.CurrentDomain.BaseDirectory, "madara_proto.db");
        Console.WriteLine($"DB: {dbPath}");

        Db.Open(dbPath);
        long n = Db.CountItems();
        if (n < 9000)
            Db.SeedItems(9000);
        else
            Console.WriteLine($"{n} items ready.");

        HttpServer.Start("http://localhost:5100/");
        Console.WriteLine("Service ready. Press Ctrl+C to stop.");
        var done = new System.Threading.ManualResetEventSlim(false);
        Console.CancelKeyPress += (s, e) => { e.Cancel = true; done.Set(); };
        done.Wait();
        HttpServer.Stop();
    }
}
