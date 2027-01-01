using System;
using System.Collections.Generic;
using System.Data.SQLite;
using System.Linq;
using Madara.Shared;
using Newtonsoft.Json.Linq;

namespace Madara.Service.Handlers
{
    /// <summary>US-31: everything the owner may want to question, one list in time order (OQ-116).</summary>
    internal static class ExceptionReport
    {
        private static readonly Dictionary<string, string> Labels = new Dictionary<string, string>
        {
            { "cancelled_bill", "Cancelled bill" }, { "discount_override", "Discount over the limit (owner PIN)" },
            { "below_cost", "Sold below cost" }, { "off_mrp", "Price differs from printed retail" }, { "price_change", "Price change" },
            { "stock_adjustment", "Stock adjustment" }, { "return_without_bill", "Return without a bill" }, { "cash_refund", "Cash refund" },
            { "void_sale", "Voided sale" }, { "reprint", "Reprint" }, { "denied", "Refused action" }, { "lockout", "Login locked out" },
            { "cash_difference", "Shift cash difference" }
        };

        // ── GET /api/v1/reports/exceptions?from=&to=&type=&user_id= ──────────
        public static object Get(RequestContext rc)
        {
            rc.Auth("owner");
            var period = SalesReportHandler.Period(rc);
            string from = SalesReportHandler.Iso(period.From), to = SalesReportHandler.Iso(period.To), type = rc.Q("type");
            if (type != "" && !Labels.ContainsKey(type)) throw new HttpException(400, "unknown type");

            var report = new ExceptionReportDto { From = from, To = to };
            using (var conn = Db.Open())
            using (conn.BeginTransaction(System.Data.IsolationLevel.ReadCommitted))
            {
                var rows = Collect(conn, from, to, type);
                var names = conn.Rows("SELECT id, display_name FROM users", r => (Id: r.Int(0), Name: r.Str(1))).ToDictionary(x => x.Id, x => x.Name);
                foreach (var row in rows)
                {
                    row.Label = Labels[row.Type];
                    if (row.UserId is int id && names.TryGetValue(id, out var name)) row.User = name;
                }
                report.Rows = rows.Where(r => period.User == 0 || r.UserId == period.User)
                    .OrderByDescending(r => r.At.Replace('T', ' '), StringComparer.Ordinal).ToList();
            }
            return report;
        }

        /// <summary>The local date of a stored UTC time is in the period; the plain bounds let an index help.</summary>
        private static string In(string column)
            => $"{column} >= date(@from,'-1 day') AND {column} < date(@to,'+2 day') AND date({column},'localtime') BETWEEN @from AND @to";

