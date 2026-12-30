using System;
using System.Data.SQLite;
using System.Linq;
using Madara.Shared;

namespace Madara.Service.Handlers
{
    /// <summary>Corrections to the quantity of a batch, each with a reason (B-23, B-26).</summary>
    public static class StockAdjustmentHandler
    {
        private static readonly string[] Reasons = { "counted", "damaged", "expired", "recalled", "other" };
        private static readonly string[] WriteOffs = { "damaged", "expired", "recalled" };

        private const string Select = @"
            SELECT a.id, a.item_id, i.code, i.name, a.batch_id, b.batch_no, b.expiry_date, a.qty_before, a.qty_after,
                   a.qty_change, a.reason, a.note, u.display_name, a.adjusted_at
            FROM stock_adjustments a JOIN items i ON i.id=a.item_id JOIN batches b ON b.id=a.batch_id
            JOIN users u ON u.id=a.adjusted_by ";

        private static StockAdjustmentRow Map(System.Data.IDataRecord r) => new StockAdjustmentRow
        {
            Id = r.Int(0), ItemId = r.Int(1), Code = r.Str(2), Name = r.Str(3), BatchId = r.Int(4), BatchNo = r.Str(5),
            ExpiryDate = r.Str(6), QtyBefore = r.Int(7), QtyAfter = r.Int(8), QtyChange = r.Int(9), Reason = r.Str(10),
            Note = r.Str(11), User = r.Str(12), AdjustedAt = r.Str(13)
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

        private static StockAdjustmentRow Adjust(SQLiteConnection conn, StockAdjustmentLine line, int userId)
        {
            var batch = conn.Rows("SELECT item_id, remaining_qty FROM batches WHERE id=@b",
                    r => new { Item = r.Int(0), Remaining = r.Int(1) }, ("@b", line.BatchId)).FirstOrDefault()
                ?? throw new HttpException(404, "batch not found");
            if (line.ExpectedQty.HasValue && line.ExpectedQty.Value != batch.Remaining)
                throw new HttpException(409, $"the quantity is now {batch.Remaining}; check it and try again", "stock_changed");

            long after = line.CountedQty ?? (long)batch.Remaining + line.QtyChange.Value;
            long change = after - batch.Remaining;
            if (change == 0) throw new HttpException(400, "nothing to change");
            if (change > 0 && WriteOffs.Contains(line.Reason)) throw new HttpException(400, line.Reason + " stock can only be taken off");
            if (after < 0 || after > int.MaxValue) throw new HttpException(409, "not enough stock in the batch", "below_reserved");

            long reserved = conn.Long("SELECT COALESCE(SUM(qty),0) FROM stock_reservations WHERE batch_id=@b AND released_at IS NULL",
                ("@b", line.BatchId));
            // only taking stock off can break a slip's hold
            if (change < 0 && after < reserved)
                throw new HttpException(409, $"{reserved} unit(s) of this batch are held by unpaid slips", "below_reserved");

            conn.Exec("UPDATE batches SET remaining_qty=@q WHERE id=@b", ("@q", after), ("@b", line.BatchId));
            string note = string.IsNullOrWhiteSpace(line.Note) ? null : line.Note.Trim();
            long id = conn.Insert(@"INSERT INTO stock_adjustments(batch_id,item_id,qty_before,qty_after,qty_change,reason,note,adjusted_by)
                                    VALUES(@b,@i,@o,@q,@c,@r,@n,@u)",
                ("@b", line.BatchId), ("@i", batch.Item), ("@o", batch.Remaining), ("@q", after), ("@c", change),
                ("@r", line.Reason), ("@n", note), ("@u", userId));
            Audit.Write(conn, userId, "stock_adjust", "batch", line.BatchId,
                new { remaining_qty = batch.Remaining }, new { remaining_qty = after, reason = line.Reason, note });
            return conn.Rows(Select + "WHERE a.id=@id", Map, ("@id", id))[0];
        }
    }
}
