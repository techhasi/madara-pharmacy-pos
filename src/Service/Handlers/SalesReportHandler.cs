using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Madara.Shared;

namespace Madara.Service.Handlers
{
    /// <summary>
    /// The Reports screen (docs/specs/reports.md). Days are the main PC's local dates and every bill paid
    /// counts, cancelled ones too, exactly as in the daily summary; their refunds show under returns.
    /// </summary>
    public static class SalesReportHandler
    {
        private const int MaxDays = 400, TopCount = 10, ExpiryMonths = 12;

        // the same list as the CHECK on bill_payments.method
        private static readonly string[] Methods = { "cash", "card", "lankaQR", "transfer", "wallet", "voucher", "cheque", "credit" };

        // The plain paid_at bounds use idx_bills_paid_at. Rows more than a day inside them are certainly in the
        // local range; only those near the ends need their local date worked out.
        // "+x.method" keeps SQLite on the bill_id index inside EXISTS instead of the method index.
        private const string Range = "b.paid_at >= date(@from,'-1 day') AND b.paid_at < date(@to,'+2 day')" +
            " AND ((b.paid_at >= date(@from,'+1 day') AND b.paid_at < date(@to,'-1 day')) OR date(b.paid_at,'localtime') BETWEEN @from AND @to)";
        internal const string Filtered = Range +
            " AND (@user=0 OR b.cashier_id=@user)" +
            " AND (@type='' OR b.type=@type)" +
            " AND (@method='' OR EXISTS(SELECT 1 FROM bill_payments x WHERE x.bill_id=b.id AND +x.method=@method))";

        // ── GET /api/v1/reports/sales?from=&to=&group=&user_id=&method=&sale_type= ────
        public static object Sales(RequestContext rc)
        {
            rc.Auth("owner");
            var (from, to, group, user, method, type) = Period(rc);

