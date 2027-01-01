using System;
using System.Data.SQLite;
using System.Linq;
using Madara.Shared;

namespace Madara.Service.Handlers
{
    /// <summary>
    /// Corrections to the quantity of a batch, each with a reason (B-23, B-26). Sellable units taken off as damaged
    /// move to the batch's damaged figure; from there they are written off here or returned to the supplier.
    /// </summary>
    public static class StockAdjustmentHandler
    {
        private const int MaxBatchQty = 10_000_000;       // the most an imported batch may hold
        private static readonly string[] Reasons = { "counted", "damaged", "expired", "recalled", "other" };
        private static readonly string[] WriteOffs = { "damaged", "expired", "recalled" };

        private const string Select = @"
            SELECT a.id, a.item_id, i.code, i.name, a.batch_id, b.batch_no, b.expiry_date, a.qty_before, a.qty_after,
                   a.qty_change, a.reason, a.note, u.display_name, a.adjusted_at, a.damaged_change
            FROM stock_adjustments a JOIN items i ON i.id=a.item_id JOIN batches b ON b.id=a.batch_id
            JOIN users u ON u.id=a.adjusted_by ";

        private static StockAdjustmentRow Map(System.Data.IDataRecord r) => new StockAdjustmentRow
        {
            Id = r.Int(0), ItemId = r.Int(1), Code = r.Str(2), Name = r.Str(3), BatchId = r.Int(4), BatchNo = r.Str(5),
            ExpiryDate = r.Str(6), QtyBefore = r.Int(7), QtyAfter = r.Int(8), QtyChange = r.Int(9), Reason = r.Str(10),
            Note = r.Str(11), User = r.Str(12), AdjustedAt = r.Str(13), DamagedChange = r.Int(14)
        };

        // ── GET /api/v1/stock-adjustments?limit= ─────────────────────────────
        public static object List(RequestContext rc)
        {
            var info = rc.Auth();
            using (var conn = Db.Open())
            {
                StockAccess.Demand(conn, info);
                int limit = Math.Max(1, Math.Min(rc.QInt("limit", 50), 200));
                return new StockAdjustmentList { Adjustments = conn.Rows(Select + "ORDER BY a.id DESC LIMIT @lim", Map, ("@lim", limit)) };
            }
        }

        // ── POST /api/v1/stock-adjustments ───────────────────────────────────
        public static object Create(RequestContext rc)
        {
            var info = rc.Auth();
            using (var conn = Db.Open())
            {
                StockAccess.Demand(conn, info);
                var req = rc.Required<StockAdjustmentRequest>();
                if (req.Lines == null || req.Lines.Count == 0 || req.Lines.Any(l => l == null))
                    throw new HttpException(400, "lines required");
                foreach (var l in req.Lines)
                {
                    if (!Reasons.Contains(l.Reason)) throw new HttpException(400, "unknown reason");
                    if (l.Reason == "other" && string.IsNullOrWhiteSpace(l.Note)) throw new HttpException(400, "a note is needed for 'other'");
                    if (l.CountedQty.HasValue == l.QtyChange.HasValue) throw new HttpException(400, "give counted_qty or qty_change");
                    if (l.CountedQty < 0) throw new HttpException(400, "counted quantity cannot be negative");
                }

                var made = new StockAdjustmentList();
                Db.WithImmediate(conn, () =>
                {
                    made.Adjustments.Clear();          // the body runs again if the database was busy
                    foreach (var line in req.Lines)
                        made.Adjustments.Add(Adjust(conn, line, info.UserId));
                });
                return made;
            }
        }

