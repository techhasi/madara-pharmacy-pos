using System;
using System.Collections.Generic;
using System.Data;
using System.Data.SQLite;
using System.Linq;
using Madara.Shared;

namespace Madara.Service.Handlers
{
    public static class ItemHandler
    {
        private const long MaxUnitCents = 1_000_000_000;
        private static readonly string[] AnyRole = { "assistant", "preparer", "cashier", "pharmacist", "owner" };

        // Cost prices are for the owner and the chosen staff only (the brief, B-32).
        private static bool SeesCost(SQLiteConnection conn, TokenInfo user) => StockAccess.Allowed(conn, user.UserId, user.Role);

        private const string Select = @"
            SELECT i.id, i.code, i.name, i.generic_name, i.manufacturer, i.rack_location, i.pack_size, i.unit_name,
                   i.is_schedule3, ip.selling_price_cents, ip.wholesale_price_cents,
                   COALESCE((SELECT SUM(b.remaining_qty) FROM batches b WHERE b.item_id=i.id AND b.expiry_date >= @today),0),
                   (SELECT MIN(b.expiry_date) FROM batches b WHERE b.item_id=i.id AND b.remaining_qty>0),
                   ip.cost_cents,
                   COALESCE((SELECT SUM(b.remaining_qty) FROM batches b WHERE b.item_id=i.id AND b.expiry_date >= @today),0)
                 - COALESCE((SELECT SUM(sr.qty) FROM stock_reservations sr JOIN batches b ON b.id=sr.batch_id
                              WHERE b.item_id=i.id AND sr.released_at IS NULL AND b.expiry_date >= @today),0),
                   i.mrp_per_unit
            FROM items i
            LEFT JOIN item_prices ip ON ip.id=(SELECT MAX(id) FROM item_prices WHERE item_id=i.id) ";

        /// <summary>What a search box matches, also in the medicine sales report. @like comes from <see cref="Like"/>.</summary>
        internal const string TextMatch = @" (i.code=@q COLLATE NOCASE
              OR EXISTS(SELECT 1 FROM item_barcodes ib WHERE ib.item_id=i.id AND ib.barcode=@q)
              OR i.name LIKE @like ESCAPE '\' OR i.generic_name LIKE @like ESCAPE '\') ";

        private const string Match = " i.active=1 AND " + TextMatch;

        internal static string Like(string q) => "%" + q.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_") + "%";

        private static ItemDto Map(IDataRecord r, bool cost) => new ItemDto
        {
            Id = r.Int(0), Code = r.Str(1), Name = r.Str(2), GenericName = r.Str(3), Manufacturer = r.Str(4),
            RackLocation = r.Str(5), PackSize = r.Int(6), UnitName = r.Str(7), IsSchedule3 = r.Int(8) == 1,
            SellingPriceCents = r.Num(9), WholesalePriceCents = r.Num(10), OnHandQty = r.Int(11),
            NearestExpiry = r.Str(12), CostCents = cost && !r.IsDBNull(13) ? r.Num(13) : (long?)null,
            AvailableQty = Math.Max(0, r.Int(14)), MrpPerUnit = r.Int(15) == 1
        };

        // ── GET /api/v1/items/search ─────────────────────────────────────────
        public static object Search(RequestContext rc)
        {
            var info = rc.Auth(AnyRole);
            string q = rc.Q("q").Trim();
            if (q.Length == 0) throw new HttpException(400, "q required");
            int limit = Math.Max(1, Math.Min(rc.QInt("limit", 25), 200));
            int offset = Math.Max(0, rc.QInt("offset", 0));
            string like = Like(q);