            var p = new (string, object)[] { ("@from", Iso(from)), ("@to", Iso(to)), ("@user", user), ("@method", method), ("@type", type) };
            var report = new SalesReportDto { From = Iso(from), To = Iso(to), Group = group };
            using (var conn = Db.Open())
            {
                // the bills are picked once, so every section describes the same sales
                conn.Exec("DROP TABLE IF EXISTS temp.sold");        // pooled connections keep temporary tables
                conn.Exec($@"CREATE TEMP TABLE sold AS
                             SELECT b.id, date(b.paid_at,'localtime') AS day, b.cashier_id, b.status,
                                    b.gross_cents, b.net_cents, b.change_cents
                             FROM bills b WHERE {Filtered}", p);
                var sales = conn.Rows(@"SELECT day, cashier_id, COUNT(*), SUM(gross_cents), SUM(gross_cents-net_cents),
                                               SUM(net_cents), SUM(change_cents)
                                        FROM temp.sold GROUP BY 1, 2",
                    r => new { Date = r.Str(0), User = r.Int(1), Bills = r.Int(2), Gross = r.Num(3), Discount = r.Num(4), Net = r.Num(5), Change = r.Num(6) });

                // a return belongs to the cashier of the bill; one without a bill to whoever issued it
                var returns = conn.Rows(@"
                    SELECT COALESCE(b.cashier_id, c.issued_by), SUM(c.total_cents)
                    FROM credit_notes c LEFT JOIN bills b ON b.id=c.original_bill_id
                    WHERE c.status<>'cancelled' AND date(c.issued_at,'localtime') BETWEEN @from AND @to
                      AND (@user=0 OR COALESCE(b.cashier_id, c.issued_by)=@user) AND (@type='' OR b.type=@type)
                      AND (@method='' OR EXISTS(SELECT 1 FROM bill_payments x WHERE x.bill_id=c.original_bill_id AND +x.method=@method))
                    GROUP BY 1",
                    r => new { User = r.Int(0), Total = r.Num(1) }, p).ToDictionary(x => x.User, x => x.Total);

                var t = report.Totals;
                t.Bills = sales.Sum(s => s.Bills);
                t.GrossCents = sales.Sum(s => s.Gross);
                t.DiscountCents = sales.Sum(s => s.Discount);
                t.NetCents = sales.Sum(s => s.Net);
                t.ReturnsCents = returns.Values.Sum();
                t.AverageCents = Average(t.NetCents, t.Bills);

                var sold = Profit.Sold(conn, "temp.sold", p, "s.status<>'cancelled'");
                var back = Profit.Returned(conn, p);
                t.Profit = Profit.Figures(sold, back);

                // every bucket in the range, so a day without sales shows as zero
                var buckets = new Dictionary<string, ReportBucket>();
                for (var day = from; day <= to; day = day.AddDays(1))
                {
                    string start = BucketStart(day, group);
                    if (buckets.ContainsKey(start)) continue;
                    var bucket = new ReportBucket { Start = start };
                    buckets.Add(start, bucket);
                    report.Series.Add(bucket);
                }
                foreach (var s in sales)
                {
                    var bucket = buckets[BucketStart(DateTime.ParseExact(s.Date, "yyyy-MM-dd", CultureInfo.InvariantCulture), group)];
                    bucket.NetCents += s.Net;
                    bucket.Bills += s.Bills;
                }
                var bucketOf = new Dictionary<string, string>();     // a year has few days and very many lines
                string BucketOf(string day)
                {
                    if (!bucketOf.TryGetValue(day, out var start))
                        bucketOf.Add(day, start = BucketStart(DateTime.ParseExact(day, "yyyy-MM-dd", CultureInfo.InvariantCulture), group));
                    return start;
                }
                var soldIn = sold.ToLookup(l => BucketOf(l.Day));
                var backIn = back.ToLookup(r => BucketOf(r.Day));
                foreach (var bucket in report.Series) bucket.Profit = Profit.Figures(soldIn[bucket.Start], backIn[bucket.Start]);

                var names = conn.Rows("SELECT id, display_name FROM users", r => new { Id = r.Int(0), Name = r.Str(1) })
                    .ToDictionary(x => x.Id, x => x.Name);
                report.Staff = sales.Select(s => s.User).Union(returns.Keys).Select(id =>
                {
                    var mine = sales.Where(s => s.User == id).ToList();
                    var row = new ReportStaff
                    {
                        UserId = id, Name = names.TryGetValue(id, out var name) ? name : "user " + id,
                        Bills = mine.Sum(s => s.Bills), GrossCents = mine.Sum(s => s.Gross),
                        DiscountCents = mine.Sum(s => s.Discount), NetCents = mine.Sum(s => s.Net),
                        ReturnsCents = returns.TryGetValue(id, out var refunded) ? refunded : 0,
                        Profit = Profit.Figures(sold.Where(l => l.User == id), back.Where(r => r.User == id))
                    };
                    row.AverageCents = Average(row.NetCents, row.Bills);
                    return row;
                }).OrderByDescending(s => s.NetCents).ThenBy(s => s.Name).ToList();

                // cash is shown net of the change handed back
                long change = sales.Sum(s => s.Change);
                report.Methods = conn.Rows(@"SELECT p.method, SUM(p.amount_cents), COUNT(DISTINCT p.bill_id)
                                              FROM temp.sold s CROSS JOIN bill_payments p ON p.bill_id=s.id
                                              WHERE @method='' OR p.method=@method GROUP BY p.method",
                    r => new ReportMethod { Method = r.Str(0), AmountCents = r.Num(1) - (r.Str(0) == "cash" ? change : 0), Bills = r.Int(2) }, p)
                    .OrderByDescending(m => m.AmountCents).ToList();
                if (method == "" || method == "card")
                    report.Cards = ShiftHandler.CardTotals(conn, "temp.sold s CROSS JOIN bill_payments p ON p.bill_id=s.id WHERE 1", p);

                // cancelled bills are left out, as in the dashboard's top sellers (OQ-31)
                // every item's name: picking out those sold meant reading every line of the range again (QP-13)
                var itemNames = conn.Rows("SELECT id, name FROM items", r => (Id: r.Int(0), Name: r.Str(1))).ToDictionary(x => x.Id, x => x.Name);
                var returnedItems = back.ToLookup(r => r.Item);
                var items = sold.GroupBy(l => l.Item).Select(g => new ReportItem
                {
                    ItemId = g.Key, Name = itemNames[g.Key], Qty = g.Sum(l => l.Qty), SalesCents = g.Sum(l => l.Gross),
                    Profit = Profit.Figures(g, returnedItems[g.Key])
                }).ToList();
                report.TopItems = items.OrderByDescending(i => i.Profit.SalesCents).ThenByDescending(i => i.Qty).ThenBy(i => i.Name, StringComparer.Ordinal).ThenBy(i => i.ItemId).Take(TopCount).ToList();
                report.TopProfitItems = items.OrderByDescending(i => i.Profit.ProfitCents).ThenByDescending(i => i.Profit.SalesCents).ThenBy(i => i.Name, StringComparer.Ordinal).ThenBy(i => i.ItemId).Take(TopCount).ToList();
                conn.Exec("DROP TABLE temp.sold");
            }
            return report;
        }

