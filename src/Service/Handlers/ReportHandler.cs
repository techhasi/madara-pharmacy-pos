using System;
using System.Collections.Generic;
using System.Data.SQLite;

namespace Madara.Service.Handlers
{
    public static class ReportHandler
    {
        // ── GET /api/v1/reports/daily-summary ────────────────────────────────
        public static object DailySummary(RequestContext rc)
        {
            rc.Auth("owner");
            string date = rc.Q("date");
            if (string.IsNullOrEmpty(date)) date = DateTime.UtcNow.ToString("yyyy-MM-dd");

            using (var conn = Db.Open())
            {
                long billsCount=0, grossCents=0, discountCents=0, netCents=0, returnsCents=0;
                using (var cmd = conn.CreateCommand())
                {
                    cmd.CommandText = @"SELECT COUNT(*), COALESCE(SUM(gross_cents),0),
                                               COALESCE(SUM(gross_cents-net_cents),0), COALESCE(SUM(net_cents),0)
                                        FROM bills WHERE DATE(paid_at)=@d AND status IN ('paid','dispensed','cancelled')";
                    cmd.Parameters.Add(new SQLiteParameter("@d", date));
                    using (var r = cmd.ExecuteReader()) { r.Read(); billsCount=r.GetInt64(0); grossCents=r.GetInt64(1); discountCents=r.GetInt64(2); netCents=r.GetInt64(3); }
                }
                using (var cmd = conn.CreateCommand())
                {
                    cmd.CommandText = "SELECT COALESCE(SUM(total_cents),0) FROM credit_notes WHERE DATE(created_at)=@d";
                    cmd.Parameters.Add(new SQLiteParameter("@d", date));
                    returnsCents = Convert.ToInt64(cmd.ExecuteScalar());
                }

                var byMethod = new List<object>();
                using (var cmd = conn.CreateCommand())
                {
                    cmd.CommandText = @"SELECT bp.method, COALESCE(SUM(bp.amount_cents),0)
                                        FROM bill_payments bp JOIN bills b ON b.id=bp.bill_id
                                        WHERE DATE(b.paid_at)=@d AND b.status IN ('paid','dispensed')
                                        GROUP BY bp.method";
                    cmd.Parameters.Add(new SQLiteParameter("@d", date));
                    using (var r = cmd.ExecuteReader())
                        while (r.Read()) byMethod.Add(new { method=r.GetString(0), amount_cents=r.GetInt64(1) });
                }

                return new { date, bills_count=billsCount, gross_cents=grossCents,
                    discount_cents=discountCents, net_cents=netCents,
                    by_payment_method=byMethod, returns_cents=returnsCents };
            }
        }

        // ── GET /api/v1/reports/cashier-summary ──────────────────────────────
        public static object CashierSummary(RequestContext rc)
        {
            var info   = rc.Auth("cashier","owner");
            int shiftId = rc.QInt("shift_id");
            if (shiftId == 0) throw new HttpException(400, "shift_id required");

            using (var conn = Db.Open())
            {
                // non-owner can only see own shift
                if (info.Role == "cashier")
                {
                    using (var cmd = conn.CreateCommand())
                    {
                        cmd.CommandText = "SELECT opened_by FROM shifts WHERE id=@id";
                        cmd.Parameters.Add(new SQLiteParameter("@id", shiftId));
                        var v = cmd.ExecuteScalar();
                        if (v == null) throw new HttpException(404, "shift not found");
                        if (Convert.ToInt32(v) != info.UserId) throw new HttpException(403, "forbidden");
                    }
                }

                using (var cmd = conn.CreateCommand())
                {
                    cmd.CommandText = @"SELECT s.id, u.display_name,
                        COUNT(b.id), COALESCE(SUM(b.gross_cents),0), COALESCE(SUM(b.net_cents),0),
                        COALESCE(SUM(CASE WHEN bp.method='cash' THEN bp.amount_cents ELSE 0 END),0),
                        COALESCE(SUM(CASE WHEN bp.method='card' THEN bp.amount_cents ELSE 0 END),0),
                        COALESCE(s.variance_cents,0)
                    FROM shifts s
                    JOIN users u ON u.id=s.opened_by
                    LEFT JOIN bills b ON b.shift_id=s.id AND b.status IN ('paid','dispensed')
                    LEFT JOIN bill_payments bp ON bp.bill_id=b.id
                    WHERE s.id=@id GROUP BY s.id";
                    cmd.Parameters.Add(new SQLiteParameter("@id", shiftId));
                    using (var r = cmd.ExecuteReader())
                    {
                        if (!r.Read()) throw new HttpException(404, "shift not found");
                        return new { shift_id=r.GetInt32(0), cashier=r.GetString(1),
                            bills_count=r.GetInt32(2), gross_cents=r.GetInt64(3), net_cents=r.GetInt64(4),
                            cash_in_cents=r.GetInt64(5), card_in_cents=r.GetInt64(6), variance_cents=r.GetInt64(7) };
                    }
                }
            }
        }

        // ── GET /api/v1/reports/expiring-batches ────────────────────────────
        public static object ExpiringBatches(RequestContext rc)
        {
            rc.Auth("preparer","pharmacist","owner");
            int within = rc.QInt("within_days", 30);

            using (var conn = Db.Open())
            {
                var batches = new List<object>();
                using (var cmd = conn.CreateCommand())
                {
                    cmd.CommandText = @"SELECT b.item_id, i.name, b.batch_no, b.expiry_date, b.remaining_qty,
                                               CAST(julianday(b.expiry_date) - julianday('now') AS INTEGER) AS days
                                        FROM batches b JOIN items i ON i.id=b.item_id
                                        WHERE b.remaining_qty>0 AND b.expiry_date IS NOT NULL
                                          AND b.expiry_date >= date('now')
                                          AND b.expiry_date <= date('now',@w)
                                        ORDER BY b.expiry_date ASC";
                    cmd.Parameters.Add(new SQLiteParameter("@w", $"+{within} days"));
                    using (var r = cmd.ExecuteReader())
                        while (r.Read())
                            batches.Add(new { item_id=r.GetInt32(0), item_name=r.GetString(1),
                                batch_no=r.IsDBNull(2)?null:r.GetString(2), expiry_date=r.GetString(3),
                                remaining_qty=r.GetInt32(4), days_to_expiry=r.GetInt32(5) });
                }
                return new { batches };
            }
        }
    }
}