            using (var conn = Db.Open())
            {
                bool cost = rc.QBool("include_cost") && SeesCost(conn, info);
                var items = conn.Rows(Select + " WHERE " + Match + @" ORDER BY i.code=@q COLLATE NOCASE DESC,
                        EXISTS(SELECT 1 FROM item_barcodes ib WHERE ib.item_id=i.id AND ib.barcode=@q) DESC, i.name LIMIT @lim OFFSET @off",
                    r => Map(r, cost), ("@today", Db.Today), ("@q", q), ("@like", like), ("@lim", limit), ("@off", offset));
                int total = (int)conn.Long("SELECT COUNT(*) FROM items i WHERE " + Match, ("@q", q), ("@like", like));
                string barcodeHit = conn.Text(@"SELECT i.id FROM items i JOIN item_barcodes ib ON ib.item_id=i.id
                                                WHERE ib.barcode=@q AND i.active=1", ("@q", q));
                return new ItemSearchResponse { Total = total, Items = items, BarcodeItemId = barcodeHit == null ? (int?)null : int.Parse(barcodeHit) };
            }
        }

        // ── GET /api/v1/items?filter=&q=&limit=&offset= ──────────────────────
        public static object List(RequestContext rc)
        {
            var info = rc.Auth();
            string q = rc.Q("q").Trim(), filter = rc.Q("filter");
            string where = filter == "" || filter == "all" ? "1=1"
                         : filter == "low" ? StockQueries.Low : filter == "out" ? StockQueries.Out
                         : filter == "expiring" ? StockQueries.Expiring : filter == "expired" ? StockQueries.Expired
                         : filter == "inactive" ? "1=1"
                         : throw new HttpException(400, "unknown filter");
            int limit = Math.Max(1, Math.Min(rc.QInt("limit", 50), 200));
            int offset = Math.Max(0, rc.QInt("offset", 0));
            string active = q.Length == 0 ? "i.active=1" : Match;
            string inactive = q.Length == 0 ? "i.active=0" : "i.active=0 AND " + TextMatch;
            string search = filter == "inactive" ? inactive : active;
            string like = Like(q);

            using (var conn = Db.Open())
            {
                bool cost = SeesCost(conn, info);
                if (!cost && !info.HasRole("preparer", "pharmacist")) throw new HttpException(403, "forbidden");
                var p = new (string, object)[]
                {
                    ("@today", Db.Today), ("@soon", StockQueries.SoonDate(conn)), ("@q", q), ("@like", like), ("@lim", limit), ("@off", offset)
                };
                // counts for every filter button, under the same search text
                var counts = conn.Rows(StockQueries.With +
                    $@"SELECT COUNT(*), SUM({StockQueries.Low}), SUM({StockQueries.Out}), SUM({StockQueries.Expiring}), SUM({StockQueries.Expired})"
                    + StockQueries.From + "WHERE " + active,
                    r => new ItemCounts { All = r.Int(0), Low = r.Int(1), Out = r.Int(2), Expiring = r.Int(3), Expired = r.Int(4) }, p)[0];

                counts.Inactive = (int)conn.Long("SELECT COUNT(*) FROM items i WHERE " + inactive, p);

                var items = conn.Rows(StockQueries.With + @"
                    SELECT i.id, i.code, i.name, i.generic_name, i.rack_location, i.unit_name, i.min_stock,
                           ip.selling_price_cents, ip.cost_cents, COALESCE(st.onhand,0),
                           COALESCE(st.onhand,0) - COALESCE(rs.reserved,0), st.nearest, COALESCE(st.expired,0), COALESCE(st.expiring,0),
                           COALESCE(st.damaged,0), COALESCE(st.free,0)"
                    + StockQueries.From + "LEFT JOIN item_prices ip ON ip.id=(SELECT MAX(id) FROM item_prices WHERE item_id=i.id) "
                    + $"WHERE {search} AND {where} ORDER BY i.name, i.id LIMIT @lim OFFSET @off",
                    r => new ItemRow
                    {
                        Id = r.Int(0), Code = r.Str(1), Name = r.Str(2), GenericName = r.Str(3), RackLocation = r.Str(4),
                        UnitName = r.Str(5), MinStock = r.Int(6), SellingPriceCents = r.Num(7),
                        CostCents = cost && !r.IsDBNull(8) ? r.Num(8) : (long?)null, OnHandQty = r.Int(9),
                        AvailableQty = Math.Max(0, r.Int(10)), NearestExpiry = r.Str(11), ExpiredQty = r.Int(12), ExpiringQty = r.Int(13),
                        DamagedQty = r.Int(14), FreeQty = r.Int(15)
                    }, p);

                int total = filter == "low" ? counts.Low : filter == "out" ? counts.Out
                          : filter == "expiring" ? counts.Expiring : filter == "expired" ? counts.Expired
                          : filter == "inactive" ? counts.Inactive : counts.All;
                return new ItemListResponse { Total = total, Counts = counts, Items = items };
            }
        }

