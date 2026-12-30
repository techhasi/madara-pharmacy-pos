using System;
using System.Collections.Generic;
using System.Data.SQLite;
using System.Linq;
using Madara.Shared;

namespace Madara.Service.Handlers
{
    public static class CreditNoteHandler
    {
        // ── POST /api/v1/credit-notes ────────────────────────────────────────
        public static object Create(RequestContext rc)
        {
            var info = rc.Auth("assistant", "cashier", "owner");
            var req = rc.Required<CreditNoteRequest>();
            if (string.IsNullOrWhiteSpace(req.Reason)) throw new HttpException(400, "reason required");
            if (req.Lines == null || req.Lines.Count == 0) throw new HttpException(400, "lines required");
            if (req.Lines.Any(l => l.Qty <= 0 || l.Qty > 100000 || l.UnitPriceCents < 0 || l.UnitPriceCents > 1_000_000_000))
                throw new HttpException(400, "invalid quantity or price");

            using (var conn = Db.Open())
            {
                if (!info.HasRole("cashier", "owner") && Db.GetSetting(conn, "assistant_can_create_credit_notes", "0") != "1")
                    throw new HttpException(403, "forbidden");

                CreditNoteResponse result = null;
                Db.WithImmediate(conn, () =>
                {
                    if (req.OriginalBillId.HasValue)
                    {
                        string status = conn.Text("SELECT status FROM bills WHERE id=@id", ("@id", req.OriginalBillId.Value))
                                        ?? throw new HttpException(404, "bill not found");
                        if (status == "cancelled") throw new HttpException(422, "bill was cancelled");
                    }

                    foreach (var group in req.Lines.GroupBy(l => l.ItemId))
                    {
                        var nonReturnable = conn.Scalar("SELECT is_non_returnable FROM items WHERE id=@i", ("@i", group.Key))
                                            ?? throw new HttpException(404, "item not found");
                        if (Convert.ToInt32(nonReturnable) == 1) throw new HttpException(422, "item is non-returnable", "non_returnable");

                        if (!req.OriginalBillId.HasValue) continue;
                        // against a bill: no more than was sold, at no more than the price paid
                        long sold = conn.Long("SELECT COALESCE(SUM(qty),0) FROM bill_lines WHERE bill_id=@b AND item_id=@i",
                            ("@b", req.OriginalBillId.Value), ("@i", group.Key));
                        long returned = conn.Long(@"SELECT COALESCE(SUM(l.qty),0) FROM credit_note_lines l
                            JOIN credit_notes c ON c.id=l.credit_note_id
                            WHERE c.original_bill_id=@b AND l.item_id=@i AND c.status<>'cancelled'",
                            ("@b", req.OriginalBillId.Value), ("@i", group.Key));
                        if (returned + group.Sum(l => (long)l.Qty) > sold)
                            throw new HttpException(422, "more than was sold on this bill", "over_return");
                        long paid = conn.Long("SELECT COALESCE(MAX(unit_price_cents),0) FROM bill_lines WHERE bill_id=@b AND item_id=@i",
                            ("@b", req.OriginalBillId.Value), ("@i", group.Key));
                        if (group.Any(l => l.UnitPriceCents > paid)) throw new HttpException(422, "price is higher than was paid");
                    }

                    foreach (var l in req.Lines.Where(l => l.ReturnStock))
                        if (!l.BatchId.HasValue) throw new HttpException(400, "batch_id required to return stock");
                    foreach (var l in req.Lines.Where(l => l.BatchId.HasValue))
                        if (conn.Scalar("SELECT id FROM batches WHERE id=@b AND item_id=@i", ("@b", l.BatchId), ("@i", l.ItemId)) == null)
                            throw new HttpException(400, "batch does not belong to the item");

                    long total = req.Lines.Sum(l => checked(l.UnitPriceCents * l.Qty));
                    result = Issue(conn, info.UserId, req.OriginalBillId, req.Reason.Trim(), total, req.Lines);
                    Audit.Write(conn, info.UserId, "credit_note_create", "credit_note", result.Id,
                        after: new { result.CnNo, total_cents = total, original_bill_id = req.OriginalBillId, reason = req.Reason });
                });
                return result;
            }
        }

        /// <summary>Writes the note and its lines and puts returned stock back. Caller holds the transaction.</summary>
        internal static CreditNoteResponse Issue(SQLiteConnection conn, int userId, int? billId, string reason,
                                                 long total, IEnumerable<CreditLineRequest> lines)
        {
            long id = conn.Insert(@"INSERT INTO credit_notes(cn_no,original_bill_id,reason,total_cents,status,issued_by)
                                    VALUES('tmp-'||hex(randomblob(8)),@b,@r,@t,'open',@u)",
                ("@b", billId), ("@r", reason), ("@t", total), ("@u", userId));
            string number = $"CN{id:D6}";
            conn.Exec("UPDATE credit_notes SET cn_no=@n WHERE id=@id", ("@n", number), ("@id", id));

            foreach (var l in lines)
            {
                conn.Exec(@"INSERT INTO credit_note_lines(credit_note_id,item_id,batch_id,qty,unit_price_cents,return_stock)
                            VALUES(@c,@i,@b,@q,@p,@r)",
                    ("@c", id), ("@i", l.ItemId), ("@b", l.BatchId), ("@q", l.Qty), ("@p", l.UnitPriceCents), ("@r", l.ReturnStock ? 1 : 0));
                if (l.ReturnStock)
                    conn.Exec("UPDATE batches SET remaining_qty=remaining_qty+@q WHERE id=@b", ("@q", l.Qty), ("@b", l.BatchId));
            }
            return new CreditNoteResponse { Id = (int)id, CnNo = number, TotalCents = total, Status = "open" };
        }
    }
}
