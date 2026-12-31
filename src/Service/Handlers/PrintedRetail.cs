using System.Data.SQLite;
using System.Linq;
using Madara.Shared;

namespace Madara.Service.Handlers
{
    /// <summary>The printed retail price of the goods being sold, for the savings on a bill.</summary>
    internal static class PrintedRetail
    {
        /// <summary>
        /// Of one unit, worked out as the off printed retail report does, from the latest confirmed delivery of this batch
        /// that recorded it. Null when none did. <paramref name="at"/> keeps a reprint from taking a delivery confirmed later.
        /// </summary>
        public static long? Unit(SQLiteConnection conn, int batch, string at)
            => conn.Rows(@"SELECT l.retail_price_cents, COALESCE(l.pack_size, i.pack_size), l.retail_per_unit
                           FROM batches b JOIN items i ON i.id=b.item_id
                           JOIN grn_lines l ON l.item_id=b.item_id AND l.batch_no=b.batch_no AND l.expiry_date=b.expiry_date
                           JOIN grns g ON g.id=l.grn_id
                           WHERE b.id=@b AND g.status='confirmed' AND l.retail_price_cents > 0
                             AND (@at IS NULL OR datetime(COALESCE((SELECT a.logged_at FROM audit_log a WHERE a.action='grn_confirm'
                                                 AND a.entity_type='grn' AND a.entity_id=g.id), g.received_at)) <= datetime(@at))
                           ORDER BY l.id DESC LIMIT 1",
                r => (long?)GrnMath.RetailUnit(r.Num(0), r.Int(1), r.Int(2) == 1), ("@b", batch), ("@at", at)).FirstOrDefault();
    }
}
