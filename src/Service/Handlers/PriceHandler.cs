using System;
using System.Collections.Generic;
using System.Data.SQLite;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Madara.Shared;

namespace Madara.Service.Handlers
{
    /// <summary>Bulk price update (OQ-110) and the comparison of supplier costs (OQ-111). Owner and chosen staff.</summary>
    public static class PriceHandler
    {
        private static TokenInfo Chosen(RequestContext rc)
        {
            var info = rc.Auth();
            using (var conn = Db.Open()) StockAccess.Demand(conn, info);
            return info;
        }

        // ── GET /api/v1/prices/bulk-filters ──────────────────────────────────
        public static object Filters(RequestContext rc)
        {
            Chosen(rc);
            using (var conn = Db.Open())
                return new BulkFilters
                {
                    Suppliers = conn.Rows("SELECT id,name FROM suppliers WHERE active=1 ORDER BY name",
                        r => new NamedId { Id = r.Int(0), Name = r.Str(1) }),
                    Categories = conn.Rows("SELECT id,name FROM item_categories ORDER BY name",
                        r => new NamedId { Id = r.Int(0), Name = r.Str(1) }),
                    Manufacturers = conn.Rows(@"SELECT DISTINCT TRIM(manufacturer) FROM items
                                                WHERE active=1 AND TRIM(COALESCE(manufacturer,''))<>'' ORDER BY 1 COLLATE NOCASE",
                        r => r.Str(0))
                };
        }

        private static BulkPriceRequest Read(RequestContext rc)
        {
            var req = rc.Required<BulkPriceRequest>();
            bool chosen = req.SupplierId > 0 || req.CategoryId > 0 || !string.IsNullOrWhiteSpace(req.Manufacturer) || !string.IsNullOrWhiteSpace(req.Q);
            if (!chosen && !req.All) throw new HttpException(400, "choose which items, or all items");
            if (req.Mode != "percent" && req.Mode != "margin") throw new HttpException(400, "mode must be percent or margin");
            bool Bad(int bps) => bps <= -10000 || bps > 100000 || (req.Mode == "margin" && bps < 0);
            if (Bad(req.SellingBps) || (req.WholesaleBps != null && Bad(req.WholesaleBps.Value)))
                throw new HttpException(400, "the percentage is out of range");
            if (req.RoundToCents != 0 && req.RoundToCents != 100 && req.RoundToCents != 500 && req.RoundToCents != 1000)
                throw new HttpException(400, "round up to 100, 500 or 1000 cents, or 0");
            return req;
        }

        private static long NewPrice(long from, int bps, int roundTo)
        {
            long price = (long)Math.Round(from * (decimal)(10000 + bps) / 10000m, 0, MidpointRounding.AwayFromZero);
            return roundTo > 0 ? (price + roundTo - 1) / roundTo * roundTo : price;
        }