        // ── GET /api/v1/items/{id} ───────────────────────────────────────────
        public static object GetItem(RequestContext rc)
        {
            var info = rc.Auth(AnyRole);
            int id = rc.RouteId();
            using (var conn = Db.Open())
            {
                bool cost = SeesCost(conn, info);
                return conn.Rows(Select + " WHERE i.id=@id", r => Map(r, cost), ("@today", Db.Today), ("@id", id))
                           .FirstOrDefault() ?? throw new HttpException(404, "item not found");
            }
        }

        // ── GET /api/v1/items/{id}/batches ───────────────────────────────────
        public static object GetBatches(RequestContext rc)
        {
            var info = rc.Auth(AnyRole);
            int id = rc.RouteId();
            using (var conn = Db.Open())
            {
                bool cost = SeesCost(conn, info);
                if (conn.Scalar("SELECT id FROM items WHERE id=@id", ("@id", id)) == null)
                    throw new HttpException(404, "item not found");
                var batches = conn.Rows(@"
                    SELECT b.id, b.batch_no, b.expiry_date, b.remaining_qty,
                           b.remaining_qty - COALESCE((SELECT SUM(sr.qty) FROM stock_reservations sr
                                                        WHERE sr.batch_id=b.id AND sr.released_at IS NULL),0),
                           b.cost_cents, b.damaged_qty, MIN(b.free_qty, b.remaining_qty)
                    FROM batches b
                    WHERE b.item_id=@id AND (b.remaining_qty>0 OR @empty=1) AND (@all=1 OR b.expiry_date >= @today)
                    ORDER BY b.expiry_date, b.id",
                    r => new BatchDto
                    {
                        Id = r.Int(0), BatchNo = r.Str(1), ExpiryDate = r.Str(2), RemainingQty = r.Int(3),
                        AvailableQty = r.Int(4), CostCents = cost ? r.Num(5) : (long?)null, DamagedQty = r.Int(6),
                        FreeQty = r.Int(7)
                    },
                    ("@id", id), ("@today", Db.Today), ("@all", rc.QBool("include_expired") ? 1 : 0),
                    ("@empty", rc.QBool("include_empty") ? 1 : 0));
                return new { batches };
            }
        }

        /// <summary>One item as the counter sees it, without cost.</summary>
        internal static ItemDto ById(System.Data.SQLite.SQLiteConnection conn, int id)
            => conn.Rows(Select + " WHERE i.id=@id", r => Map(r, false), ("@today", Db.Today), ("@id", id)).FirstOrDefault();

