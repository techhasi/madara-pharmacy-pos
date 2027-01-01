using System;
using System.Data.SQLite;
using System.Globalization;
using System.Linq;
using Madara.Shared;

namespace Madara.Service.Handlers
{
    /// <summary>Active items with stock and no sale in non_moving_days (US-32, OQ-117), valued at cost.</summary>
    internal static class NonMovingReport
    {
        private const int CardSize = 10;

        // ── GET /api/v1/reports/non-moving ───────────────────────────────────
        public static object Get(RequestContext rc)
        {
            rc.Auth("owner");
            using (var conn = Db.Open()) return Load(conn);
        }

        internal static void Fill(SQLiteConnection conn, DashboardDto d)
        {
            var all = Load(conn);
            all.Items = all.Items.Take(CardSize).ToList();
            d.NonMoving = all;
        }

        private static NonMovingSummary Load(SQLiteConnection conn)
        {
            int days = Db.GetIntSetting(conn, "non_moving_days", 90);
            string since = DateTime.Today.AddDays(-days).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            var items = conn.Rows(@"
                WITH moved AS (SELECT l.item_id, l.qty FROM bills b JOIN bill_lines l ON l.bill_id=b.id
                               WHERE b.status<>'cancelled' AND b.paid_at >= date(@since,'-1 day') AND date(b.paid_at,'localtime') > @since
                               UNION ALL
                               SELECT l.item_id, -l.qty FROM credit_notes c JOIN credit_note_lines l ON l.credit_note_id=c.id
                                      JOIN bills b ON b.id=c.original_bill_id
                               -- only returns of sales made in the same days (OQ-210)
                               WHERE c.status<>'cancelled' AND b.status<>'cancelled' AND b.paid_at >= date(@since,'-1 day')
                                 AND date(b.paid_at,'localtime') > @since),
                     sold AS (SELECT item_id FROM moved GROUP BY item_id HAVING SUM(qty) > 0),
                     -- sales the customer brought back in full are not sales
                     back AS (SELECT c.original_bill_id AS bill_id, r.item_id FROM credit_notes c
                                     JOIN credit_note_lines r ON r.credit_note_id=c.id
                              WHERE c.status<>'cancelled' AND c.original_bill_id IS NOT NULL GROUP BY 1, 2
                              HAVING SUM(r.qty) >= (SELECT SUM(x.qty) FROM bill_lines x
                                                    WHERE x.bill_id=c.original_bill_id AND +x.item_id=r.item_id))
                SELECT i.id, i.code, i.name, SUM(t.remaining_qty), SUM((t.remaining_qty - MIN(t.free_qty, t.remaining_qty)) * t.cost_cents),
                       (SELECT date(MAX(b.paid_at),'localtime') FROM bill_lines l JOIN bills b ON b.id=l.bill_id
                         WHERE l.item_id=i.id AND b.status<>'cancelled'
                           AND (l.bill_id, l.item_id) NOT IN (SELECT bill_id, item_id FROM back))
                FROM items i JOIN batches t ON t.item_id=i.id AND t.remaining_qty>0
                WHERE i.active=1 AND i.id NOT IN (SELECT item_id FROM sold)
                GROUP BY i.id ORDER BY 5 DESC, i.name",
                r => new NonMovingItem { ItemId = r.Int(0), Code = r.Str(1), Name = r.Str(2), Qty = r.Int(3), ValueCents = r.Num(4), LastSold = r.Str(5) },
                ("@since", since));
            return new NonMovingSummary { Days = days, Count = items.Count, ValueCents = items.Sum(i => i.ValueCents), Items = items };
        }
    }
}
