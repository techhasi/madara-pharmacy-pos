using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Madara.Shared;

namespace Madara.Service.Handlers
{
    /// <summary>
    /// Purchase suggestions (OQ-112): the larger of the minimum level and the average daily sales, less returns, over reorder_sales_days
    /// times reorder_cover_days, capped at the maximum, less unexpired stock and what is already on order, in whole packs.
    /// </summary>
    public static class Reorder
    {
        // ── GET /api/v1/reorder-suggestions?supplier_id= ─────────────────────
        public static object Suggestions(RequestContext rc)
        {
            var info = rc.Auth();
            using (var conn = Db.Open())
            {
                bool cost = StockAccess.Allowed(conn, info.UserId, info.Role);
                if (!cost && !info.HasRole("preparer")) throw new HttpException(403, "forbidden");

                int days = Math.Max(1, Db.GetIntSetting(conn, "reorder_sales_days", 30));
                int cover = Math.Max(1, Db.GetIntSetting(conn, "reorder_cover_days", 14));
                string from = DateTime.Today.AddDays(1 - days).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                string since = DateTime.Today.AddYears(-1).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

                // the supplier and cost of the latest paid goods received of each item; later rows overwrite earlier ones
                var last = new Dictionary<int, (int Supplier, string Name, long Cost)>();
                foreach (var row in conn.Rows(@"SELECT l.item_id, g.supplier_id, s.name, l.unit_cost_cents
                                                FROM grn_lines l JOIN grns g ON g.id=l.grn_id JOIN suppliers s ON s.id=g.supplier_id
                                                WHERE g.status='confirmed' AND l.received_qty>0 AND s.active=1 AND g.invoice_date>=@since
                                                ORDER BY g.invoice_date, g.id, l.id",
                             r => new { Item = r.Int(0), Supplier = r.Int(1), Name = r.Str(2), Cost = r.Num(3) }, ("@since", since)))
                    last[row.Item] = (row.Supplier, row.Name, row.Cost);

                var rows = conn.Rows(@"
                    WITH moved AS (SELECT bl.item_id, bl.qty FROM bill_lines bl JOIN bills b ON b.id=bl.bill_id
                                   WHERE b.status<>'cancelled' AND b.paid_at >= date(@from,'-1 day') AND b.paid_at < date(@today,'+2 day')
                                     AND date(b.paid_at,'localtime') BETWEEN @from AND @today
                                   UNION ALL
                                   -- units brought back from sales made in these days are not sales (OQ-210)
                                   SELECT l.item_id, -l.qty FROM credit_notes c JOIN credit_note_lines l ON l.credit_note_id=c.id
                                          JOIN bills b ON b.id=c.original_bill_id
                                   WHERE c.status<>'cancelled' AND b.status<>'cancelled'
                                     AND b.paid_at >= date(@from,'-1 day') AND b.paid_at < date(@today,'+2 day')
                                     AND date(b.paid_at,'localtime') BETWEEN @from AND @today),
                         sold AS (SELECT item_id, MAX(SUM(qty), 0) AS q FROM moved GROUP BY item_id),
                         st AS (SELECT item_id, SUM(remaining_qty) AS q FROM batches WHERE expiry_date>=@today GROUP BY item_id),
                         po AS (SELECT l.item_id, SUM(MAX(l.qty-l.received_qty,0)) AS q FROM purchase_order_lines l
                                JOIN purchase_orders p ON p.id=l.po_id WHERE p.status IN ('draft','sent','part_received') GROUP BY l.item_id)
                    SELECT i.id, i.code, i.name, i.min_stock, i.max_stock,
                           CASE WHEN i.order_pack_size>1 THEN i.order_pack_size ELSE i.pack_size END,
                           COALESCE(sold.q,0), COALESCE(st.q,0), COALESCE(po.q,0)
                    FROM items i LEFT JOIN sold ON sold.item_id=i.id LEFT JOIN st ON st.item_id=i.id LEFT JOIN po ON po.item_id=i.id
                    WHERE i.active=1 AND (i.min_stock>0 OR sold.q>0) ORDER BY i.name, i.id",
                    r => new ReorderRow
                    {
                        ItemId = r.Int(0), Code = r.Str(1), Name = r.Str(2), MinStock = r.Int(3), MaxStock = r.Int(4),
                        PackSize = Math.Max(1, r.Int(5)), SoldQty = r.Num(6), OnHand = r.Num(7), OnOrder = r.Num(8)
                    }, ("@from", from), ("@today", Db.Today));

                int only = rc.QInt("supplier_id");
                var list = new ReorderList { SalesDays = days, CoverDays = cover };
                foreach (var x in rows)
                {
                    long target = Math.Max(x.MinStock, (x.SoldQty * cover + days - 1) / days);     // whole units, rounded up
                    if (x.MaxStock > 0) target = Math.Min(target, x.MaxStock);
                    x.NeedQty = target - x.OnHand - x.OnOrder;
                    if (x.NeedQty <= 0) continue;
                    x.Packs = (x.NeedQty + x.PackSize - 1) / x.PackSize;
                    x.OrderQty = x.Packs * x.PackSize;
                    if (last.TryGetValue(x.ItemId, out var bought))
                    {
                        x.SupplierId = bought.Supplier;
                        x.Supplier = bought.Name;
                        if (cost) { x.UnitCostCents = bought.Cost; x.AmountCents = bought.Cost * x.OrderQty; }
                    }
                    if (only == 0 || x.SupplierId == only) list.Items.Add(x);
                }
                return list;
            }
        }
    }
}