        /// <summary>Old and new price of every matching item that would change.</summary>
        private static BulkPricePreview Work(SQLiteConnection conn, BulkPriceRequest req)
        {
            string q = req.Q?.Trim() ?? "";
            var items = conn.Rows(@"
                SELECT i.id, i.code, i.name, i.pack_size, p.cost_cents, p.selling_price_cents, p.wholesale_price_cents,
                       g.retail_price_cents, g.retail_per_unit, COALESCE(g.pack_size, i.pack_size)
                FROM items i
                JOIN item_prices p ON p.id=(SELECT MAX(id) FROM item_prices WHERE item_id=i.id)
                LEFT JOIN grn_lines g ON g.id=(SELECT MAX(l.id) FROM grn_lines l JOIN grns n ON n.id=l.grn_id
                                                WHERE l.item_id=i.id AND n.status='confirmed' AND l.retail_price_cents IS NOT NULL)
                WHERE i.active=1 AND p.selling_price_cents>0
                  AND (@s=0 OR EXISTS(SELECT 1 FROM grn_lines l JOIN grns n ON n.id=l.grn_id
                                       WHERE l.item_id=i.id AND n.supplier_id=@s AND n.status='confirmed')
                            OR EXISTS(SELECT 1 FROM supplier_items si WHERE si.item_id=i.id AND si.supplier_id=@s))
                  AND (@m='' OR TRIM(i.manufacturer)=@m COLLATE NOCASE)
                  AND (@c=0 OR EXISTS(SELECT 1 FROM item_category_map cm WHERE cm.item_id=i.id AND cm.category_id=@c))
                  AND (@q='' OR i.code=@q COLLATE NOCASE OR i.name LIKE @like ESCAPE '\' OR i.generic_name LIKE @like ESCAPE '\')
                ORDER BY i.name, i.id",
                r => new BulkPriceRow
                {
                    ItemId = r.Int(0), Code = r.Str(1), Name = r.Str(2), CostCents = r.Num(4), OldSellingCents = r.Num(5),
                    OldWholesaleCents = r.Num(6),
                    RetailCents = r.IsDBNull(7) ? (long?)null : GrnMath.RetailUnit(r.Num(7), r.Int(9), r.Int(8) == 1)
                },
                ("@s", req.SupplierId ?? 0), ("@m", req.Manufacturer?.Trim() ?? ""), ("@c", req.CategoryId ?? 0),
                ("@q", q), ("@like", ItemHandler.Like(q)));

            var result = new BulkPricePreview();
            foreach (var x in items)
            {
                bool margin = req.Mode == "margin";
                if (margin && x.CostCents <= 0) { result.Skipped++; continue; }
                x.NewSellingCents = NewPrice(margin ? x.CostCents : x.OldSellingCents, req.SellingBps, req.RoundToCents);
                // a wholesale price of nothing is none: a percentage of it stays nothing
                x.NewWholesaleCents = req.WholesaleBps == null || (!margin && x.OldWholesaleCents == 0) ? x.OldWholesaleCents
                    : NewPrice(margin ? x.CostCents : x.OldWholesaleCents, req.WholesaleBps.Value, req.RoundToCents);
                if (x.NewSellingCents <= 0 || x.NewSellingCents > 1_000_000_000 || x.NewWholesaleCents > 1_000_000_000) { result.Skipped++; continue; }
                if (x.NewSellingCents == x.OldSellingCents && x.NewWholesaleCents == x.OldWholesaleCents) continue;
                x.BelowCost = x.NewSellingCents < x.CostCents || (x.NewWholesaleCents > 0 && x.NewWholesaleCents < x.CostCents);
                x.OffRetail = x.RetailCents != null && x.RetailCents != x.NewSellingCents;
                result.Rows.Add(x);
            }
            result.Token = Token(result.Rows);
            return result;
        }

        private static string Token(List<BulkPriceRow> rows)
        {
            var text = string.Join(";", rows.Select(r => string.Format(CultureInfo.InvariantCulture, "{0}:{1}:{2}:{3}:{4}:{5}:{6}",
                r.ItemId, r.OldSellingCents, r.NewSellingCents, r.OldWholesaleCents, r.NewWholesaleCents, r.CostCents, r.RetailCents)));
            using (var sha = SHA256.Create()) return Convert.ToBase64String(sha.ComputeHash(Encoding.UTF8.GetBytes(text)));
        }

        // ── POST /api/v1/prices/bulk-preview ─────────────────────────────────
        public static object Preview(RequestContext rc)
        {
            Chosen(rc);
            var req = Read(rc);
            using (var conn = Db.Open()) return Work(conn, req);
        }

        // ── POST /api/v1/prices/bulk-apply ───────────────────────────────────
        public static object Apply(RequestContext rc)
        {
            var info = Chosen(rc);
            var req = Read(rc);
            if (string.IsNullOrEmpty(req.Token)) throw new HttpException(400, "preview the prices first");
            using (var conn = Db.Open())
            {
                int changed = 0;
                Db.WithImmediate(conn, () =>
                {
                    var work = Work(conn, req);
                    if (work.Token != req.Token)
                        throw new HttpException(409, "prices or items have changed since the preview; preview again", "preview_stale");
                    changed = work.Rows.Count;
                    if (changed == 0) return;
                    foreach (var x in work.Rows)
                        conn.Exec(@"INSERT INTO item_prices(item_id,cost_cents,selling_price_cents,wholesale_price_cents,margin_pct,
                                                            allowed_discount_pct,created_by,change_reason)
                                    SELECT item_id,cost_cents,@s,@w,margin_pct,allowed_discount_pct,@u,'bulk' FROM item_prices
                                    WHERE item_id=@i ORDER BY id DESC LIMIT 1",
                            ("@i", x.ItemId), ("@s", x.NewSellingCents), ("@w", x.NewWholesaleCents), ("@u", info.UserId));
                    Audit.Write(conn, info.UserId, "price_bulk", "item_price",
                        before: work.Rows.Select(x => new { item_id = x.ItemId, selling = x.OldSellingCents, wholesale = x.OldWholesaleCents }),
                        after: new
                        {
                            req.Mode, req.SellingBps, req.WholesaleBps, req.RoundToCents, req.SupplierId, req.Manufacturer, req.CategoryId, req.Q, req.All,
                            items = work.Rows.Select(x => new { item_id = x.ItemId, selling = x.NewSellingCents, wholesale = x.NewWholesaleCents })
                        });
                });
                return new BulkPriceResult { Changed = changed };
            }
        }