        // ── GET /api/v1/items/{id}/alternatives ──────────────────────────────
        /// <summary>Other items with the same generic name, cheapest first. Items with no price cannot be sold.</summary>
        public static object Alternatives(RequestContext rc)
        {
            rc.Auth(AnyRole);
            int id = rc.RouteId();
            using (var conn = Db.Open())
            {
                var item = ById(conn, id) ?? throw new HttpException(404, "item not found");
                string generic = item.GenericName?.Trim() ?? "";
                var items = generic == "" ? new System.Collections.Generic.List<ItemDto>()
                    : conn.Rows(Select + @" WHERE i.active=1 AND i.id<>@id AND TRIM(i.generic_name)=@g COLLATE NOCASE
                                              AND ip.selling_price_cents>0 ORDER BY ip.selling_price_cents, i.name, i.id",
                        r => Map(r, false), ("@today", Db.Today), ("@id", id), ("@g", generic));
                return new ItemSearchResponse { Total = items.Count, Items = items };
            }
        }

        // ── POST /api/v1/items ───────────────────────────────────────────────
        public static object Create(RequestContext rc)
        {
            var info = rc.Auth();
            var req = rc.Required<CreateItemRequest>();
            string code = req.Code?.Trim(), name = req.Name?.Trim();
            if (string.IsNullOrEmpty(code) || string.IsNullOrEmpty(name)) throw new HttpException(400, "code and name required");
            if (req.PackSize < 0 || req.AllowedDiscountBps < 0 || req.AllowedDiscountBps > 10000)
                throw new HttpException(400, "invalid pack size or discount limit");

            using (var conn = Db.Open())
            {
                StockAccess.DemandPurchasing(conn, info);
                if (req.Details != null) Validate(req.Details);
                long id = 0;
                bool restored = false;
                Db.WithImmediate(conn, () =>
                {
                    var same = conn.Rows("SELECT id, name, active FROM items WHERE code=@c COLLATE NOCASE",
                        r => new { Id = r.Num(0), Name = r.Str(1), Active = r.Num(2) == 1 }, ("@c", code)).FirstOrDefault();
                    // a removed product added again comes back as it was; the code alone could be meant for another medicine
                    if (same != null && !same.Active && string.Equals(same.Name, name, StringComparison.OrdinalIgnoreCase))
                    {
                        id = same.Id;
                        restored = true;
                        conn.Exec("UPDATE items SET active=1, removed_at=NULL, updated_at=strftime('%Y-%m-%dT%H:%M:%fZ','now') WHERE id=@id", ("@id", id));
                        Audit.Write(conn, info.UserId, "item_restore", "item", id);
                        return;
                    }
                    if (same != null)
                        throw new HttpException(409, same.Active ? "item code already exists"
                            : $"this code belongs to the removed product {same.Name}; add it under that name to bring it back");
                    id = conn.Insert(@"INSERT INTO items(code,name,generic_name,unit_name,pack_size,is_schedule3,is_non_returnable)
                                       VALUES(@c,@n,@g,@u,@p,@s,@nr)",
                        ("@c", code), ("@n", name), ("@g", req.GenericName), ("@u", string.IsNullOrWhiteSpace(req.UnitName) ? "unit" : req.UnitName),
                        ("@p", Math.Max(1, req.PackSize)), ("@s", req.IsSchedule3 ? 1 : 0), ("@nr", req.IsNonReturnable ? 1 : 0));
                    if (!string.IsNullOrWhiteSpace(req.Barcode))
                    {
                        if (conn.Scalar("SELECT id FROM item_barcodes WHERE barcode=@b", ("@b", req.Barcode.Trim())) != null)
                            throw new HttpException(409, "barcode already used");
                        conn.Exec("INSERT INTO item_barcodes(item_id,barcode) VALUES(@i,@b)", ("@i", id), ("@b", req.Barcode.Trim()));
                    }
                    // a price row exists from the first GRN; this one only carries the discount limit until then
                    if (req.AllowedDiscountBps > 0)
                        conn.Exec(@"INSERT INTO item_prices(item_id,cost_cents,selling_price_cents,wholesale_price_cents,allowed_discount_pct,created_by)
                                    VALUES(@i,0,0,0,@d,@u)", ("@i", id), ("@d", req.AllowedDiscountBps), ("@u", info.UserId));
                    if (req.Details != null) Apply(conn, (int)id, req.Details, info.UserId);
                    Audit.Write(conn, info.UserId, "item_create", "item", id, after: req.Details == null ? (object)new { code, name } : Load(conn, (int)id));
                });
                return new { id, code, name, restored };
            }
        }