        /// <summary>One correction. The caller holds a BEGIN IMMEDIATE transaction.</summary>
        internal static StockAdjustmentRow Adjust(SQLiteConnection conn, StockAdjustmentLine line, int userId)
        {
            var batch = conn.Rows("SELECT item_id, remaining_qty, damaged_qty, free_qty, damaged_free_qty, cost_cents FROM batches WHERE id=@b",
                    r => new { Item = r.Int(0), Remaining = r.Int(1), Damaged = r.Int(2), Free = r.Int(3), DamagedFree = r.Int(4), Cost = r.Num(5) }, ("@b", line.BatchId)).FirstOrDefault()
                ?? throw new HttpException(404, "batch not found");
            int current = line.FromDamaged ? batch.Damaged : batch.Remaining;
            if (line.ExpectedQty.HasValue && line.ExpectedQty.Value != current)
                throw new HttpException(409, $"the quantity is now {current}; check it and try again", "stock_changed");

            long after = line.CountedQty ?? (long)current + line.QtyChange.Value;
            long change = after - current;
            if (change == 0) throw new HttpException(400, "nothing to change");
            if (change > 0 && (line.FromDamaged || WriteOffs.Contains(line.Reason)))
                throw new HttpException(400, (line.FromDamaged ? "damaged" : line.Reason) + " stock can only be taken off");
            // only a rise is limited, so a batch already above the limit can still be corrected downwards
            if (change > 0 && after > MaxBatchQty) throw new HttpException(400, "quantity is too large");
            if (after < 0) throw new HttpException(409, "not enough stock in the batch", "below_reserved");
            if (change > 0) Removals.DemandNotRemoved(conn, batch.Item);

            long sellable = batch.Remaining, sellableChange = 0, damagedChange = 0;
            if (line.FromDamaged)
                damagedChange = change;         // damaged units are never reserved
            else
            {
                long reserved = conn.Long("SELECT COALESCE(SUM(qty),0) FROM stock_reservations WHERE batch_id=@b AND released_at IS NULL",
                    ("@b", line.BatchId));
                // only taking stock off can break a slip's hold
                if (change < 0 && after < reserved)
                    throw new HttpException(409, $"{reserved} unit(s) of this batch are held by unpaid slips", "below_reserved");
                sellable = after;
                sellableChange = change;
                if (line.Reason == "damaged") damagedChange = -change;       // set aside, not thrown away
            }

            // paid units are taken off first (OQ-220); any free ones taken with them are worth nothing
            long paid = line.FromDamaged ? batch.Damaged - batch.DamagedFree : batch.Remaining - batch.Free;
            long freeChange = change < 0 ? -(-change - Math.Min(-change, Math.Max(0, paid))) : 0;
            // a count that goes back up finds what a count took off: its free units are free again, not paid ones
            if (change > 0 && (line.Reason == "counted" || line.Reason == "other"))
                freeChange = Math.Min(change, Math.Max(0, -conn.Long(@"SELECT COALESCE(SUM(free_change),0) FROM stock_adjustments
                                                                       WHERE batch_id=@b AND reason IN ('counted','other')", ("@b", line.BatchId))));
            long value = (change - freeChange) * batch.Cost;
            // free units set aside stay free; from the damaged figure too, paid ones leave first
            long damagedFree = line.FromDamaged ? Math.Min(batch.DamagedFree, batch.Damaged + damagedChange)
                             : batch.DamagedFree + (damagedChange > 0 ? damagedChange - Math.Min(damagedChange, Math.Max(0, paid)) : 0);
            conn.Exec("UPDATE batches SET remaining_qty=@q, damaged_qty=damaged_qty+@d, damaged_free_qty=@f, free_qty=free_qty+@fb WHERE id=@b",
                ("@q", sellable), ("@d", damagedChange), ("@f", damagedFree), ("@fb", Math.Max(0, freeChange)), ("@b", line.BatchId));
            string note = string.IsNullOrWhiteSpace(line.Note) ? null : line.Note.Trim();
            long id = conn.Insert(@"INSERT INTO stock_adjustments(batch_id,item_id,qty_before,qty_after,qty_change,reason,note,adjusted_by,damaged_change,value_cents,free_change)
                                    VALUES(@b,@i,@o,@q,@c,@r,@n,@u,@d,@v,@fc)",
                ("@b", line.BatchId), ("@i", batch.Item), ("@o", batch.Remaining), ("@q", sellable), ("@c", sellableChange),
                ("@r", line.Reason), ("@n", note), ("@u", userId), ("@d", damagedChange), ("@v", value), ("@fc", freeChange));
            Audit.Write(conn, userId, "stock_adjust", "batch", line.BatchId,
                new { remaining_qty = batch.Remaining, damaged_qty = batch.Damaged },
                new { remaining_qty = sellable, damaged_qty = batch.Damaged + damagedChange, reason = line.Reason, note });
            return conn.Rows(Select + "WHERE a.id=@id", Map, ("@id", id))[0];
        }
    }
}