        /// <summary>The parameters every sales report shares: from, to, group, user_id, method and sale_type (given back as bills.type).</summary>
        internal static (DateTime From, DateTime To, string Group, int User, string Method, string Type) Period(RequestContext rc)
        {
            DateTime from = Date(rc, "from", DateTime.Today), to = Date(rc, "to", from);
            if (from > to) throw new HttpException(400, "from must not be after to");
            if ((to - from).Days >= MaxDays) throw new HttpException(400, $"the range is limited to {MaxDays} days");
            string group = rc.Q("group") == "" ? "day" : rc.Q("group");
            if (group != "day" && group != "week" && group != "month") throw new HttpException(400, "group must be day, week or month");
            int user = 0;
            if (rc.Q("user_id") != "" && (!int.TryParse(rc.Q("user_id"), out user) || user <= 0)) throw new HttpException(400, "invalid user_id");
            string method = rc.Q("method");
            if (method != "" && !Methods.Contains(method)) throw new HttpException(400, "unknown payment method");
            string sale = rc.Q("sale_type");
            if (sale != "" && sale != "retail" && sale != "wholesale") throw new HttpException(400, "sale_type must be retail or wholesale");
            // a counter sale is stored as 'normal'
            return (from, to, group, user, method, sale == "retail" ? "normal" : sale);
        }

        // ── GET /api/v1/reports/purchases?from=&to= ──────────────────────────
        /// <summary>Confirmed goods received by invoice date, with the discount and VAT of the period.</summary>
        public static object Purchases(RequestContext rc)
        {
            rc.Auth("owner");
            var period = Period(rc);
            var report = new PurchaseReportDto { From = Iso(period.From), To = Iso(period.To) };
            using (var conn = Db.Open())
                report.Rows = conn.Rows(@"SELECT g.id, g.invoice_date, g.invoice_no, s.name, COALESCE(g.invoice_gross_cents,0),
                                                 COALESCE(g.invoice_discount_cents,0), g.vat_cents,
                                                 COALESCE(g.invoice_total_cents,
                                                          (SELECT SUM(l.received_qty * l.unit_cost_cents) FROM grn_lines l WHERE l.grn_id=g.id), 0)
                                          FROM grns g JOIN suppliers s ON s.id=g.supplier_id
                                          WHERE g.status='confirmed' AND g.invoice_date BETWEEN @from AND @to
                                          ORDER BY g.invoice_date, g.id",
                    r => new PurchaseRow
                    {
                        GrnId = r.Int(0), InvoiceDate = r.Str(1), InvoiceNo = r.Str(2), Supplier = r.Str(3), GrossCents = r.Num(4),
                        DiscountCents = r.Num(5), VatCents = r.Num(6), NetCents = r.Num(7)
                    }, ("@from", report.From), ("@to", report.To));
            report.GrossCents = report.Rows.Sum(r => r.GrossCents);
            report.DiscountCents = report.Rows.Sum(r => r.DiscountCents);
            report.VatCents = report.Rows.Sum(r => r.VatCents);
            report.NetCents = report.Rows.Sum(r => r.NetCents);
            return report;
        }

