using System;
using System.Collections.Generic;
using System.Data;
using System.Data.SQLite;
using Madara.Shared;

namespace Madara.Service.Handlers
{
    public static class ItemHandler
    {
        static readonly HashSet<string> CostRoles = new HashSet<string> { "cashier", "pharmacist", "owner" };

        // ── GET /api/v1/items/search ─────────────────────────────────────────
        public static object Search(RequestContext rc)
        {
            var info       = rc.Auth("assistant","preparer","cashier","pharmacist","owner");
            string q       = rc.Q("q");
            int    limit   = Math.Min(rc.QInt("limit", 25), 200);
            int    offset  = rc.QInt("offset", 0);
            bool   inclCost = rc.QBool("include_cost") && CostRoles.Contains(info.Role);

            if (string.IsNullOrWhiteSpace(q)) throw new HttpException(400, "q required");

            using (var conn = Db.Open())
            {
                return SearchItems(conn, q, limit, offset, inclCost);
            }
        }

        internal static ItemSearchResponse SearchItems(SQLiteConnection conn, string q, int limit, int offset, bool inclCost)
        {
            string like = "%" + q.Replace("%", "\\%").Replace("_", "\\_") + "%";
            string sql = @"
                SELECT i.id, i.code, i.name, i.generic_name, i.manufacturer,
                       i.rack_location, i.pack_size, i.unit_name, i.is_schedule3,
                       ip.selling_price_cents, ip.wholesale_price_cents,
                       COALESCE((SELECT SUM(b.remaining_qty) FROM batches b
                                  WHERE b.item_id=i.id AND b.remaining_qty>0
                                    AND (b.expiry_date IS NULL OR b.expiry_date >= date('now'))),0) AS on_hand,
                       (SELECT MIN(b2.expiry_date) FROM batches b2
                         WHERE b2.item_id=i.id AND b2.remaining_qty>0
                           AND b2.expiry_date IS NOT NULL) AS nearest_expiry,
                       ip.cost_cents
                FROM items i
                LEFT JOIN item_prices ip ON ip.item_id=i.id AND ip.id=(
                    SELECT MAX(id) FROM item_prices WHERE item_id=i.id)
                WHERE i.active=1
                  AND (i.code=@q OR EXISTS(SELECT 1 FROM item_barcodes ib WHERE ib.item_id=i.id AND ib.barcode=@q)
                       OR i.name LIKE @like ESCAPE '\' OR i.generic_name LIKE @like ESCAPE '\')
                ORDER BY i.name
                LIMIT @lim OFFSET @off";

            var items = new List<ItemDto>();
            using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText = sql;
                cmd.Parameters.Add(new SQLiteParameter("@q",    q));
                cmd.Parameters.Add(new SQLiteParameter("@like", like));
                cmd.Parameters.Add(new SQLiteParameter("@lim",  limit));
                cmd.Parameters.Add(new SQLiteParameter("@off",  offset));
                using (var r = cmd.ExecuteReader())
                {
                    while (r.Read())
                    {
                        var dto = new ItemDto
                        {
                            Id               = r.GetInt32(0),
                            Code             = r.IsDBNull(1) ? null : r.GetString(1),
                            Name             = r.IsDBNull(2) ? null : r.GetString(2),
                            GenericName      = r.IsDBNull(3) ? null : r.GetString(3),
                            Manufacturer     = r.IsDBNull(4) ? null : r.GetString(4),
                            RackLocation     = r.IsDBNull(5) ? null : r.GetString(5),
                            PackSize         = r.IsDBNull(6) ? 1    : r.GetInt32(6),
                            UnitName         = r.IsDBNull(7) ? null : r.GetString(7),
                            IsSchedule3      = !r.IsDBNull(8) && r.GetBoolean(8),
                            SellingPriceCents    = r.IsDBNull(9)  ? 0 : r.GetInt64(9),
                            WholesalePriceCents  = r.IsDBNull(10) ? 0 : r.GetInt64(10),
                            OnHandQty        = r.GetInt32(11),
                            NearestExpiry    = r.IsDBNull(12) ? null : r.GetString(12),
                        };
                        if (inclCost) dto.CostCents = r.IsDBNull(13) ? (long?)null : r.GetInt64(13);
                        items.Add(dto);
                    }
                }
            }

            // total count
            int total;
            using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText = @"SELECT COUNT(*) FROM items i
                    WHERE i.active=1
                      AND (i.code=@q OR EXISTS(SELECT 1 FROM item_barcodes ib WHERE ib.item_id=i.id AND ib.barcode=@q)
                           OR i.name LIKE @like ESCAPE '\' OR i.generic_name LIKE @like ESCAPE '\')";
                cmd.Parameters.Add(new SQLiteParameter("@q",    q));
                cmd.Parameters.Add(new SQLiteParameter("@like", like));
                total = Convert.ToInt32(cmd.ExecuteScalar());
            }

            return new ItemSearchResponse { Total = total, Items = items };
        }

