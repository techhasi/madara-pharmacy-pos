using System;
using System.Globalization;
using System.Linq;
using Madara.Shared;

namespace Madara.Service.Handlers
{
    /// <summary>
    /// Free units a supplier or company rep gives to replace expired products, without an invoice (OQ-94). They cost
    /// nothing, make no price row and owe the supplier nothing. Bonus units on an invoice come in through goods received.
    /// </summary>
    public static class FreeStockHandler
    {
        private const int MaxQty = 1_000_000, MaxBatchQty = 10_000_000, MaxText = 100;

        // ── POST /api/v1/free-stock ──────────────────────────────────────────
        public static object Receive(RequestContext rc)
        {
            var info = rc.Auth();
            using (var conn = Db.Open())
            {
                StockAccess.Demand(conn, info);
                var req = rc.Required<FreeStockRequest>();
                string batchNo = req.BatchNo?.Trim() ?? "", rep = Blank(req.RepName), note = Blank(req.Note);
                if (batchNo == "" || batchNo.Length > MaxText) throw new HttpException(400, "batch_no required");
                if (rep?.Length > MaxText || note?.Length > MaxText) throw new HttpException(400, "the name or note is too long");
                if (!DateTime.TryParseExact(req.ExpiryDate, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _))
                    throw new HttpException(400, "expiry_date must be yyyy-MM-dd");
                if (string.CompareOrdinal(req.ExpiryDate, Db.Today) < 0) throw new HttpException(422, "these units have already expired");
                if (req.Qty < 1 || req.Qty > MaxQty) throw new HttpException(400, "invalid quantity");

                object result = null;
                Db.WithImmediate(conn, () =>
                {
                    if (conn.Long("SELECT COUNT(*) FROM items WHERE id=@i", ("@i", req.ItemId)) == 0)
                        throw new HttpException(422, "item not found");
                    Removals.DemandNotRemoved(conn, req.ItemId);
                    if (conn.Long("SELECT COUNT(*) FROM suppliers WHERE id=@s AND active=1", ("@s", req.SupplierId)) == 0)
                        throw new HttpException(422, "supplier not found");
                    if (req.ReplacesBatchId.HasValue)
                    {
                        var old = conn.Rows("SELECT item_id, expiry_date FROM batches WHERE id=@b",
                                r => new { Item = r.Num(0), Expiry = r.Str(1) }, ("@b", req.ReplacesBatchId.Value)).FirstOrDefault()
                            ?? throw new HttpException(422, "the replaced batch was not found");
                        if (old.Item != req.ItemId) throw new HttpException(422, "the replaced batch is of another item");
                        if (string.CompareOrdinal(old.Expiry, Db.Today) >= 0) throw new HttpException(422, "the replaced batch has not expired");
                    }

                    var batch = conn.Rows("SELECT id, remaining_qty FROM batches WHERE item_id=@i AND batch_no=@b AND expiry_date=@e",
                        r => new { Id = r.Num(0), Remaining = r.Num(1) },
                        ("@i", req.ItemId), ("@b", batchNo), ("@e", req.ExpiryDate)).FirstOrDefault();
                    long batchId;
                    if (batch == null)
                        batchId = conn.Insert(@"INSERT INTO batches(item_id,batch_no,expiry_date,received_qty,remaining_qty,free_qty,cost_cents,supplier_id)
                                                VALUES(@i,@b,@e,@q,@q,@q,0,@s)",
                            ("@i", req.ItemId), ("@b", batchNo), ("@e", req.ExpiryDate), ("@q", req.Qty), ("@s", req.SupplierId));
                    else
                    {
                        if (batch.Remaining + req.Qty > MaxBatchQty) throw new HttpException(400, "quantity is too large");
                        batchId = batch.Id;
                        // as with goods received, a batch topped up keeps its first cost and supplier (OQ-221)
                        AddToBatch(conn, batchId, req.Qty, req.Qty);
                    }
                    long id = conn.Insert(@"INSERT INTO free_receipts(item_id,batch_id,supplier_id,rep_name,qty,replaces_batch_id,note,received_by)
                                            VALUES(@i,@b,@s,@rep,@q,@old,@n,@u)",
                        ("@i", req.ItemId), ("@b", batchId), ("@s", req.SupplierId), ("@rep", rep), ("@q", req.Qty),
                        ("@old", req.ReplacesBatchId), ("@n", note), ("@u", info.UserId));
                    Audit.Write(conn, info.UserId, "free_stock_receive", "batch", batchId, after: new
                    {
                        item_id = req.ItemId, batch_no = batchNo, expiry_date = req.ExpiryDate, qty = req.Qty, supplier_id = req.SupplierId,
                        rep_name = rep, replaces_batch_id = req.ReplacesBatchId, note
                    });
                    result = new { id, batch_id = batchId };
                });
                return result;
            }
        }

        /// <summary>
        /// Adds received units to a batch. The free figure was already lowered as units went out
        /// (trg_batches_free_qty). The caller holds a BEGIN IMMEDIATE transaction.
        /// </summary>
        internal static void AddToBatch(System.Data.SQLite.SQLiteConnection conn, object batchId, int qty, int free)
            => conn.Exec(@"UPDATE batches SET free_qty=free_qty+@f, remaining_qty=remaining_qty+@q,
                               received_qty=received_qty+@q WHERE id=@id", ("@q", qty), ("@f", free), ("@id", batchId));

        private static string Blank(string s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
    }
}
