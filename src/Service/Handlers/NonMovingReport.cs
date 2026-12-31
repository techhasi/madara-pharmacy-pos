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
                WITH sold AS (SELECT DISTINCT l.item_id FROM bills b JOIN bill_lines l ON l.bill_id=b.id
                              WHERE b.status<>'cancelled' AND b.paid_at >= date(@since,'-1 day') AND date(b.paid_at,'localtime') > @since)
                SELECT i.id, i.code, i.name, SUM(t.remaining_qty), SUM(t.remaining_qty * t.cost_cents),
                       (SELECT date(MAX(b.paid_at),'localtime') FROM bill_lines l JOIN bills b ON b.id=l.bill_id
                         WHERE l.item_id=i.id AND b.status<>'cancelled')
                FROM items i JOIN batches t ON t.item_id=i.id AND t.remaining_qty>0
                WHERE i.active=1 AND i.id NOT IN (SELECT item_id FROM sold)
                GROUP BY i.id ORDER BY 5 DESC, i.name",
                r => new NonMovingItem { ItemId = r.Int(0), Code = r.Str(1), Name = r.Str(2), Qty = r.Int(3), ValueCents = r.Num(4), LastSold = r.Str(5) },
                ("@since", since));
            return new NonMovingSummary { Days = days, Count = items.Count, ValueCents = items.Sum(i => i.ValueCents), Items = items };
        }
    }
}
