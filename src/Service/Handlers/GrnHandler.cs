using System;
using System.Data.SQLite;
using System.Globalization;
using System.Linq;
using Madara.Shared;

namespace Madara.Service.Handlers
{
    public static class GrnHandler
    {
        internal static bool IsDate(string s)
            => DateTime.TryParseExact(s, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _);

        // ── POST /api/v1/grns ────────────────────────────────────────────────
        public static object Create(RequestContext rc)
        {
            var info = Purchaser(rc);
            var req = rc.Required<CreateGrnRequest>();
            if (req.Lines == null || req.Lines.Count == 0) throw new HttpException(400, "lines required");
            if (req.Lines.Count > 500) throw new HttpException(400, "too many lines");
            if (req.Lines.Any(l => l == null)) throw new HttpException(400, "a line is empty");
            if (string.IsNullOrWhiteSpace(req.InvoiceNo)) throw new HttpException(400, "invoice_no required");
            if (!IsDate(req.InvoiceDate)) throw new HttpException(400, "invoice_date must be yyyy-MM-dd");
            if (new[] { req.InvoiceTotalCents, req.InvoiceGrossCents, req.InvoiceDiscountCents, req.ExtraDiscountCents }
                    .Any(v => v < 0 || v > MaxCents))
                throw new HttpException(400, "invalid invoice value");
            if (req.InvoiceGrossCents == null || req.InvoiceDiscountCents == null || req.InvoiceTotalCents == null)
                throw new HttpException(400, "the invoice gross, discount and net are required");
            if (!string.IsNullOrEmpty(req.DueDate) && !IsDate(req.DueDate)) throw new HttpException(400, "due_date must be yyyy-MM-dd");
            foreach (var l in req.Lines) Check(l);

