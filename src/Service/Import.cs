using System;
using System.Collections.Generic;
using System.Data.SQLite;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using Newtonsoft.Json;

namespace Madara.Service
{
    public class ImportReport
    {
        [JsonProperty("ok")] public bool Ok;
        [JsonProperty("suppliers_inserted")] public int Suppliers;
        [JsonProperty("suppliers_skipped")] public int SuppliersSkipped;
        [JsonProperty("items_inserted")] public int Items;
        [JsonProperty("batches_inserted")] public int Batches;
        [JsonProperty("stock_qty")] public long StockQty;
        [JsonProperty("stock_value_cost_cents")] public long StockValueCents;
        [JsonProperty("errors")] public List<string> Errors = new List<string>();
    }

    /// <summary>
    /// Opening-data import (US-15). Columns are documented in src/Migrations/README.md.
    /// All files go in one transaction: a single error rolls everything back.
    /// </summary>
    public static class Import
    {
        private class Rollback : Exception { }

        public static ImportReport Run(string suppliersCsv, string itemsCsv, string batchesCsv)
        {
            var report = new ImportReport();
            try
            {
                using (var conn = Db.Open())
                {
                    try
                    {
                        Db.WithImmediate(conn, () =>
                        {
                            report = new ImportReport();
                            if (suppliersCsv != null) ImportSuppliers(conn, suppliersCsv, report);
                            if (itemsCsv != null) ImportItems(conn, itemsCsv, report);
                            if (batchesCsv != null) ImportBatches(conn, batchesCsv, report);
                            if (report.Errors.Count > 0) throw new Rollback();
                            Audit.Write(conn, null, "data_import", "import",
                                after: new { report.Suppliers, report.Items, report.Batches, report.StockValueCents });
                        });
                        report.Ok = true;
                    }
                    catch (Rollback)
                    {
                        report.Suppliers = report.Items = report.Batches = 0;
                        report.StockQty = report.StockValueCents = 0;
                    }
                }
            }
            catch (Exception ex) when (ex is IOException || ex is InvalidDataException || ex is UnauthorizedAccessException)
            {
                report.Errors.Add(ex.Message);
            }
            return report;
        }

        private static void ForEachRow(string path, ImportReport report, string[] required, Action<Func<string, string>> row)
        {
            var rows = Csv(File.ReadAllText(path));
            if (rows.Count == 0) throw new InvalidDataException(Path.GetFileName(path) + " is empty");
            var header = rows[0].Fields.Select(h => h.Trim().ToLowerInvariant()).ToList();
            var missing = required.Where(c => !header.Contains(c)).ToList();
            if (missing.Count > 0) throw new InvalidDataException($"{Path.GetFileName(path)} is missing columns: {string.Join(", ", missing)}");

            foreach (var (line, fields) in rows.Skip(1))
            {
                string Get(string column)
                {
                    int i = header.IndexOf(column);
                    return i < 0 || i >= fields.Count ? "" : fields[i].Trim();
                }
                try { row(Get); }
                catch (InvalidDataException ex) { report.Errors.Add($"{Path.GetFileName(path)} line {line}: {ex.Message}"); }
            }
        }

        private static void ImportSuppliers(SQLiteConnection conn, string path, ImportReport report)
            => ForEachRow(path, report, new[] { "name" }, get =>
            {
                string name = Need(get, "name");
                if (conn.Scalar("SELECT id FROM suppliers WHERE name=@n COLLATE NOCASE", ("@n", name)) != null) { report.SuppliersSkipped++; return; }
                conn.Exec("INSERT INTO suppliers(name,phone,address) VALUES(@n,@p,@a)", ("@n", name), ("@p", get("phone")), ("@a", get("address")));
                report.Suppliers++;
            });

        private static void ImportItems(SQLiteConnection conn, string path, ImportReport report)
            => ForEachRow(path, report, new[] { "code", "name", "selling_price" }, get =>
            {
                string code = Need(get, "code"), name = Need(get, "name");
                if (conn.Scalar("SELECT id FROM items WHERE code=@c COLLATE NOCASE", ("@c", code)) != null)
                    throw new InvalidDataException($"duplicate item code '{code}'");
                long sell = Money(get, "selling_price", true);
                if (sell <= 0) throw new InvalidDataException("selling_price must be above zero");
                long whole = Money(get, "wholesale_price", false), cost = Money(get, "cost_price", false);
                long pack = Whole(get, "pack_size", 1), min = Whole(get, "min_stock", 0);
                long discount = Money(get, "allowed_discount_pct", false);     // percent with 2 decimals = basis points
                if (pack < 1) throw new InvalidDataException("pack_size must be at least 1");
                if (discount > 10000) throw new InvalidDataException("allowed_discount_pct must be 0-100");

                string barcode = get("barcode");
                if (barcode != "" && conn.Scalar("SELECT id FROM item_barcodes WHERE barcode=@b", ("@b", barcode)) != null)
                    throw new InvalidDataException($"duplicate barcode '{barcode}'");

                long id = conn.Insert(@"INSERT INTO items(code,name,generic_name,manufacturer,rack_location,unit_name,pack_size,
                                          min_stock,is_schedule3,is_non_returnable)
                                        VALUES(@c,@n,@g,@m,@r,@u,@p,@min,@s,@nr)",
                    ("@c", code), ("@n", name), ("@g", get("generic_name")), ("@m", get("manufacturer")), ("@r", get("rack_location")),
                    ("@u", get("unit_name") == "" ? "unit" : get("unit_name")), ("@p", pack), ("@min", min),
                    ("@s", Flag(get, "is_schedule3")), ("@nr", Flag(get, "is_non_returnable")));
                if (barcode != "") conn.Exec("INSERT INTO item_barcodes(item_id,barcode) VALUES(@i,@b)", ("@i", id), ("@b", barcode));
                conn.Exec(@"INSERT INTO item_prices(item_id,cost_cents,selling_price_cents,wholesale_price_cents,allowed_discount_pct)
                            VALUES(@i,@c,@s,@w,@d)", ("@i", id), ("@c", cost), ("@s", sell), ("@w", whole), ("@d", discount));
                report.Items++;
            });

