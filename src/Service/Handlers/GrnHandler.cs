using System;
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
            var info = rc.Auth("preparer", "owner");
            var req = rc.Required<CreateGrnRequest>();
            if (req.Lines == null || req.Lines.Count == 0) throw new HttpException(400, "lines required");
            if (string.IsNullOrWhiteSpace(req.InvoiceNo)) throw new HttpException(400, "invoice_no required");
            if (!IsDate(req.InvoiceDate)) throw new HttpException(400, "invoice_date must be yyyy-MM-dd");
            if (req.InvoiceTotalCents < 0 || req.InvoiceTotalCents > MaxCents) throw new HttpException(400, "invalid invoice value");
            if (!string.IsNullOrEmpty(req.DueDate) && !IsDate(req.DueDate)) throw new HttpException(400, "due_date must be yyyy-MM-dd");
            long rounding = FromPacks(req);
            foreach (var l in req.Lines)
            {
                if (string.IsNullOrWhiteSpace(l.BatchNo)) throw new HttpException(400, "batch_no required");
                if (!IsDate(l.ExpiryDate)) throw new HttpException(400, "expiry_date must be yyyy-MM-dd");
                if (l.OrderedQty < 0 || l.ReceivedQty < 0 || l.FreeQty < 0 || (long)l.ReceivedQty + l.FreeQty <= 0 ||
                    l.ReceivedQty > 1_000_000 || l.FreeQty > 1_000_000)
                    throw new HttpException(400, "invalid quantity");
                if (l.UnitCostCents < 0 || l.UnitCostCents > MaxUnitCents || l.SellingPriceCents <= 0 || l.WholesalePriceCents < 0)
                    throw new HttpException(400, "invalid price");
            }

            // what the supplier charges: free units cost nothing, and a pack line is charged by the pack
            long total = req.InvoiceTotalCents
                ?? req.Lines.Sum(l => l.Packs.HasValue ? l.Packs.Value * l.PackCostCents.Value : l.ReceivedQty * l.UnitCostCents);

            using (var conn = Db.Open())
            {
                long id = 0;
                Db.WithImmediate(conn, () =>
                {
                    var credit = conn.Scalar("SELECT credit_days FROM suppliers WHERE id=@s", ("@s", req.SupplierId))
                        ?? throw new HttpException(422, "supplier not found");
                    int days = Convert.ToInt32(credit);
                    string due = !string.IsNullOrEmpty(req.DueDate) ? req.DueDate
                        : days > 0 ? DateTime.ParseExact(req.InvoiceDate, "yyyy-MM-dd", CultureInfo.InvariantCulture)
                                             .AddDays(days).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
                        : null;
                    id = conn.Insert(@"INSERT INTO grns(supplier_id,invoice_no,invoice_date,status,received_by,invoice_total_cents,due_date)
                                       VALUES(@s,@i,@d,'pending',@u,@t,@due)",
                        ("@s", req.SupplierId), ("@i", req.InvoiceNo.Trim()), ("@d", req.InvoiceDate), ("@u", info.UserId),
                        ("@t", total), ("@due", due));
                    foreach (var l in req.Lines)
                    {
                        if (conn.Scalar("SELECT id FROM items WHERE id=@i", ("@i", l.ItemId)) == null)
                            throw new HttpException(422, "item not found");
                        conn.Exec(@"INSERT INTO grn_lines(grn_id,item_id,batch_no,expiry_date,ordered_qty,received_qty,free_qty,
                                      unit_cost_cents,selling_price_cents,wholesale_price_cents,packs,pack_size,pack_cost_cents)
                                    VALUES(@g,@i,@b,@e,@oq,@rq,@fq,@uc,@sp,@wp,@pk,@ps,@pc)",
                            ("@g", id), ("@i", l.ItemId), ("@b", l.BatchNo.Trim()), ("@e", l.ExpiryDate), ("@oq", l.OrderedQty),
                            ("@rq", l.ReceivedQty), ("@fq", l.FreeQty), ("@uc", l.UnitCostCents),
                            ("@sp", l.SellingPriceCents), ("@wp", l.WholesalePriceCents), ("@pk", l.Packs),
                            ("@ps", l.Packs.HasValue ? (object)conn.Long("SELECT pack_size FROM items WHERE id=@i", ("@i", l.ItemId)) : null),
                            ("@pc", l.PackCostCents));
                    }
                });
                return new { id, status = "pending", invoice_total_cents = total, rounding_cents = rounding };
            }
        }

        private const long MaxCents = 1_000_000_000_000, MaxUnitCents = 1_000_000_000;

        /// <summary>
        /// Turns pack lines into units: units = packs x the item's pack size, unit cost = pack cost / pack size rounded
        /// half-up to the cent. Returns what the rounding leaves over (pack value less unit value), which may be negative.
        /// </summary>
        private static long FromPacks(CreateGrnRequest req)
        {
            long rounding = 0;
            foreach (var l in req.Lines)
            {
                if (l.Packs == null && l.FreePacks == null && l.PackCostCents == null) continue;
                if (l.Packs == null || l.PackCostCents == null || l.Packs < 0 || l.FreePacks < 0 || l.Packs > 1_000_000 ||
                    l.FreePacks > 1_000_000 || l.PackCostCents < 0 || l.PackCostCents > MaxUnitCents)
                    throw new HttpException(400, "packs and pack_cost_cents are needed together and cannot be negative");
                int size;
                using (var conn = Db.Open())
                    size = (int)Math.Max(1, conn.Long("SELECT pack_size FROM items WHERE id=@i", ("@i", l.ItemId)));
                long units = (long)l.Packs.Value * size, free = l.FreeQty + (long)(l.FreePacks ?? 0) * size;
                if (units > 1_000_000 || free > 1_000_000) throw new HttpException(400, "invalid quantity");
                l.ReceivedQty = (int)units;
                l.FreeQty = (int)free;
                l.FreePacks = null;             // now part of free_qty
                l.UnitCostCents = Money.UnitCost(l.PackCostCents.Value, size);
                rounding += l.Packs.Value * l.PackCostCents.Value - units * l.UnitCostCents;
            }
            return rounding;
        }

        // ── POST /api/v1/grns/{id}/confirm ───────────────────────────────────
        public static object Confirm(RequestContext rc)
        {
            var info = rc.Auth("preparer", "owner");
            int id = rc.RouteId();

            using (var conn = Db.Open())
            {
                int created = 0;
                Db.WithImmediate(conn, () =>
                {
                    created = 0;
                    var grn = conn.Rows("SELECT status, supplier_id FROM grns WHERE id=@id",
                        r => new { Status = r.Str(0), Supplier = r.Int(1) }, ("@id", id)).FirstOrDefault()
                        ?? throw new HttpException(404, "grn not found");
                    if (grn.Status != "pending") throw new HttpException(409, "grn already confirmed");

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

                        // new price row, keeping the item's margin and discount limit
                        conn.Exec(@"INSERT INTO item_prices(item_id,cost_cents,selling_price_cents,wholesale_price_cents,
                                      margin_pct,allowed_discount_pct,created_by)
                                    VALUES(@i,@c,@s,@w,
                                      COALESCE((SELECT margin_pct FROM item_prices WHERE item_id=@i ORDER BY id DESC LIMIT 1),0),
                                      COALESCE((SELECT allowed_discount_pct FROM item_prices WHERE item_id=@i ORDER BY id DESC LIMIT 1),0),
                                      @u)",
                            ("@i", l.ItemId), ("@c", l.UnitCostCents), ("@s", l.SellingPriceCents),
                            ("@w", l.WholesalePriceCents), ("@u", info.UserId));
                    }

                    conn.Exec("UPDATE grns SET status='confirmed' WHERE id=@id", ("@id", id));
                    Audit.Write(conn, info.UserId, "grn_confirm", "grn", id, after: new { lines = lines.Count });
                });
                return new { id, status = "confirmed", batches_created = created };
            }
        }
    }
}