        // ── GET /api/v1/reports/price-comparison?q= ──────────────────────────
        private const int MaxItems = 200;

        /// <summary>The last unit cost from each supplier in the past 12 months. Cost is for the owner and chosen staff.</summary>
        public static object Comparison(RequestContext rc)
        {
            Chosen(rc);
            string q = rc.Q("q").Trim();
            string since = DateTime.Today.AddYears(-1).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            using (var conn = Db.Open())
            {
                // in date order, so the last row kept for an item and supplier is the latest
                var last = new Dictionary<(int, int), PriceComparisonRow>();
                foreach (var row in conn.Rows(@"
                    SELECT l.item_id, i.code, i.name, g.supplier_id, s.name, l.unit_cost_cents, g.invoice_date,
                           COALESCE((SELECT selling_price_cents FROM item_prices WHERE item_id=i.id ORDER BY id DESC LIMIT 1),0)
                    FROM grn_lines l JOIN grns g ON g.id=l.grn_id JOIN items i ON i.id=l.item_id JOIN suppliers s ON s.id=g.supplier_id
                    WHERE g.status='confirmed' AND l.received_qty>0 AND g.invoice_date>=@since AND i.active=1
                      AND (@q='' OR i.code=@q COLLATE NOCASE OR i.name LIKE @like ESCAPE '\' OR i.generic_name LIKE @like ESCAPE '\')
                    ORDER BY g.invoice_date, g.id, l.id",
                    r => new
                    {
                        Supplier = r.Int(3),
                        Row = new PriceComparisonRow
                        {
                            ItemId = r.Int(0), Code = r.Str(1), Name = r.Str(2), Supplier = r.Str(4), CostCents = r.Num(5),
                            Date = r.Str(6), SellingCents = r.Num(7)
                        }
                    }, ("@since", since), ("@q", q), ("@like", ItemHandler.Like(q))))
                    last[(row.Row.ItemId, row.Supplier)] = row.Row;

                var items = last.Values.GroupBy(r => r.ItemId).OrderBy(g => g.First().Name, StringComparer.OrdinalIgnoreCase).ThenBy(g => g.Key).ToList();
                var result = new PriceComparison { TotalItems = items.Count };
                foreach (var item in items.Take(MaxItems))
                {
                    long cheapest = item.Min(r => r.CostCents);
                    foreach (var r in item.OrderBy(r => r.CostCents).ThenBy(r => r.Supplier))
                    {
                        r.Cheapest = r.CostCents == cheapest;
                        r.MarginBps = r.SellingCents == 0 ? 0
                            : (long)Math.Round((r.SellingCents - r.CostCents) * 10000m / r.SellingCents, 0, MidpointRounding.AwayFromZero);
                        result.Rows.Add(r);
                    }
                }
                return result;
            }
        }
    }
}
