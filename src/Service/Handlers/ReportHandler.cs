using System;
using System.Linq;

namespace Madara.Service.Handlers
{
    public static class ReportHandler
    {
        // ── GET /api/v1/reports/daily-summary ────────────────────────────────
        public static object DailySummary(RequestContext rc)
        {
            rc.Auth("owner");
            string date = rc.Q("date");
            if (date == "") date = Db.Today;
            if (!GrnHandler.IsDate(date)) throw new HttpException(400, "date must be yyyy-MM-dd");

            using (var conn = Db.Open())
            {
                var totals = conn.Rows(@"SELECT COUNT(*), COALESCE(SUM(gross_cents),0),
                                                COALESCE(SUM(gross_cents-net_cents),0), COALESCE(SUM(net_cents),0)
                                         FROM bills WHERE paid_at >= date(@d,'-1 day') AND paid_at < date(@d,'+2 day') AND date(paid_at,'localtime')=@d",
                    r => new { Count = r.Num(0), Gross = r.Num(1), Discount = r.Num(2), Net = r.Num(3) }, ("@d", date))[0];

                // cash is shown net of the change handed back
                var byMethod = conn.Rows(@"
                    SELECT p.method, SUM(p.amount_cents)
                         - CASE WHEN p.method='cash' THEN
                             COALESCE((SELECT SUM(change_cents) FROM bills WHERE paid_at >= date(@d,'-1 day') AND paid_at < date(@d,'+2 day')
                                       AND date(paid_at,'localtime')=@d),0) ELSE 0 END
                    FROM bill_payments p JOIN bills b ON b.id=p.bill_id
                    WHERE b.paid_at >= date(@d,'-1 day') AND b.paid_at < date(@d,'+2 day') AND date(b.paid_at,'localtime')=@d
                    GROUP BY p.method ORDER BY p.method",
                    r => new { method = r.Str(0), amount_cents = r.Num(1) }, ("@d", date));

                return new
                {
                    date,
                    bills_count = totals.Count,
                    gross_cents = totals.Gross,
                    discount_cents = totals.Discount,
                    net_cents = totals.Net,
                    by_payment_method = byMethod,
                    returns_cents = conn.Long("SELECT COALESCE(SUM(total_cents),0) FROM credit_notes WHERE date(issued_at,'localtime')=@d AND status<>'cancelled'", ("@d", date)),
                    backup_status = Backup.Current?.ReadStatus()
                };
            }
        }

        // ── GET /api/v1/reports/cashier-summary ──────────────────────────────
        public static object CashierSummary(RequestContext rc)
        {
            var info = rc.Auth("cashier", "owner");
            int shiftId = rc.QInt("shift_id");
            if (shiftId == 0) throw new HttpException(400, "shift_id required");

            using (var conn = Db.Open())
            {
                var shift = conn.Rows(@"SELECT s.opened_by, u.display_name, COALESCE(s.variance_cents,0)
                                        FROM shifts s JOIN users u ON u.id=s.opened_by WHERE s.id=@id",
                    r => new { OpenedBy = r.Int(0), Name = r.Str(1), Variance = r.Num(2) }, ("@id", shiftId)).FirstOrDefault()
                    ?? throw new HttpException(404, "shift not found");
                if (!info.HasRole("owner") && shift.OpenedBy != info.UserId) throw new HttpException(403, "forbidden");

                const string paid = "FROM bill_payments p JOIN bills b ON b.id=p.bill_id WHERE b.shift_id=@id AND p.method=";
                return new
                {
                    shift_id = shiftId,
                    cashier = shift.Name,
                    bills_count = conn.Long("SELECT COUNT(*) FROM bills WHERE shift_id=@id", ("@id", shiftId)),
                    gross_cents = conn.Long("SELECT COALESCE(SUM(gross_cents),0) FROM bills WHERE shift_id=@id", ("@id", shiftId)),
                    net_cents = conn.Long("SELECT COALESCE(SUM(net_cents),0) FROM bills WHERE shift_id=@id", ("@id", shiftId)),
                    cash_in_cents = conn.Long("SELECT COALESCE(SUM(p.amount_cents),0) " + paid + "'cash'", ("@id", shiftId))
                                  - conn.Long("SELECT COALESCE(SUM(change_cents),0) FROM bills WHERE shift_id=@id", ("@id", shiftId)),
                    card_in_cents = conn.Long("SELECT COALESCE(SUM(p.amount_cents),0) " + paid + "'card'", ("@id", shiftId)),
                    cards = ShiftHandler.CardTotals(conn, "bills b CROSS JOIN bill_payments p ON p.bill_id=b.id WHERE b.shift_id=@id", ("@id", shiftId)),
                    refunds_cents = conn.Long("SELECT COALESCE(SUM(amount_cents),0) FROM cash_movements WHERE shift_id=@id AND credit_note_id IS NOT NULL", ("@id", shiftId)),
                    supplier_bills_cents = ShiftHandler.SupplierBills(conn, shiftId),
                    variance_cents = shift.Variance
                };
            }
        }