        // ── GET /api/v1/items/{id}/details ───────────────────────────────────
        /// <summary>Everything the edit form shows. Owner and chosen staff, as it holds the cost.</summary>
        public static object Details(RequestContext rc)
        {
            var info = rc.Auth();
            using (var conn = Db.Open())
            {
                StockAccess.Demand(conn, info);
                return Load(conn, rc.RouteId());
            }
        }

        // ── PUT /api/v1/items/{id} ───────────────────────────────────────────
        public static object Update(RequestContext rc)
        {
            var info = rc.Auth();
            int id = rc.RouteId();
            using (var conn = Db.Open())
            {
                StockAccess.Demand(conn, info);
                var req = rc.Required<UpdateItemRequest>();
                Validate(req);
                ItemDetailDto after = null;
                Db.WithImmediate(conn, () =>
                {
                    var before = Load(conn, id);
                    Apply(conn, id, req, info.UserId);
                    after = Load(conn, id);
                    Audit.Write(conn, info.UserId, "item_update", "item", id, before, after);
                });
                return after;
            }
        }

        private static ItemDetailDto Load(SQLiteConnection conn, int id)
        {
            var item = conn.Rows(@"
                SELECT i.id, i.code, i.name, i.generic_name, i.manufacturer, i.rack_location, i.unit_name, i.pack_size,
                       i.min_stock, i.max_stock, i.expiry_notice_days, i.is_non_returnable, i.active,
                       ip.allowed_discount_pct, ip.selling_price_cents, ip.wholesale_price_cents, ip.cost_cents, i.is_schedule3
                FROM items i LEFT JOIN item_prices ip ON ip.id=(SELECT MAX(id) FROM item_prices WHERE item_id=i.id)
                WHERE i.id=@id",
                r => new ItemDetailDto
                {
                    Id = r.Int(0), Code = r.Str(1), Name = r.Str(2), GenericName = r.Str(3), Manufacturer = r.Str(4),
                    RackLocation = r.Str(5), UnitName = r.Str(6), PackSize = r.Int(7), MinStock = r.Int(8), MaxStock = r.Int(9),
                    ExpiryNoticeDays = r.Int(10), IsNonReturnable = r.Int(11) == 1, Active = r.Int(12) == 1,
                    AllowedDiscountBps = r.Int(13), SellingPriceCents = r.Num(14), WholesalePriceCents = r.Num(15), CostCents = r.Num(16),
                    IsSchedule3 = r.Int(17) == 1
                }, ("@id", id)).FirstOrDefault() ?? throw new HttpException(404, "item not found");
            item.Barcodes = conn.Rows("SELECT barcode FROM item_barcodes WHERE item_id=@id ORDER BY id", r => r.Str(0), ("@id", id));
            return item;
        }

        private static void Validate(UpdateItemRequest req)
        {
            if (req.Name != null && req.Name.Trim().Length == 0) throw new HttpException(400, "name required");
            if (req.PackSize < 1) throw new HttpException(400, "pack size must be 1 or more");
            if (req.MinStock < 0 || req.MaxStock < 0 || req.ExpiryNoticeDays < 0 || req.ExpiryNoticeDays > 3650)
                throw new HttpException(400, "stock levels and notice days cannot be negative");
            if (req.AllowedDiscountBps < 0 || req.AllowedDiscountBps > 10000) throw new HttpException(400, "discount must be 0 to 100%");
            if (req.SellingPriceCents < 0 || req.WholesalePriceCents < 0 || req.CostCents < 0)
                throw new HttpException(400, "prices cannot be negative");
            // the unit price limit of goods received; larger ones overflow the stock value totals
            if (req.SellingPriceCents > MaxUnitCents || req.WholesalePriceCents > MaxUnitCents || req.CostCents > MaxUnitCents)
                throw new HttpException(400, "price is too large");
        }

