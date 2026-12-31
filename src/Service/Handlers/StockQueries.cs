using System;
using System.Data.SQLite;

namespace Madara.Service.Handlers
{
    /// <summary>
    /// One definition of the stock states, shared by the items list and the dashboard (OQ-30).
    /// Out of stock: no unexpired units. Low: the item has a minimum level and unexpired units are at or below it.
    /// Expiring: unexpired units within expiry_alert_days. Expired: expired units still on the shelf.
    /// </summary>
    internal static class StockQueries
    {
        // grouped once, so counting 9,000 items does not run a subquery per item
        public const string With = @"
            WITH st AS (SELECT item_id,
                               SUM(CASE WHEN expiry_date >= @today THEN remaining_qty ELSE 0 END) AS onhand,
                               SUM(CASE WHEN expiry_date <  @today THEN remaining_qty ELSE 0 END) AS expired,
                               SUM(damaged_qty) AS damaged,
                               SUM(CASE WHEN expiry_date >= @today THEN MIN(free_qty, remaining_qty) ELSE 0 END) AS free,
                               SUM(CASE WHEN expiry_date >= @today AND expiry_date <= @soon THEN remaining_qty ELSE 0 END) AS expiring,
                               MIN(CASE WHEN remaining_qty > 0 THEN expiry_date END) AS nearest
                        FROM batches GROUP BY item_id),
                 rs AS (SELECT b.item_id, SUM(sr.qty) AS reserved
                        FROM stock_reservations sr JOIN batches b ON b.id=sr.batch_id
                        WHERE sr.released_at IS NULL AND b.expiry_date >= @today GROUP BY b.item_id) ";

        public const string From = " FROM items i LEFT JOIN st ON st.item_id=i.id LEFT JOIN rs ON rs.item_id=i.id ";

        public const string Out = "COALESCE(st.onhand,0) = 0";
        public const string Low = "(i.min_stock > 0 AND COALESCE(st.onhand,0) > 0 AND st.onhand <= i.min_stock)";
        public const string Expiring = "COALESCE(st.expiring,0) > 0";
        public const string Expired = "COALESCE(st.expired,0) > 0";

        public static string SoonDate(SQLiteConnection conn)
            => DateTime.Today.AddDays(Db.GetIntSetting(conn, "expiry_alert_days", 30)).ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
    }
}