        // ── GET /api/v1/reports/stock ────────────────────────────────────────
        public static object Stock(RequestContext rc)
        {
            rc.Auth("owner");
            using (var conn = Db.Open())
            {
                string today = Db.Today;
                var p = new (string, object)[] { ("@today", today), ("@soon", StockQueries.SoonDate(conn)) };
                var report = conn.Rows(@"
                    SELECT COALESCE(SUM(CASE WHEN b.expiry_date >= @today THEN (b.remaining_qty - MIN(b.free_qty, b.remaining_qty))*b.cost_cents END),0),
                           COALESCE(SUM(CASE WHEN b.expiry_date >= @today THEN b.remaining_qty*
                               (SELECT selling_price_cents FROM item_prices WHERE item_id=b.item_id ORDER BY id DESC LIMIT 1) END),0),
                           COALESCE(SUM(CASE WHEN b.expiry_date < @today THEN (b.remaining_qty - MIN(b.free_qty, b.remaining_qty))*b.cost_cents END),0)
                    FROM batches b WHERE b.remaining_qty>0",
                    r => new StockReportDto { CostCents = r.Num(0), RetailCents = r.Num(1), ExpiredCostCents = r.Num(2) }, ("@today", today))[0];
                // damaged units are valued apart, whatever their date; none of the figures above holds them
                var damaged = conn.Rows("SELECT COALESCE(SUM(damaged_qty),0), COALESCE(SUM((damaged_qty - damaged_free_qty)*cost_cents),0) FROM batches WHERE damaged_qty>0",
                    r => new { Qty = r.Num(0), Cost = r.Num(1) })[0];
                report.DamagedQty = damaged.Qty;
                report.DamagedCostCents = damaged.Cost;
                // unexpired units, the free ones (bonus and replacements) apart from the paid ones
                var units = conn.Rows(@"SELECT COALESCE(SUM(remaining_qty - MIN(free_qty, remaining_qty)),0), COALESCE(SUM(MIN(free_qty, remaining_qty)),0)
                                        FROM batches WHERE remaining_qty>0 AND expiry_date >= @today",
                    r => new { Paid = r.Num(0), Free = r.Num(1) }, ("@today", today))[0];
                report.PaidQty = units.Paid;
                report.FreeQty = units.Free;

                var counts = conn.Rows(StockQueries.With +
                    $"SELECT SUM({StockQueries.Low}), SUM({StockQueries.Out}), SUM({StockQueries.Expiring}), SUM({StockQueries.Expired})" +
                    StockQueries.From + "WHERE i.active=1",
                    r => new[] { r.Int(0), r.Int(1), r.Int(2), r.Int(3) }, p)[0];
                report.LowCount = counts[0];
                report.OutCount = counts[1];
                report.ExpiringCount = counts[2];
                report.ExpiredCount = counts[3];

                // '' is the bucket for stock already past its date
                var months = conn.Rows(@"
                    SELECT CASE WHEN expiry_date < @today THEN '' ELSE substr(expiry_date,1,7) END,
                           COUNT(*), SUM(remaining_qty), SUM((remaining_qty - MIN(free_qty, remaining_qty))*cost_cents)
                    FROM batches WHERE remaining_qty>0 AND expiry_date < date(@today,'start of month',@ahead) GROUP BY 1",
                    r => new ReportExpiryMonth { Month = r.Str(0), Batches = r.Int(1), Qty = r.Num(2), CostCents = r.Num(3) },
                    ("@today", today), ("@ahead", $"+{ExpiryMonths} months")).ToDictionary(m => m.Month);
                var first = new DateTime(DateTime.Today.Year, DateTime.Today.Month, 1);
                foreach (var month in new[] { "" }.Concat(Enumerable.Range(0, ExpiryMonths)
                             .Select(i => first.AddMonths(i).ToString("yyyy-MM", CultureInfo.InvariantCulture))))
                    report.Expiry.Add(months.TryGetValue(month, out var m) ? m : new ReportExpiryMonth { Month = month });
                return report;
            }
        }

        private static DateTime Date(RequestContext rc, string name, DateTime fallback)
        {
            string value = rc.Q(name);
            if (value == "") return fallback;
            if (!DateTime.TryParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)
                || date.Year < 2000 || date.Year > 2999) throw new HttpException(400, name + " must be yyyy-MM-dd");
            return date;
        }

        internal static string Iso(DateTime d) => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

        /// <summary>Weeks start on Monday; a week or month is named by its first day, even if outside the range.</summary>
        internal static string BucketStart(DateTime day, string group)
            => Iso(group == "week" ? day.AddDays(-(((int)day.DayOfWeek + 6) % 7))
                 : group == "month" ? new DateTime(day.Year, day.Month, 1) : day);

        private static long Average(long net, int bills) => bills == 0 ? 0 : (net * 2 + bills) / (bills * 2);
    }
}