            using (var conn = Db.Open())
            {
                long id = 0, total = 0, rounding = 0;
                Db.WithImmediate(conn, () =>
                {
                    var credit = conn.Scalar("SELECT credit_days FROM suppliers WHERE id=@s", ("@s", req.SupplierId))
                        ?? throw new HttpException(422, "supplier not found");
                    foreach (var l in req.Lines)
                    {
                        var size = conn.Scalar("SELECT pack_size FROM items WHERE id=@i", ("@i", l.ItemId))
                            ?? throw new HttpException(422, "item not found");
                        l.PackSize = l.PackSize ?? (int)Math.Max(1, Convert.ToInt64(size));
                    }
                    CheckBatchesOfOneLine(req);

                    // units first, then the money, worked out by the same code the screen uses
                    foreach (var l in req.Lines.Where(x => x.Packs.HasValue))
                    {
                        long units = (long)l.Packs.Value * l.PackSize.Value + (l.LooseQty ?? 0),
                             free = l.FreeQty + (long)(l.FreePacks ?? 0) * l.PackSize.Value;
                        if (units + free <= 0 || units > 1_000_000 || free > 1_000_000) throw new HttpException(400, "invalid quantity");
                        l.ReceivedQty = (int)units;
                        l.FreeQty = (int)free;
                        l.FreePacks = null;             // now part of free_qty; a busy retry must not add it twice
                    }
                    var money = GrnMath.Lines(req.Lines);
                    long lines = money.Sum(m => m.Net);
                    if (req.ExtraDiscountCents > money.Sum(m => m.Amount))
                        throw new HttpException(400, "the invoice discount is more than the gross");
                    if (lines - req.ExtraDiscountCents < 0) throw new HttpException(400, "the discounts make the net negative");
                    string mismatch = GrnMath.Mismatch(money, req.ExtraDiscountCents, req.InvoiceGrossCents, req.InvoiceDiscountCents,
                        req.InvoiceTotalCents);
                    if (mismatch != null) throw new HttpException(422, "The lines do not match the invoice. " + mismatch, "invoice_mismatch");
                    total = lines - req.ExtraDiscountCents;
                    if (total > MaxCents) throw new HttpException(400, "invalid invoice value");

                    int days = Convert.ToInt32(credit);
                    string due = !string.IsNullOrEmpty(req.DueDate) ? req.DueDate
                        : days > 0 ? DateTime.ParseExact(req.InvoiceDate, "yyyy-MM-dd", CultureInfo.InvariantCulture)
                                             .AddDays(days).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
                        : null;
                    id = conn.Insert(@"INSERT INTO grns(supplier_id,invoice_no,invoice_date,status,received_by,invoice_total_cents,due_date,
                                         invoice_gross_cents,invoice_discount_cents,extra_discount_cents)
                                       VALUES(@s,@i,@d,'pending',@u,@t,@due,@gross,@disc,@extra)",
                        ("@s", req.SupplierId), ("@i", req.InvoiceNo.Trim()), ("@d", req.InvoiceDate), ("@u", info.UserId),
                        ("@t", total), ("@due", due), ("@gross", money.Sum(m => m.Amount)),
                        ("@disc", money.Sum(m => m.Discount) + req.ExtraDiscountCents), ("@extra", req.ExtraDiscountCents));
                    rounding = 0;
                    for (int i = 0; i < req.Lines.Count; i++)
                    {
                        var l = req.Lines[i];
                        rounding += money[i].Net - money[i].PaidUnits * money[i].UnitCost;
                        conn.Exec(@"INSERT INTO grn_lines(grn_id,item_id,batch_no,expiry_date,ordered_qty,received_qty,free_qty,
                                      unit_cost_cents,selling_price_cents,wholesale_price_cents,packs,pack_size,pack_cost_cents,
                                      discount_bps,line_total_cents,retail_price_cents,supplier_code,supplier_name)
                                    VALUES(@g,@i,@b,@e,@oq,@rq,@fq,@uc,@sp,@wp,@pk,@ps,@pc,@dc,@lt,@rp,@sc,@sn)",
                            ("@g", id), ("@i", l.ItemId), ("@b", l.BatchNo.Trim()), ("@e", l.ExpiryDate), ("@oq", l.OrderedQty),
                            ("@rq", l.ReceivedQty), ("@fq", l.FreeQty), ("@uc", money[i].UnitCost),
                            ("@sp", l.SellingPriceCents), ("@wp", l.WholesalePriceCents), ("@pk", l.Packs),
                            ("@ps", l.PackSize), ("@pc", l.PackCostCents), ("@dc", l.DiscountBps), ("@lt", money[i].Net),
                            ("@rp", l.RetailPriceCents), ("@sc", Blank(l.SupplierCode)), ("@sn", Blank(l.SupplierName)));
                    }
                });
                return new { id, status = "pending", invoice_total_cents = total, rounding_cents = rounding };
            }
        }

        private const long MaxCents = 1_000_000_000_000, MaxUnitCents = 1_000_000_000;

        private static string Blank(string s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();

        /// <summary>Goods received is where products get their cost: the owner and chosen staff only.</summary>
        private static TokenInfo Purchaser(RequestContext rc)
        {
            var info = rc.Auth();
            using (var conn = Db.Open()) StockAccess.DemandPurchasing(conn, info);
            return info;
        }

        private static void Check(GrnLineRequest l)
        {
            if (string.IsNullOrWhiteSpace(l.BatchNo)) throw new HttpException(400, "batch_no required");
            if (!IsDate(l.ExpiryDate)) throw new HttpException(400, "expiry_date must be yyyy-MM-dd");
            bool packs = l.Packs.HasValue || l.FreePacks.HasValue || l.PackCostCents.HasValue;
            if (packs && (l.Packs == null || l.PackCostCents == null || l.Packs < 0 || l.FreePacks < 0 || l.Packs > 1_000_000 ||
                          l.FreePacks > 1_000_000 || l.PackCostCents < 0 || l.PackCostCents > MaxUnitCents))
                throw new HttpException(400, "packs and pack_cost_cents are needed together and cannot be negative");
            if (l.PackSize < 1 || l.PackSize > 1_000_000) throw new HttpException(400, "pack_size must be 1 or more");
            if (l.LooseQty < 0 || l.LooseQty > 1_000_000 || (!packs && l.LooseQty > 0)) throw new HttpException(400, "invalid quantity");
            if (l.OrderedQty < 0 || l.FreeQty < 0 || l.FreeQty > 1_000_000 ||
                (!packs && (l.ReceivedQty < 0 || l.ReceivedQty > 1_000_000 || (long)l.ReceivedQty + l.FreeQty <= 0)))
                throw new HttpException(400, "invalid quantity");
            if (l.UnitCostCents < 0 || l.UnitCostCents > MaxUnitCents || l.SellingPriceCents <= 0 || l.WholesalePriceCents < 0 ||
                l.RetailPriceCents < 0 || l.RetailPriceCents > MaxCents)
                throw new HttpException(400, "invalid price");
            if (l.DiscountBps < 0 || l.DiscountBps > 10000) throw new HttpException(400, "discount must be 0 to 100%");
        }

        private static void CheckBatchesOfOneLine(CreateGrnRequest req)
        {
            foreach (var line in req.Lines.Where(l => l.LineNo.HasValue).GroupBy(l => l.LineNo))
                if (line.Select(l => (l.ItemId, l.Packs.HasValue, l.PackSize, l.PackCostCents,
                                      l.Packs.HasValue ? 0 : l.UnitCostCents, l.DiscountBps)).Distinct().Count() > 1)
                    throw new HttpException(400, "batches of one line must have the same item, price, pack size and discount");
        }

        // ── POST /api/v1/grns/{id}/confirm ───────────────────────────────────
        public static object Confirm(RequestContext rc)
        {
            var info = Purchaser(rc);
            int id = rc.RouteId();

            using (var conn = Db.Open())
            {
                int created = 0;
                Db.WithImmediate(conn, () =>
                {
                    created = 0;
                    var grn = conn.Rows(@"SELECT status, supplier_id,
                                invoice_gross_cents IS NULL OR invoice_discount_cents IS NULL OR invoice_total_cents IS NULL
                            FROM grns WHERE id=@id",
                        r => new { Status = r.Str(0), Supplier = r.Int(1), NoFigures = r.Int(2) == 1 }, ("@id", id)).FirstOrDefault()
                        ?? throw new HttpException(404, "grn not found");
                    if (grn.Status != "pending") throw new HttpException(409, "grn already confirmed");
                    // saved before the figures were asked for: it has to be entered again
                    if (grn.NoFigures) throw new HttpException(400, "the invoice gross, discount and net are required");

                    var lines = conn.Rows(@"SELECT item_id,batch_no,expiry_date,received_qty,free_qty,unit_cost_cents,
                                                   selling_price_cents,wholesale_price_cents FROM grn_lines WHERE grn_id=@id ORDER BY id",
                        r => new GrnLineRequest
                        {
                            ItemId = r.Int(0), BatchNo = r.Str(1), ExpiryDate = r.Str(2), ReceivedQty = r.Int(3), FreeQty = r.Int(4),
                            UnitCostCents = r.Num(5), SellingPriceCents = r.Num(6), WholesalePriceCents = r.Num(7)
                        }, ("@id", id));

                    foreach (var l in lines)
                    {
                        int qty = l.ReceivedQty + l.FreeQty;
                        // same batch number with a different expiry is a different batch
                        var batch = conn.Scalar("SELECT id FROM batches WHERE item_id=@i AND batch_no=@b AND expiry_date=@e",
                            ("@i", l.ItemId), ("@b", l.BatchNo), ("@e", l.ExpiryDate));
                        if (batch != null)
                            conn.Exec("UPDATE batches SET remaining_qty=remaining_qty+@q, received_qty=received_qty+@q WHERE id=@id",
                                ("@q", qty), ("@id", batch));
                        else
                        {
                            conn.Exec(@"INSERT INTO batches(item_id,batch_no,expiry_date,received_qty,remaining_qty,cost_cents,supplier_id,grn_id)
                                        VALUES(@i,@b,@e,@q,@q,@c,@s,@g)",
                                ("@i", l.ItemId), ("@b", l.BatchNo), ("@e", l.ExpiryDate), ("@q", qty),
                                ("@c", l.UnitCostCents), ("@s", grn.Supplier), ("@g", id));
                            created++;
                        }

                        // new price row, keeping the item's margin and discount limit; goods that came free say nothing about cost
                        conn.Exec(@"INSERT INTO item_prices(item_id,cost_cents,selling_price_cents,wholesale_price_cents,
                                      margin_pct,allowed_discount_pct,created_by)
                                    VALUES(@i,
                                      CASE WHEN @free=1 THEN COALESCE((SELECT cost_cents FROM item_prices WHERE item_id=@i ORDER BY id DESC LIMIT 1),0)
                                           ELSE @c END,@s,@w,
                                      COALESCE((SELECT margin_pct FROM item_prices WHERE item_id=@i ORDER BY id DESC LIMIT 1),0),
                                      COALESCE((SELECT allowed_discount_pct FROM item_prices WHERE item_id=@i ORDER BY id DESC LIMIT 1),0),
                                      @u)",
                            ("@i", l.ItemId), ("@c", l.UnitCostCents), ("@s", l.SellingPriceCents),
                            ("@w", l.WholesalePriceCents), ("@u", info.UserId),
                            ("@free", l.ReceivedQty == 0 && l.UnitCostCents == 0 ? 1 : 0));
                    }

                    Learn(conn, grn.Supplier, id);
                    conn.Exec("UPDATE grns SET status='confirmed' WHERE id=@id", ("@id", id));
                    Audit.Write(conn, info.UserId, "grn_confirm", "grn", id, after: new { lines = lines.Count });
                });
                return new { id, status = "confirmed", batches_created = created };
            }
        }

        /// <summary>Remembers what the supplier calls each item; the latest goods received wins, a blank changes nothing.</summary>
        private static void Learn(SQLiteConnection conn, int supplier, int grn)
        {
            var named = conn.Rows(@"SELECT item_id, supplier_code, supplier_name FROM grn_lines
                                    WHERE grn_id=@g AND (supplier_code IS NOT NULL OR supplier_name IS NOT NULL) ORDER BY id",
                r => new { Item = r.Int(0), Code = r.Str(1), Name = r.Str(2) }, ("@g", grn));
            foreach (var n in named)
            {
                (string, object)[] p = { ("@s", supplier), ("@i", n.Item), ("@c", Blank(n.Code)), ("@n", Blank(n.Name)) };
                // a code belongs to one item: one typed against the wrong item moves when it is put right
                conn.Exec("UPDATE supplier_items SET supplier_code=NULL WHERE supplier_id=@s AND item_id<>@i AND supplier_code=@c COLLATE NOCASE", p);
                conn.Exec("INSERT OR IGNORE INTO supplier_items(supplier_id,item_id) VALUES(@s,@i)", p);
                conn.Exec(@"UPDATE supplier_items SET supplier_code=COALESCE(@c,supplier_code), supplier_name=COALESCE(@n,supplier_name)
                            WHERE supplier_id=@s AND item_id=@i", p);
            }
        }

        // ── GET /api/v1/suppliers/{id}/items?q=&item_id= ─────────────────────
        /// <summary>Our items behind a supplier's code or name (exact), or what the supplier calls one item.</summary>
        public static object SupplierItems(RequestContext rc)
        {
            Purchaser(rc);
            int supplier = rc.RouteId(), item = rc.QInt("item_id");
            string q = rc.Q("q").Trim();
            if (q.Length == 0 && item == 0) throw new HttpException(400, "q or item_id required");
            using (var conn = Db.Open())
                return new SupplierItemsDto
                {
                    Items = conn.Rows(@"SELECT s.item_id, i.code, s.supplier_code, s.supplier_name FROM supplier_items s
                                        JOIN items i ON i.id=s.item_id
                                        WHERE s.supplier_id=@s AND i.active=1 AND (@i=0 OR s.item_id=@i)
                                          AND (@q='' OR s.supplier_code=@q COLLATE NOCASE OR s.supplier_name=@q COLLATE NOCASE)
                                        ORDER BY (s.supplier_code=@q COLLATE NOCASE) DESC, s.item_id",
                        r => new SupplierItem { ItemId = r.Int(0), Code = r.Str(1), SupplierCode = r.Str(2), SupplierName = r.Str(3) },
                        ("@s", supplier), ("@i", item), ("@q", q))
                };
        }

        // ── GET /api/v1/grns/check?supplier_id=&invoice_no= ──────────────────
        /// <summary>Confirmed goods received already entered under this supplier's invoice number.</summary>
        public static object Earlier(RequestContext rc)
        {
            Purchaser(rc);
            using (var conn = Db.Open())
                return new EarlierGrnsDto
                {
                    Grns = conn.Rows(@"SELECT id, invoice_date FROM grns WHERE supplier_id=@s AND status='confirmed'
                                         AND TRIM(invoice_no)=@n COLLATE NOCASE ORDER BY id",
                        r => new EarlierGrn { Id = r.Int(0), InvoiceDate = r.Str(1) },
                        ("@s", rc.QInt("supplier_id")), ("@n", rc.Q("invoice_no").Trim()))
                };
        }
    }
}
