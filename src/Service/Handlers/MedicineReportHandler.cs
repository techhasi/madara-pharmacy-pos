using System;
using System.Collections.Generic;
using System.Data.SQLite;
using System.Globalization;
using System.Linq;
using Madara.Shared;

namespace Madara.Service.Handlers
{
    /// <summary>
    /// How each medicine is selling (docs/specs/reports.md). Cancelled bills are left out. Net is line totals less
    /// the line's share of the bill discount, less what was refunded in the period; cost and profit as in
    /// <see cref="Profit"/>. Returned units are shown apart, on the date of the credit note.
    /// </summary>
    public static class MedicineReportHandler
    {
        private const int MaxRows = 500;

        private class Sold
        {
            public long Qty, Net, Cost, Returned;
            public int Bills;
            public readonly Dictionary<string, (long Qty, long Net)> Buckets = new Dictionary<string, (long, long)>();
        }

        // ── GET /api/v1/reports/medicines ────────────────────────────────────
        public static object Medicines(RequestContext rc)
        {
            rc.Auth("owner");
            var (from, to, group, user, method, type) = SalesReportHandler.Period(rc);
            int supplier = Positive(rc, "supplier_id", 0), item = Positive(rc, "item_id", 0);
            int limit = Math.Min(Positive(rc, "limit", MaxRows), MaxRows), offset = 0;
            if (rc.Q("offset") != "" && (!int.TryParse(rc.Q("offset"), out offset) || offset < 0)) throw new HttpException(400, "invalid offset");
            string schedule3 = OneOf(rc, "schedule3", "", "1");
            string moving = OneOf(rc, "moving", "all", "selling", "not_selling");
            string sort = OneOf(rc, "sort", "qty", "net", "name", "profit");
            string format = OneOf(rc, "format", "", "pivot");
            string q = rc.Q("q").Trim(), manufacturer = rc.Q("manufacturer"), rack = rc.Q("rack");

            var p = new (string, object)[]
            {
                ("@from", SalesReportHandler.Iso(from)), ("@to", SalesReportHandler.Iso(to)), ("@user", user), ("@method", method), ("@type", type),
                ("@q", q), ("@like", ItemHandler.Like(q)), ("@maker", manufacturer), ("@rack", rack),
                ("@supplier", supplier), ("@item", item), ("@today", Db.Today)
            };
            var where = new List<string> { "1=1" };
            if (q != "") where.Add(ItemHandler.TextMatch);
            if (manufacturer != "") where.Add("i.manufacturer=@maker");
            if (rack != "") where.Add("i.rack_location=@rack");
            if (schedule3 == "1") where.Add("i.is_schedule3=1");
            if (item != 0) where.Add("i.id=@item");
            // received on a confirmed GRN, or opening stock imported under that supplier
            if (supplier != 0) where.Add(@"i.id IN (SELECT l.item_id FROM grns g JOIN grn_lines l ON l.grn_id=g.id
                                                    WHERE g.supplier_id=@supplier AND g.status='confirmed'
                                                    UNION SELECT item_id FROM batches WHERE supplier_id=@supplier)");

            // every bucket in the range, so a day without sales shows as zero
            var starts = new List<string>();
            for (var day = from; day <= to; day = day.AddDays(1))
            {
                string start = SalesReportHandler.BucketStart(day, group);
                if (starts.Count == 0 || starts[starts.Count - 1] != start) starts.Add(start);
            }
            int days = (to - from).Days + 1;