        private static void ImportBatches(SQLiteConnection conn, string path, ImportReport report)
            => ForEachRow(path, report, new[] { "item_code", "batch_no", "expiry_date", "qty", "cost_price" }, get =>
            {
                string code = Need(get, "item_code"), batch = Need(get, "batch_no"), expiry = Need(get, "expiry_date");
                if (!Handlers.GrnHandler.IsDate(expiry)) throw new InvalidDataException("expiry_date must be yyyy-MM-dd");
                long qty = Whole(get, "qty", null), cost = Money(get, "cost_price", true);
                if (qty < 0 || qty > 10_000_000) throw new InvalidDataException("qty out of range");
                var item = conn.Scalar("SELECT id FROM items WHERE code=@c", ("@c", code))
                           ?? throw new InvalidDataException($"unknown item code '{code}'");
                // a second run of the file must not put stock on a product removed since (OQ-393)
                if (Removals.IsRemovedItem(conn, Convert.ToInt64(item)))
                    throw new InvalidDataException($"item '{code}': {Removals.RemovedItemWords}");
                object supplier = null;
                if (get("supplier_name") != "")
                    supplier = conn.Scalar("SELECT id FROM suppliers WHERE name=@n COLLATE NOCASE", ("@n", get("supplier_name")))
                               ?? throw new InvalidDataException($"unknown supplier '{get("supplier_name")}'");
                if (conn.Scalar("SELECT id FROM batches WHERE item_id=@i AND batch_no=@b AND expiry_date=@e",
                        ("@i", item), ("@b", batch), ("@e", expiry)) != null)
                    throw new InvalidDataException($"duplicate batch '{batch}' for item '{code}'");
                conn.Exec(@"INSERT INTO batches(item_id,batch_no,expiry_date,received_qty,remaining_qty,cost_cents,supplier_id)
                            VALUES(@i,@b,@e,@q,@q,@c,@s)",
                    ("@i", item), ("@b", batch), ("@e", expiry), ("@q", qty), ("@c", cost), ("@s", supplier));
                report.Batches++;
                report.StockQty += qty;
                report.StockValueCents += checked(qty * cost);
            });

        private static string Need(Func<string, string> get, string column)
            => get(column) != "" ? get(column) : throw new InvalidDataException(column + " is required");

        private static long Whole(Func<string, string> get, string column, long? fallback)
        {
            string s = get(column);
            if (s == "" && fallback.HasValue) return fallback.Value;
            return long.TryParse(s, NumberStyles.None, CultureInfo.InvariantCulture, out var v)
                ? v : throw new InvalidDataException(column + " must be a whole number");
        }

        /// <summary>Rupees with at most two decimals, returned as cents.</summary>
        private static long Money(Func<string, string> get, string column, bool required)
        {
            string s = get(column);
            if (s == "" && !required) return 0;
            if (Shared.Money.TryParse(s, out long cents) && cents <= 10_000_000_000) return cents;
            throw new InvalidDataException(column + " must be an amount such as 12.50");
        }

        private static int Flag(Func<string, string> get, string column)
        {
            switch (get(column).ToLowerInvariant())
            {
                case "": case "0": case "no": case "false": return 0;
                case "1": case "yes": case "true": return 1;
                default: throw new InvalidDataException(column + " must be 0 or 1");
            }
        }

        /// <summary>RFC 4180 reader; each row keeps the line number it starts on.</summary>
        internal static List<(int Line, List<string> Fields)> Csv(string text)
        {
            var rows = new List<(int, List<string>)>();
            var fields = new List<string>();
            var field = new StringBuilder();
            bool quoted = false;
            int line = 1, start = 1;
            text = text.TrimStart('\uFEFF');

            void EndRow()
            {
                fields.Add(field.ToString());
                field.Clear();
                if (fields.Any(f => f.Trim() != "")) rows.Add((start, fields));
                fields = new List<string>();
            }

            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                if (c == '\n') line++;
                if (quoted)
                {
                    if (c != '"') field.Append(c);
                    else if (i + 1 < text.Length && text[i + 1] == '"') { field.Append('"'); i++; }
                    else quoted = false;
                }
                else if (c == '"') quoted = true;
                else if (c == ',') { fields.Add(field.ToString()); field.Clear(); }
                else if (c == '\n') { EndRow(); start = line; }
                else if (c != '\r') field.Append(c);
            }
            if (quoted) throw new InvalidDataException("unclosed quote starting at line " + start);
            EndRow();
            return rows;
        }
    }
}