        // ── GET /api/v1/items/{id} ───────────────────────────────────────────
        public static object GetItem(RequestContext rc)
        {
            var info  = rc.Auth("assistant","preparer","cashier","pharmacist","owner");
            int id    = rc.RouteId();
            bool cost = CostRoles.Contains(info.Role);

            using (var conn = Db.Open())
            {
                using (var cmd = conn.CreateCommand())
                {
                    cmd.CommandText = @"
                        SELECT i.id, i.code, i.name, i.generic_name, i.manufacturer,
                               i.rack_location, i.pack_size, i.unit_name, i.is_schedule3,
                               ip.selling_price_cents, ip.wholesale_price_cents,
                               COALESCE((SELECT SUM(b.remaining_qty) FROM batches b
                                          WHERE b.item_id=i.id AND b.remaining_qty>0
                                            AND (b.expiry_date IS NULL OR b.expiry_date >= date('now'))),0),
                               (SELECT MIN(b2.expiry_date) FROM batches b2
                                 WHERE b2.item_id=i.id AND b2.remaining_qty>0 AND b2.expiry_date IS NOT NULL),
                               ip.cost_cents
                        FROM items i
                        LEFT JOIN item_prices ip ON ip.item_id=i.id AND ip.id=(SELECT MAX(id) FROM item_prices WHERE item_id=i.id)
                        WHERE i.id=@id";
                    cmd.Parameters.Add(new SQLiteParameter("@id", id));
                    using (var r = cmd.ExecuteReader())
                    {
                        if (!r.Read()) throw new HttpException(404, "item not found");
                        var dto = new ItemDto
                        {
                            Id = r.GetInt32(0), Code = r.IsDBNull(1)?null:r.GetString(1),
                            Name = r.IsDBNull(2)?null:r.GetString(2), GenericName = r.IsDBNull(3)?null:r.GetString(3),
                            Manufacturer = r.IsDBNull(4)?null:r.GetString(4), RackLocation = r.IsDBNull(5)?null:r.GetString(5),
                            PackSize = r.IsDBNull(6)?1:r.GetInt32(6), UnitName = r.IsDBNull(7)?null:r.GetString(7),
                            IsSchedule3 = !r.IsDBNull(8)&&r.GetBoolean(8),
                            SellingPriceCents = r.IsDBNull(9)?0:r.GetInt64(9),
                            WholesalePriceCents = r.IsDBNull(10)?0:r.GetInt64(10),
                            OnHandQty = r.GetInt32(11), NearestExpiry = r.IsDBNull(12)?null:r.GetString(12),
                        };
                        if (cost) dto.CostCents = r.IsDBNull(13)?(long?)null:r.GetInt64(13);
                        return dto;
                    }
                }
            }
        }

        // ── GET /api/v1/items/{id}/batches ───────────────────────────────────
        public static object GetBatches(RequestContext rc)
        {
            var info       = rc.Auth("assistant","preparer","cashier","pharmacist","owner");
            int id         = rc.RouteId();
            bool inclExp   = rc.QBool("include_expired");
            bool showCost  = CostRoles.Contains(info.Role);

            using (var conn = Db.Open())
            {
                var batches = new List<BatchDto>();
                using (var cmd = conn.CreateCommand())
                {
                    cmd.CommandText = @"
                        SELECT b.id, b.batch_no, b.expiry_date, b.remaining_qty,
                               b.remaining_qty - COALESCE(
                                   (SELECT SUM(sr.qty) FROM stock_reservations sr
                                     WHERE sr.batch_id=b.id AND sr.released_at IS NULL),0) AS avail,
                               b.unit_cost_cents
                        FROM batches b
                        WHERE b.item_id=@id AND b.remaining_qty>0
                          " + (inclExp ? "" : "AND (b.expiry_date IS NULL OR b.expiry_date >= date('now'))") + @"
                        ORDER BY b.expiry_date ASC";
                    cmd.Parameters.Add(new SQLiteParameter("@id", id));
                    using (var r = cmd.ExecuteReader())
                    {
                        while (r.Read())
                        {
                            var dto = new BatchDto
                            {
                                Id           = r.GetInt32(0),
                                BatchNo      = r.IsDBNull(1) ? null : r.GetString(1),
                                ExpiryDate   = r.IsDBNull(2) ? null : r.GetString(2),
                                RemainingQty = r.GetInt32(3),
                                AvailableQty = r.GetInt32(4),
                            };
                            if (showCost) dto.CostCents = r.IsDBNull(5) ? (long?)null : r.GetInt64(5);
                            batches.Add(dto);
                        }
                    }
                }
                return new { batches };
            }
        }
    }
}