            using (var conn = Db.Open())
            {
                var found = conn.Rows($@"SELECT i.id, i.code, i.name, i.generic_name, i.manufacturer, i.active
                                         FROM items i WHERE {string.Join(" AND ", where)}",
                    r => new
                    {
                        Active = r.Int(5) == 1,
                        Row = new MedicineRow { ItemId = r.Int(0), Code = r.Str(1), Name = r.Str(2), GenericName = r.Str(3), Manufacturer = r.Str(4) }
                    }, p);
                var ids = new HashSet<int>(found.Select(f => f.Row.ItemId));
                var sold = new Dictionary<int, Sold>();
                var bills = Sales(conn, p, group, ids, sold);

                var rows = new List<MedicineRow>();
                foreach (var f in found)
                {
                    sold.TryGetValue(f.Row.ItemId, out var s);
                    // a medicine no longer on sale is listed only when it moved in the range
                    if (s == null && !f.Active) continue;
                    long qty = s?.Qty ?? 0;
                    if (moving == "selling" && qty == 0) continue;
                    if (moving == "not_selling" && (qty > 0 || !f.Active)) continue;
                    var row = f.Row;
                    row.Qty = qty;
                    row.NetCents = s?.Net ?? 0;
                    row.CostCents = s?.Cost ?? 0;
                    row.ProfitCents = row.NetCents - row.CostCents;
                    row.MarginBps = Profit.Margin(row.NetCents, row.ProfitCents);
                    row.ReturnedQty = s?.Returned ?? 0;
                    row.Bills = s?.Bills ?? 0;
                    row.AveragePerDay = Math.Round((decimal)qty / days, 2, MidpointRounding.AwayFromZero);
                    rows.Add(row);
                }

                var byName = rows.OrderBy(r => r.Name, StringComparer.OrdinalIgnoreCase).ThenBy(r => r.ItemId);
                var ordered = sort == "name" ? byName
                    : sort == "profit" ? rows.OrderByDescending(r => r.ProfitCents).ThenByDescending(r => r.NetCents).ThenBy(r => r.Name, StringComparer.OrdinalIgnoreCase).ThenBy(r => r.ItemId)
                    : sort == "net" ? rows.OrderByDescending(r => r.NetCents).ThenByDescending(r => r.Qty).ThenBy(r => r.Name, StringComparer.OrdinalIgnoreCase).ThenBy(r => r.ItemId)
                    : rows.OrderByDescending(r => r.Qty).ThenByDescending(r => r.NetCents).ThenBy(r => r.Name, StringComparer.OrdinalIgnoreCase).ThenBy(r => r.ItemId);
                var page = ordered.Skip(offset).Take(limit).ToList();

                if (format == "pivot")
                {
                    var pivot = new MedicinePivotDto { From = SalesReportHandler.Iso(from), To = SalesReportHandler.Iso(to), Group = group, Total = rows.Count, Columns = starts };
                    pivot.Rows = page.Select(r =>
                    {
                        sold.TryGetValue(r.ItemId, out var s);
                        return new MedicinePivotRow
                        {
                            ItemId = r.ItemId, Code = r.Code, Name = r.Name, Total = r.Qty,
                            Values = starts.Select(start => s != null && s.Buckets.TryGetValue(start, out var b) ? b.Qty : 0).ToArray()
                        };
                    }).ToList();
                    return pivot;
                }

                var onHand = conn.Rows("SELECT item_id, SUM(remaining_qty) FROM batches WHERE expiry_date >= @today GROUP BY item_id",
                    r => (Id: r.Int(0), Qty: r.Num(1)), p).ToDictionary(x => x.Id, x => x.Qty);
                // whenever it was last sold, whatever the filters; datetime() evens out the two timestamp styles
                var lastSold = conn.Rows(@"SELECT l.item_id, date(MAX(datetime(b.paid_at)),'localtime')
                                           FROM bill_lines l JOIN bills b ON b.id=l.bill_id WHERE b.status<>'cancelled' GROUP BY l.item_id",
                    r => (Id: r.Int(0), Date: r.Str(1))).ToDictionary(x => x.Id, x => x.Date);
                foreach (var row in page)
                {
                    onHand.TryGetValue(row.ItemId, out row.OnHandQty);
                    lastSold.TryGetValue(row.ItemId, out row.LastSold);
                }

                var report = new MedicineReportDto
                {
                    From = SalesReportHandler.Iso(from), To = SalesReportHandler.Iso(to), Group = group,
                    Days = days, Total = rows.Count, Limit = limit, Offset = offset, Items = page
                };
                // totals and series cover every medicine that passed the filters, not only this page
                var listed = new HashSet<int>(rows.Select(r => r.ItemId));
                var t = report.Totals;
                t.MedicinesSold = rows.Count(r => r.Qty > 0);
                t.Qty = rows.Sum(r => r.Qty);
                t.ReturnedQty = rows.Sum(r => r.ReturnedQty);
                t.NetCents = rows.Sum(r => r.NetCents);
                t.CostCents = rows.Sum(r => r.CostCents);
                t.ProfitCents = t.NetCents - t.CostCents;
                t.MarginBps = Profit.Margin(t.NetCents, t.ProfitCents);
                t.Bills = bills.Where(b => listed.Contains(b.Item)).Select(b => b.Bill).Distinct().Count();
                var series = starts.ToDictionary(s => s, s => new MedicineBucket { Start = s });
                foreach (var pair in sold.Where(x => listed.Contains(x.Key)))
                    foreach (var bucket in pair.Value.Buckets)
                    {
                        series[bucket.Key].Qty += bucket.Value.Qty;
                        series[bucket.Key].NetCents += bucket.Value.Net;
                    }
                report.Series = starts.Select(s => series[s]).ToList();
                return report;
            }
        }

