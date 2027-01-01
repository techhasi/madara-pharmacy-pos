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
            public long LastBill;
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
                var daily = new List<(string Day, long Qty, long Net)>();
                // listed sales figures are those of the medicines the filters pick; none sold when asking for the unsold
                // by id, as found above: a text filter asked again for every line took seconds. "+" leaves the lines read by bill.
                string picked = where.Count == 1 ? "" : " AND +l.item_id IN (" + string.Join(",", ids) + ")";
                var (lines, plainBills) = Sales(conn, p, group, ids, sold, format == "pivot", moving == "not_selling" ? null : picked, daily);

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
                // whenever it was last sold, whatever the filters; datetime() evens out the two timestamp styles.
                // Only the page's medicines are looked up (QP-9); their ids are numbers from the database.
                var lastSold = conn.Rows($@"SELECT l.item_id, date(MAX(datetime(b.paid_at)),'localtime')
                                           FROM bill_lines l JOIN bills b ON b.id=l.bill_id WHERE b.status<>'cancelled' AND l.item_id IN ({string.Join(",", page.Select(r => r.ItemId))}) GROUP BY l.item_id",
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
                // the lines of a bill come together, so its bill is counted when it differs from the one before
                long last = 0;
                foreach (var line in lines)
                    if (line.Bill != last && listed.Contains(line.Item)) { t.Bills++; last = line.Bill; }
                t.Bills += plainBills;
                var series = starts.ToDictionary(s => s, s => new MedicineBucket { Start = s });
                foreach (var pair in sold.Where(x => listed.Contains(x.Key)))
                    foreach (var bucket in pair.Value.Buckets)
                    {
                        series[bucket.Key].Qty += bucket.Value.Qty;
                        series[bucket.Key].NetCents += bucket.Value.Net;
                    }
                foreach (var d in daily)
                {
                    var bucket = series[SalesReportHandler.BucketStart(DateTime.ParseExact(d.Day, "yyyy-MM-dd", CultureInfo.InvariantCulture), group)];
                    bucket.Qty += d.Qty;
                    bucket.NetCents += d.Net;
                }
                report.Series = starts.Select(s => series[s]).ToList();
                return report;
            }
        }

        /// <summary>
        /// Adds up sales and returns per medicine. Bills without a discount are added up by the database (QP-9): their
        /// net is the line total. Discounted ones are read line by line, as the discount is shared in whole cents.
        /// Gives back the lines of the discounted bills, and the number of other bills among the picked
        /// medicines, whose daily figures go into <paramref name="daily"/> (not for the pivot, which has them per medicine).
        /// </summary>
        private static (List<Profit.Line>, int) Sales(SQLiteConnection conn, (string, object)[] p, string group,
                                                            HashSet<int> ids, Dictionary<int, Sold> sold,
                                                                  bool perDay, string picked, List<(string Day, long Qty, long Net)> daily)
        {
            Sold Of(int id)
            {
                if (!sold.TryGetValue(id, out var s)) sold.Add(id, s = new Sold());
                return s;
            }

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

            // The bills of the range are picked once, for all the queries below (QP-9). Every line of a bill is read,
            // listed or not, because the bill discount is shared over all of them.
            conn.Exec("DROP TABLE IF EXISTS temp.med_bills");        // pooled connections keep temporary tables
            conn.Exec($@"CREATE TEMP TABLE med_bills AS
                         SELECT b.id, date(b.paid_at,'localtime') AS day, b.cashier_id, b.gross_cents, b.net_cents
                         FROM bills b WHERE b.status<>'cancelled' AND {SalesReportHandler.Filtered}", p);
            var lines = Profit.Sold(conn, "temp.med_bills", p, "s.gross_cents<>s.net_cents");
            foreach (var line in lines)
            {
                if (!ids.Contains(line.Item)) continue;
                var s = Of(line.Item);
                s.Qty += line.Qty;
                s.Net += line.Net;
                s.Cost += line.Cost;
                if (s.LastBill != line.Bill) { s.Bills++; s.LastBill = line.Bill; }
                Count(s, line.Day, line.Qty, line.Net);
            }

            const string Plain = "FROM temp.med_bills s CROSS JOIN bill_lines l ON l.bill_id=s.id CROSS JOIN batches t ON t.id=l.batch_id " +
                                 "WHERE s.gross_cents=s.net_cents";
            const string Sums = "SUM(l.qty), SUM(l.line_total_cents), SUM(COALESCE(l.cost_cents, l.qty*t.cost_cents)), COUNT(DISTINCT s.id) ";
            var totals = conn.Rows("SELECT l.item_id, " + (perDay ? "s.day, " : "NULL, ") + Sums + Plain +
                                   (perDay ? " GROUP BY 1, 2" : " GROUP BY 1"),
                r => (Item: r.Int(0), Day: r.Str(1), Qty: r.Num(2), Net: r.Num(3), Cost: r.Num(4), Bills: r.Int(5)), p);
            foreach (var x in totals)
            {
                if (!ids.Contains(x.Item)) continue;
                var s = Of(x.Item);
                s.Qty += x.Qty;
                s.Net += x.Net;
                s.Cost += x.Cost;
                s.Bills += x.Bills;                     // a bill has one day, so no bill is counted twice
                if (perDay) Count(s, x.Day, x.Qty, x.Net);
            }
            int plainBills = 0;
            if (picked != null)
            {
                var days = conn.Rows("SELECT s.day, SUM(l.qty), SUM(l.line_total_cents), COUNT(DISTINCT s.id) " +
                                     Plain + picked + " GROUP BY 1",
                    r => (Day: r.Str(0), Qty: r.Num(1), Net: r.Num(2), Bills: r.Int(3)), p);
                plainBills = days.Sum(d => d.Bills);
                if (!perDay) daily.AddRange(days.Select(d => (d.Day, d.Qty, d.Net)));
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
            conn.Exec("DROP TABLE temp.med_bills");
            return (lines, plainBills);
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