        /// <summary>Saves the given fields. Runs inside the caller's BEGIN IMMEDIATE.</summary>
        private static void Apply(SQLiteConnection conn, int id, UpdateItemRequest req, int userId)
        {
            string Text(string value) => value?.Trim();
            int? Flag(bool? value) => value.HasValue ? (value.Value ? 1 : 0) : (int?)null;

            // for the optional text fields an empty string clears; a null leaves them alone
            conn.Exec(@"UPDATE items SET name=COALESCE(@n,name), generic_name=COALESCE(@g,generic_name),
                          manufacturer=COALESCE(@m,manufacturer), rack_location=COALESCE(@r,rack_location),
                          unit_name=COALESCE(NULLIF(@u,''),unit_name), pack_size=COALESCE(@p,pack_size),
                          min_stock=COALESCE(@min,min_stock), max_stock=COALESCE(@max,max_stock),
                          expiry_notice_days=COALESCE(@e,expiry_notice_days), is_non_returnable=COALESCE(@nr,is_non_returnable),
                          active=COALESCE(@a,active), removed_at=CASE WHEN @a=1 OR active=1 THEN NULL ELSE removed_at END,
                          is_schedule3=COALESCE(@s3,is_schedule3), updated_at=strftime('%Y-%m-%dT%H:%M:%fZ','now')
                        WHERE id=@id",
                ("@n", Text(req.Name)), ("@g", Text(req.GenericName)), ("@m", Text(req.Manufacturer)), ("@r", Text(req.RackLocation)),
                ("@u", Text(req.UnitName)), ("@p", req.PackSize), ("@min", req.MinStock), ("@max", req.MaxStock),
                ("@e", req.ExpiryNoticeDays), ("@nr", Flag(req.IsNonReturnable)), ("@a", Flag(req.Active)), ("@s3", Flag(req.IsSchedule3)), ("@id", id));

            if (req.Barcodes != null)
            {
                var barcodes = req.Barcodes.Select(Text).Where(b => !string.IsNullOrEmpty(b)).Distinct().ToList();
                conn.Exec("DELETE FROM item_barcodes WHERE item_id=@i", ("@i", id));
                foreach (var barcode in barcodes)
                {
                    if (conn.Scalar("SELECT item_id FROM item_barcodes WHERE barcode=@b", ("@b", barcode)) != null)
                        throw new HttpException(409, $"barcode {barcode} is already used by another item", "barcode_used");
                    conn.Exec("INSERT INTO item_barcodes(item_id,barcode) VALUES(@i,@b)", ("@i", id), ("@b", barcode));
                }
            }

            var now = Load(conn, id);
            long selling = req.SellingPriceCents ?? now.SellingPriceCents, wholesale = req.WholesalePriceCents ?? now.WholesalePriceCents;
            long cost = req.CostCents ?? now.CostCents;
            int discount = req.AllowedDiscountBps ?? now.AllowedDiscountBps;
            if (selling == now.SellingPriceCents && wholesale == now.WholesalePriceCents && cost == now.CostCents
                && discount == now.AllowedDiscountBps) return;
            if (selling == 0 && now.SellingPriceCents != 0) throw new HttpException(400, "selling price must be above zero");

            // prices are never overwritten: the latest row is the current one and the older rows are the history
            conn.Exec(@"INSERT INTO item_prices(item_id,cost_cents,selling_price_cents,wholesale_price_cents,margin_pct,allowed_discount_pct,
                                                created_by,change_reason)
                        VALUES(@i,@c,@s,@w,COALESCE((SELECT margin_pct FROM item_prices WHERE item_id=@i ORDER BY id DESC LIMIT 1),0),@d,@u,'edit')",
                ("@i", id), ("@c", cost), ("@s", selling), ("@w", wholesale), ("@d", discount), ("@u", userId));
        }