        /// <summary>Adds up sales and returns per medicine; gives back which bills held which medicine.</summary>
        private static HashSet<(long Bill, int Item)> Sales(SQLiteConnection conn, (string, object)[] p, string group,
                                                            HashSet<int> ids, Dictionary<int, Sold> sold)
        {
            Sold Of(int id)
            {
                if (!sold.TryGetValue(id, out var s)) sold.Add(id, s = new Sold());
                return s;
            }

            var bills = new HashSet<(long, int)>();
            var bucketOf = new Dictionary<string, string>();
            string Bucket(string day)
            {
                if (!bucketOf.TryGetValue(day, out var start))
                    bucketOf.Add(day, start = SalesReportHandler.BucketStart(DateTime.ParseExact(day, "yyyy-MM-dd", CultureInfo.InvariantCulture), group));
                return start;
            }
            void Count(Sold s, string day, long qty, long net)
            {
                string start = Bucket(day);
                s.Buckets.TryGetValue(start, out var b);
                s.Buckets[start] = (b.Qty + qty, b.Net + net);
            }

            // CROSS JOIN keeps the date range on the outside, so only the lines of those bills are read. Every line of
            // a bill is read, listed or not, because the bill discount is shared over all of them.
            var lines = Profit.Sold(conn, "FROM bills b CROSS JOIN bill_lines l ON l.bill_id=b.id JOIN batches t ON t.id=l.batch_id " +
                                          "WHERE b.status<>'cancelled' AND " + SalesReportHandler.Filtered, p);
            foreach (var line in lines)
            {
                if (!ids.Contains(line.Item)) continue;
                var s = Of(line.Item);
                s.Qty += line.Qty;
                s.Net += line.Net;
                s.Cost += line.Cost;
                if (bills.Add((line.Bill, line.Item))) s.Bills++;
                Count(s, line.Day, line.Qty, line.Net);
            }

            foreach (var back in Profit.Returned(conn, p))
            {
                if (!ids.Contains(back.Item)) continue;
                var s = Of(back.Item);
                s.Returned += back.Qty;
                s.Net -= back.Refund;
                s.Cost -= back.Cost;
                Count(s, back.Day, 0, -back.Refund);
            }
            return bills;
        }

        // ── GET /api/v1/reports/medicines/filters ────────────────────────────
        public static object Filters(RequestContext rc)
        {
            rc.Auth("owner");
            using (var conn = Db.Open())
                return new MedicineFiltersDto
                {
                    Manufacturers = conn.Rows("SELECT DISTINCT manufacturer FROM items WHERE manufacturer<>'' ORDER BY manufacturer COLLATE NOCASE", r => r.Str(0)),
                    // inactive suppliers too: their medicines are still in past sales
                    Suppliers = conn.Rows("SELECT id, name FROM suppliers ORDER BY name COLLATE NOCASE", r => new SupplierChoice { Id = r.Int(0), Name = r.Str(1) }),
                    Racks = conn.Rows("SELECT DISTINCT rack_location FROM items WHERE rack_location<>'' ORDER BY rack_location COLLATE NOCASE", r => r.Str(0))
                };
        }

        private static int Positive(RequestContext rc, string name, int fallback)
        {
            if (rc.Q(name) == "") return fallback;
            return int.TryParse(rc.Q(name), out var v) && v > 0 ? v : throw new HttpException(400, "invalid " + name);
        }

        /// <summary>The first value is the default.</summary>
        private static string OneOf(RequestContext rc, string name, params string[] values)
        {
            string value = rc.Q(name);
            if (value == "") return values[0];
            return values.Contains(value) ? value : throw new HttpException(400, "unknown " + name);
        }
    }
}
