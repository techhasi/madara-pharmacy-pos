using System;
using System.Collections.Generic;
using System.Data.SQLite;
using System.Globalization;
using System.Linq;
using Madara.Shared;

namespace Madara.Service.Handlers
{
    public static class DashboardHandler
    {
        private const int TopDays = 30, ListSize = 8;

        // ── GET /api/v1/reports/dashboard ────────────────────────────────────
        public static object Get(RequestContext rc)
        {
            rc.Auth("owner");
            using (var conn = Db.Open())
            {
                string today = Db.Today, soon = StockQueries.SoonDate(conn);
                var p = new (string, object)[] { ("@today", today), ("@soon", soon) };
                var d = new DashboardDto();

                // same figures as the daily report: every bill paid that day, returns shown separately
                var sales = conn.Rows(@"SELECT date(paid_at,'localtime'), COUNT(*), SUM(net_cents) FROM bills
                                        WHERE paid_at >= date(@from,'-1 day') AND date(paid_at,'localtime') >= @from GROUP BY 1",
                    r => new { Date = r.Str(0), Count = r.Int(1), Net = r.Num(2) }, ("@from", Day(-6))).ToDictionary(x => x.Date);
                for (int back = -6; back <= 0; back++)
                {
                    string day = Day(back);
                    d.Week.Add(new DaySales { Date = day, NetCents = sales.TryGetValue(day, out var s) ? s.Net : 0, Bills = s?.Count ?? 0 });
                }
                d.NetTodayCents = d.Week[6].NetCents;
                d.BillsToday = d.Week[6].Bills;
                d.NetYesterdayCents = d.Week[5].NetCents;
                d.ReturnsTodayCents = conn.Long("SELECT COALESCE(SUM(total_cents),0) FROM credit_notes WHERE date(issued_at,'localtime')=@d AND status<>'cancelled'", ("@d", today));

                // cash is shown net of the change handed back
                d.Methods = conn.Rows(@"
                    SELECT p.method, SUM(p.amount_cents)
                         - CASE WHEN p.method='cash' THEN
                             COALESCE((SELECT SUM(change_cents) FROM bills WHERE paid_at >= date(@d,'-1 day') AND paid_at < date(@d,'+2 day')
                                       AND date(paid_at,'localtime')=@d),0) ELSE 0 END
                    FROM bill_payments p JOIN bills b ON b.id=p.bill_id
                    WHERE b.paid_at >= date(@d,'-1 day') AND b.paid_at < date(@d,'+2 day') AND date(b.paid_at,'localtime')=@d GROUP BY p.method ORDER BY 2 DESC",
                    r => new NamedAmount { Name = r.Str(0), Value = r.Num(1) }, ("@d", today));

                d.TopItems = conn.Rows(@"
                    SELECT i.name, SUM(l.qty) FROM bill_lines l JOIN bills b ON b.id=l.bill_id JOIN items i ON i.id=l.item_id
                    WHERE b.status<>'cancelled' AND b.paid_at >= date(@from,'-1 day') AND date(b.paid_at,'localtime') >= @from
                    GROUP BY l.item_id ORDER BY 2 DESC, i.name LIMIT 5",
                    r => new NamedAmount { Name = r.Str(0), Value = r.Num(1) }, ("@from", Day(1 - TopDays)));

                Count(conn, d, p);
                NonMovingReport.Fill(conn, d);
                TargetHandler.Fill(conn, d);

                d.StockAlerts = conn.Rows(StockQueries.With + "SELECT i.name, COALESCE(st.onhand,0), i.min_stock" + StockQueries.From +
                    $"WHERE i.active=1 AND {StockQueries.Low} ORDER BY CAST(st.onhand AS REAL)/i.min_stock, i.name LIMIT {ListSize}",
                    r => new StockAlert { Name = r.Str(0), OnHand = r.Int(1), MinStock = r.Int(2) }, p);

                // expired first, then the soonest to expire
                d.Expiry = conn.Rows($@"
                    SELECT i.name, b.batch_no, b.expiry_date, b.remaining_qty FROM batches b JOIN items i ON i.id=b.item_id
                    WHERE i.active=1 AND b.remaining_qty>0 AND b.expiry_date <= @soon ORDER BY b.expiry_date, i.name LIMIT {ListSize}",
                    r => new ExpiryAlert { Name = r.Str(0), BatchNo = r.Str(1), ExpiryDate = r.Str(2), Qty = r.Int(3) }, ("@soon", soon));

                d.ToDispense = (int)conn.Long("SELECT COUNT(*) FROM bills b WHERE b.status='paid' AND NOT " + BillHandler.ReturnedInFull);
                d.OpenSlips = (int)conn.Long("SELECT COUNT(*) FROM slips WHERE status='open' AND held_name IS NULL AND expires_at > datetime('now')");
                d.BackupState = Backup.Current?.ReadStatus() is object status
                    ? Newtonsoft.Json.Linq.JObject.FromObject(status).Value<string>("state") : null;
                if (Backup.Current is Backup backups) d.BackupStale = Backup.IsStale(backups.ReadStatus(), backups.Clock());
                return d;
            }
        }

        private static void Count(SQLiteConnection conn, DashboardDto d, (string, object)[] p)
        {
            var c = conn.Rows(StockQueries.With +
                $"SELECT SUM({StockQueries.Low}), SUM({StockQueries.Out}), SUM({StockQueries.Expiring}), SUM({StockQueries.Expired})" +
                StockQueries.From + "WHERE i.active=1",
                r => new[] { r.Int(0), r.Int(1), r.Int(2), r.Int(3) }, p)[0];
            d.LowCount = c[0];
            d.OutCount = c[1];
            d.ExpiringCount = c[2];
            d.ExpiredCount = c[3];
        }

        private static string Day(int fromToday) => DateTime.Today.AddDays(fromToday).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
    }
}