        // ── GET /api/v1/reports/expiring-batches?within_days=|band= ──────────
        /// <summary>
        /// A band is one of the expiry_alert_bands figures and holds the batches after the band below it, so with
        /// 30,60,90 band 60 is 31 to 60 days. Without band or within_days the shop's expiry_alert_days applies.
        /// Expired batches still on the shelf are always listed (days below zero, in no band), and alone with
        /// band=expired. As on the dashboard they are those of active items only.
        /// </summary>
        public static object ExpiringBatches(RequestContext rc)
        {
            rc.Auth("preparer", "pharmacist", "owner");
            using (var conn = Db.Open())
            {
                var limits = Db.GetSetting(conn, "expiry_alert_bands").Split(',')
                    .Select(v => int.TryParse(v.Trim(), out int d) ? d : 0).Where(d => d > 0).Distinct().OrderBy(d => d).ToList();
                int BandOf(int days) => limits.FirstOrDefault(l => days <= l);        // 0 = beyond the last band

                bool expiredOnly = rc.Q("band") == "expired";
                int band = expiredOnly ? 0 : rc.QInt("band", 0);
                if (!expiredOnly && rc.Q("band") != "" && !limits.Contains(band)) throw new HttpException(400, "unknown band");
                int within = band > 0 ? band : rc.QInt("within_days", Db.GetIntSetting(conn, "expiry_alert_days", 30));

                var all = conn.Rows(@"
                    SELECT b.item_id, i.name, b.batch_no, b.expiry_date, b.remaining_qty,
                           CAST(julianday(b.expiry_date) - julianday(@today) AS INTEGER)
                    FROM batches b JOIN items i ON i.id=b.item_id
                    WHERE b.remaining_qty>0 AND (b.expiry_date < @today AND i.active=1
                          OR b.expiry_date >= @today AND b.expiry_date <= date(@today,@w))
                    ORDER BY b.expiry_date",
                    r => new
                    {
                        item_id = r.Int(0), item_name = r.Str(1), batch_no = r.Str(2), expiry_date = r.Str(3),
                        remaining_qty = r.Int(4), days_to_expiry = r.Int(5), band = r.Int(5) < 0 ? 0 : BandOf(r.Int(5))
                    }, ("@today", Db.Today), ("@w", $"+{Math.Max(within, limits.LastOrDefault())} days"));

                var expired = all.Where(b => b.days_to_expiry < 0).ToList();
                return new
                {
                    batches = expiredOnly ? expired : all.Where(b => b.days_to_expiry <= within && (band == 0 || b.band == band)).ToList(),
                    // items is the dashboard's "expired items on shelf"
                    expired = new { batches = expired.Count, items = expired.Select(b => b.item_id).Distinct().Count() },
                    bands = limits.Select((days, n) => new { days, from = n == 0 ? 0 : limits[n - 1] + 1, count = all.Count(b => b.band == days) }).ToList()
                };
            }
        }
    }
}