        // ── suppliers ────────────────────────────────────────────────────────
        public static object ListSuppliers(RequestContext rc)
        {
            var info = rc.Auth();
            using (var conn = Db.Open())
            {
                if (!info.HasRole("preparer")) StockAccess.DemandPurchasing(conn, info);
                return new
                {
                    suppliers = conn.Rows("SELECT id,name,phone,cheque_payee FROM suppliers WHERE active=1 ORDER BY name",
                        r => new { id = r.Int(0), name = r.Str(1), phone = r.Str(2), cheque_payee = r.Str(3) })
                };
            }
        }

        public static object CreateSupplier(RequestContext rc)
        {
            var info = rc.Auth();
            using (var check = Db.Open())
                if (!info.HasRole("preparer")) StockAccess.DemandPurchasing(check, info);
            var req = rc.Required<CreateSupplierRequest>();
            string name = req.Name?.Trim();
            if (string.IsNullOrEmpty(name)) throw new HttpException(400, "name required");
            SupplierHandler.CheckCreditDays(req.CreditDays);
            SupplierHandler.CheckCreditLimit(info, req.CreditLimitCents);
            using (var conn = Db.Open())
            {
                long id = 0;
                Db.WithImmediate(conn, () =>
                {
                    // one the owner removed comes back, with its history, under the same name
                    var removed = conn.Scalar("SELECT id FROM suppliers WHERE name=@n COLLATE NOCASE AND active=0", ("@n", name));
                    if (removed != null)
                    {
                        if (!info.HasRole("owner")) throw new HttpException(409, "this supplier was removed; the owner can add it again");
                        id = Convert.ToInt64(removed);
                        object Kept() => conn.Rows("SELECT phone,address,credit_days,cheque_payee,credit_limit_cents FROM suppliers WHERE id=@s",
                            r => new { phone = r.Str(0), address = r.Str(1), credit_days = r.Int(2), cheque_payee = r.Str(3), credit_limit_cents = r.Num(4) }, ("@s", id)).First();
                        var before = Kept();
                        // a box left blank (or 0) in the New supplier form keeps what was there
                        conn.Exec(@"UPDATE suppliers SET active=1, phone=COALESCE(NULLIF(@p,''),phone), address=COALESCE(NULLIF(@a,''),address),
                                    credit_days=COALESCE(NULLIF(@c,0),credit_days), cheque_payee=COALESCE(NULLIF(@y,''),cheque_payee),
                                    credit_limit_cents=COALESCE(NULLIF(@l,0),credit_limit_cents) WHERE id=@s",
                            ("@p", req.Phone), ("@a", req.Address), ("@c", req.CreditDays), ("@y", req.ChequePayee?.Trim()),
                            ("@l", req.CreditLimitCents), ("@s", id));
                        Audit.Write(conn, info.UserId, "supplier_restore", "supplier", id, before: before, after: Kept());
                        return;
                    }
                    if (conn.Scalar("SELECT id FROM suppliers WHERE name=@n COLLATE NOCASE", ("@n", name)) != null)
                        throw new HttpException(409, "supplier already exists");
                    id = conn.Insert("INSERT INTO suppliers(name,phone,address,credit_days,cheque_payee,credit_limit_cents) VALUES(@n,@p,@a,@c,@y,@l)",
                        ("@n", name), ("@p", req.Phone), ("@a", req.Address), ("@c", req.CreditDays ?? 0), ("@y", req.ChequePayee?.Trim()),
                        ("@l", req.CreditLimitCents ?? 0));
                    Audit.Write(conn, info.UserId, "supplier_create", "supplier", id, after: new { name, credit_limit_cents = req.CreditLimitCents });
                });
                return new { id, name };
            }
        }
    }
}