        private static List<ExceptionRow> Collect(SQLiteConnection conn, string from, string to, string only)
        {
            var p = new (string, object)[] { ("@from", from), ("@to", to) };
            var rows = new List<ExceptionRow>();
            bool Wanted(string type) => only == "" || only == type;
            // every query gives: time, user, reference, details, amount
            void Query(string type, string sql, Func<System.Data.IDataRecord, string> details = null)
            {
                if (!Wanted(type)) return;
                rows.AddRange(conn.Rows(sql, r => new ExceptionRow
                {
                    Type = type, At = r.Str(0), UserId = r.IsDBNull(1) ? (int?)null : r.Int(1), Reference = r.Str(2),
                    Details = details == null ? r.Str(3) : details(r), AmountCents = r.IsDBNull(4) ? (long?)null : r.Num(4)
                }, p));
            }

            Query("cancelled_bill", @"SELECT a.logged_at, a.user_id, b.bill_no, a.new_json, b.net_cents
                                      FROM audit_log a JOIN bills b ON b.id=a.entity_id
                                      WHERE a.action='bill_cancel' AND " + In("a.logged_at"),
                r => (string)Json(r.Str(3))["reason"]);
            Query("discount_override", @"SELECT paid_at, cashier_id, bill_no, discount_reason, gross_cents-net_cents FROM bills
                                         WHERE discount_reason LIKE '%[approved by %' AND " + In("paid_at"));

            if (Wanted("below_cost"))
            {
                // the net of each line after its share of the bill discount, as the profit figures have it
                var args = new (string, object)[] { ("@from", from), ("@to", to), ("@user", 0), ("@method", ""), ("@type", "") };
                conn.Exec("DROP TABLE IF EXISTS temp.checked");        // pooled connections keep temporary tables
                conn.Exec($@"CREATE TEMP TABLE checked AS
                             SELECT b.id, date(b.paid_at,'localtime') AS day, b.cashier_id, b.gross_cents, b.net_cents
                             FROM bills b WHERE {SalesReportHandler.Filtered} AND b.status<>'cancelled' ORDER BY b.id", args);
                var loss = Profit.Sold(conn, "temp.checked", args, "1").Where(l => l.Net < l.Cost).ToList();
                conn.Exec("DROP TABLE temp.checked");
                foreach (var bill in loss.GroupBy(l => l.Bill))
                {
                    var head = conn.Rows("SELECT paid_at, bill_no, cashier_id FROM bills WHERE id=@id",
                        r => new { At = r.Str(0), No = r.Str(1), User = r.Int(2) }, ("@id", bill.Key))[0];
                    var items = bill.Select(l => conn.Text("SELECT name FROM items WHERE id=@id", ("@id", l.Item))).Distinct();
                    rows.Add(new ExceptionRow
                    {
                        Type = "below_cost", At = head.At, UserId = head.User, Reference = head.No,
                        Details = string.Join(", ", items), AmountCents = bill.Sum(l => l.Cost - l.Net)
                    });
                }
            }

            if (Wanted("off_mrp"))
                rows.AddRange(conn.Rows(@"SELECT g.received_at, g.received_by, i.code, i.name, l.selling_price_cents, l.retail_price_cents,
                                                 COALESCE(l.pack_size, i.pack_size), l.retail_per_unit, g.invoice_no
                                          FROM grns g JOIN grn_lines l ON l.grn_id=g.id JOIN items i ON i.id=l.item_id
                                          WHERE g.status='confirmed' AND l.retail_price_cents > 0 AND " + In("g.received_at"),
                    r =>
                    {
                        long price = r.Num(4), retail = GrnMath.RetailUnit(r.Num(5), r.Int(6), r.Int(7) == 1);
                        return price == retail ? null : new ExceptionRow
                        {
                            Type = "off_mrp", At = r.Str(0), UserId = r.Int(1), Reference = r.Str(2),
                            Details = $"{r.Str(3)}: sells at {Money.Format(price)}, printed retail {Money.Format(retail)} a unit (invoice {r.Str(8)})",
                            AmountCents = price - retail
                        };
                    }, p).Where(r => r != null));

            // a bulk update or a product form edit can also move the price off the retail printed on the last delivery
            if (Wanted("off_mrp"))
                rows.AddRange(conn.Rows(@"SELECT n.effective_from, n.created_by, i.code, i.name, n.selling_price_cents, l.retail_price_cents,
                                                 COALESCE(l.pack_size, i.pack_size), l.retail_per_unit
                                          FROM item_prices n JOIN items i ON i.id=n.item_id
                                          JOIN grn_lines l ON l.id=(SELECT MAX(x.id) FROM grn_lines x JOIN grns g ON g.id=x.grn_id
                                                 WHERE x.item_id=n.item_id AND g.status='confirmed' AND x.retail_price_cents > 0
                                                   AND julianday(g.received_at) <= julianday(n.effective_from))
                                          WHERE n.change_reason IN ('bulk','edit') AND n.selling_price_cents <> COALESCE(
                                                  (SELECT selling_price_cents FROM item_prices o WHERE o.item_id=n.item_id AND o.id<n.id
                                                   ORDER BY o.id DESC LIMIT 1), 0)
                                            AND " + In("n.effective_from"),
                    r =>
                    {
                        long price = r.Num(4), retail = GrnMath.RetailUnit(r.Num(5), r.Int(6), r.Int(7) == 1);
                        return price == retail ? null : new ExceptionRow
                        {
                            Type = "off_mrp", At = r.Str(0), UserId = r.IsDBNull(1) ? (int?)null : r.Int(1), Reference = r.Str(2),
                            Details = $"{r.Str(3)}: price changed to {Money.Format(price)}, printed retail {Money.Format(retail)} a unit",
                            AmountCents = price - retail
                        };
                    }, p).Where(r => r != null));

            // prices are never overwritten: a change is a row whose prices differ from the row before it
            Query("price_change", @"SELECT n.effective_from, n.created_by, i.code, i.name, n.selling_price_cents,
                                           o.selling_price_cents, o.wholesale_price_cents, n.wholesale_price_cents
                                    FROM item_prices n JOIN items i ON i.id=n.item_id
                                    JOIN item_prices o ON o.id=(SELECT MAX(id) FROM item_prices x WHERE x.item_id=n.item_id AND x.id<n.id)
                                    WHERE o.selling_price_cents>0 AND (o.selling_price_cents<>n.selling_price_cents
                                          OR o.wholesale_price_cents<>n.wholesale_price_cents) AND " + In("n.effective_from"),
                r => $"{r.Str(3)}: selling {Money.Format(r.Num(5))} to {Money.Format(r.Num(4))}, wholesale {Money.Format(r.Num(6))} to {Money.Format(r.Num(7))}");

            Query("stock_adjustment", @"SELECT s.adjusted_at, s.adjusted_by, i.code,
                                               i.name || ' batch ' || b.batch_no || ': ' || s.reason || ', ' || printf('%+d', s.qty_change) || ' units'
                                               || CASE WHEN s.damaged_change<>0 THEN ', damaged ' || printf('%+d', s.damaged_change) ELSE '' END
                                               || COALESCE(' - ' || NULLIF(s.note,''), ''),
                                               -- a write-off of units set aside as damaged changes only the damaged figure
                                               COALESCE(s.value_cents, CASE WHEN s.qty_change<>0 THEN s.qty_change ELSE s.damaged_change END * b.cost_cents)
                                        FROM stock_adjustments s JOIN batches b ON b.id=s.batch_id JOIN items i ON i.id=s.item_id
                                        WHERE " + In("s.adjusted_at"));
            Query("return_without_bill", @"SELECT issued_at, issued_by, cn_no, reason, total_cents FROM credit_notes
                                           WHERE original_bill_id IS NULL AND status<>'cancelled' AND " + In("issued_at"));
            Query("cash_refund", @"SELECT m.at, m.by_user_id, c.cn_no, m.reason, m.amount_cents
                                   FROM cash_movements m JOIN credit_notes c ON c.id=m.credit_note_id WHERE " + In("m.at"));
            Query("void_sale", @"SELECT a.logged_at, a.user_id, s.slip_no,
                                        CASE a.action WHEN 'slip_cancel' THEN 'Sale cancelled before payment' ELSE 'Held sale discarded' END,
                                        (SELECT SUM(line_total_cents) FROM slip_lines WHERE slip_id=s.id)
                                 FROM audit_log a JOIN slips s ON s.id=a.entity_id
                                 WHERE a.action IN ('slip_cancel','hold_discard') AND " + In("a.logged_at"));
            // the first print of a claim is not a reprint; every later one is marked as a copy
            Query("reprint", @"SELECT a.logged_at, a.user_id, b.bill_no, 'Bill receipt printed again', NULL
                               FROM audit_log a JOIN bills b ON b.id=a.entity_id
                               WHERE a.action='bill_reprint' AND " + In("a.logged_at") + @"
                               UNION ALL
                               SELECT a.logged_at, a.user_id, COALESCE(c.claim_no, printf('CL%06d', a.entity_id)),
                                      CASE WHEN c.id IS NULL THEN 'Claim bill printed again (copy) - claim deleted' ELSE 'Claim bill printed again (copy)' END, NULL
                               FROM audit_log a LEFT JOIN insurance_claims c ON c.id=a.entity_id
                               WHERE a.action='claim_print' AND a.new_json LIKE '%""copy"":true%' AND " + In("a.logged_at"));
            Query("reprint", @"SELECT logged_at, user_id, json_extract(new_json,'$.reference'), json_extract(new_json,'$.what'), NULL
                               FROM audit_log WHERE action='print_again' AND " + In("logged_at"));
            Query("denied", @"SELECT logged_at, user_id, ip_or_station, new_json, NULL FROM audit_log
                              WHERE action='auth_denied' AND " + In("logged_at"),
                r =>
                {
                    var j = Json(r.Str(3));
                    return $"{j["method"]} {j["path"]} ({j["status"]})";
                });
            // the rule of Credentials.Verify: the fifth wrong PIN in 10 minutes since the last login locks the account
            Query("lockout", @"SELECT a.logged_at, a.user_id, a.ip_or_station, 'Five wrong PINs in 10 minutes; locked for 15', NULL
                               FROM audit_log a
                               WHERE a.action='auth_login_fail' AND a.user_id IS NOT NULL AND " + In("a.logged_at") + @"
                                 AND (SELECT COUNT(*) FROM audit_log f WHERE f.user_id=a.user_id AND f.action='auth_login_fail' AND f.id<=a.id
                                        AND f.logged_at >= strftime('%Y-%m-%dT%H:%M:%fZ', a.logged_at, '-10 minutes')
                                        AND f.id > COALESCE((SELECT MAX(id) FROM audit_log l WHERE l.user_id=a.user_id
                                                             AND l.action='auth_login' AND l.id<a.id), 0)) >= 5");
            Query("cash_difference", @"SELECT closed_at, closed_by, 'Shift ' || id,
                                              'Difference between counted and expected cash' || COALESCE(' - ' || NULLIF(notes,''), ''), variance_cents
                                       FROM shifts WHERE closed_at IS NOT NULL AND COALESCE(variance_cents,0)<>0 AND " + In("closed_at"));
            return rows;
        }

        private static JObject Json(string text) => string.IsNullOrEmpty(text) ? new JObject() : JObject.Parse(text);
    }
}
