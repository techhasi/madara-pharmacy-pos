using System;
using System.Collections.Generic;
using System.Data.SQLite;
using System.Linq;
using Madara.Shared;
using Newtonsoft.Json.Linq;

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
            if (req.Lines.Any(l => l == null)) throw new HttpException(400, "a line is empty");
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
                    // against a bill, stock goes back only into a batch sold on it, and no more than that batch gave
                    if (req.OriginalBillId.HasValue)
                        foreach (var group in req.Lines.Where(l => l.ReturnStock).GroupBy(l => l.BatchId.Value))
                        {
                            long sold = conn.Long("SELECT COALESCE(SUM(qty),0) FROM bill_lines WHERE bill_id=@b AND batch_id=@batch",
                                ("@b", req.OriginalBillId.Value), ("@batch", group.Key));
                            long back = conn.Long(@"SELECT COALESCE(SUM(l.qty),0) FROM credit_note_lines l
                                JOIN credit_notes c ON c.id=l.credit_note_id
                                WHERE c.original_bill_id=@b AND l.batch_id=@batch AND l.return_stock=1 AND c.status<>'cancelled'",
                                ("@b", req.OriginalBillId.Value), ("@batch", group.Key));
                            if (back + group.Sum(l => (long)l.Qty) > sold)
                                throw new HttpException(422, "return stock only to the batch it was sold from", "wrong_batch");
                        }

                    // what points paid for comes back as points, not as money (OQ-200)
                    var lines = req.OriginalBillId.HasValue ? Loyalty.LessPoints(conn, req.OriginalBillId.Value, req.Lines) : req.Lines;
                    long total = lines.Sum(l => checked(l.UnitPriceCents * l.Qty));
                    result = Issue(conn, info.UserId, req.OriginalBillId, req.Reason.Trim(), total, lines);
                    if (req.OriginalBillId.HasValue) Loyalty.Return(conn, info.UserId, req.OriginalBillId.Value, result.Id);
                    Audit.Write(conn, info.UserId, "credit_note_create", "credit_note", result.Id,
                        after: new { result.CnNo, total_cents = total, original_bill_id = req.OriginalBillId, reason = req.Reason });
                });
                return result;
            }
        }

        // ── GET /api/v1/credit-notes?cn_no=CN000001 ──────────────────────────
        public static object Find(RequestContext rc)
        {
            var info = rc.Auth("assistant", "cashier", "owner");
            string number = rc.Q("cn_no").Trim();
            if (number == "") throw new HttpException(400, "cn_no required");
            using (var conn = Db.Open())
            {
                var id = conn.Scalar("SELECT id FROM credit_notes WHERE cn_no=@n COLLATE NOCASE", ("@n", number))
                         ?? throw new HttpException(404, "credit note not found");
                return Load(conn, Convert.ToInt64(id), info.HasRole("owner"));
            }
        }

        // ── POST /api/v1/credit-notes/{id}/refunds ───────────────────────────
        /// <summary>
        /// Cash handed back against a note. It is a paid_out of the caller's open shift that names the note, so
        /// the drawer's expected cash needs no rule of its own. It never exceeds what the original bill received, and
        /// a repeat of the same request_id records nothing more.
        /// </summary>
        public static object Refund(RequestContext rc)
        {
            var info = rc.Auth("cashier", "owner");
            int id = rc.RouteId();
            var req = rc.Required<CreditRefundRequest>();
            if (req.AmountCents <= 0) throw new HttpException(400, "amount must be positive");
            if (!Guid.TryParse(req.RequestId, out var guid)) throw new HttpException(400, "request_id (a GUID) required");
            string requestId = guid.ToString("N");
            bool owner = info.HasRole("owner");

            using (var conn = Db.Open())
            {
                CreditNoteDetail result = null;
                // the balance is read under the write lock, so two counters cannot pay out the same money
                Db.WithImmediate(conn, () =>
                {
                    // checked first: a retry must succeed even if the balance is now used up or the shift closed
                    var earlier = conn.Rows(@"SELECT entity_id, new_json FROM audit_log
                                              WHERE action='credit_note_refund' AND instr(new_json,@r)>0",
                        r => new { Note = r.Num(0), Json = r.Str(1) }, ("@r", $"\"request_id\":\"{requestId}\"")).FirstOrDefault();
                    if (earlier != null)
                    {
                        if (earlier.Note != id || (long)JObject.Parse(earlier.Json)["amount_cents"] != req.AmountCents)
                            throw new HttpException(409, "request_id was already used for another refund", "request_reused");
                        result = Load(conn, id, owner);
                        return;
                    }

                    var note = Load(conn, id, owner);
                    if (note.Status == "cancelled") throw new HttpException(409, "credit note was cancelled");
                    if (note.Warning != null && !owner) throw new HttpException(403, note.Warning);
                    if (req.AmountCents > note.BalanceCents)
                        throw new HttpException(409, $"only Rs {Money.Format(note.BalanceCents)} is left on {note.CnNo}", "over_refund");
                    if (req.AmountCents > note.RefundableCents)
                        throw new HttpException(409, note.CapReason, note.BillNo == null ? "refund_needs_bill" : "refund_exceeds_received");
                    var shift = conn.Scalar("SELECT id FROM shifts WHERE opened_by=@u AND closed_at IS NULL", ("@u", info.UserId))
                                ?? throw new HttpException(409, "open a shift before giving a refund", "shift_required");
                    conn.Exec(@"INSERT INTO cash_movements(shift_id,type,amount_cents,reason,by_user_id,credit_note_id)
                                VALUES(@s,'paid_out',@a,@r,@u,@c)",
                        ("@s", shift), ("@a", req.AmountCents), ("@r", "Refund " + note.CnNo), ("@u", info.UserId), ("@c", id));
                    result = Load(conn, id, owner);
                    Audit.Write(conn, info.UserId, "credit_note_refund", "credit_note", id,
                        new { refunded_cents = note.RefundedCents, balance_cents = note.BalanceCents },
                        new { note.CnNo, amount_cents = req.AmountCents, balance_cents = result.BalanceCents, shift_id = shift, request_id = requestId });
                });
                return result;
            }
        }

        // ── POST /api/v1/credit-notes/{id}/apply-to-account ──────────────────
        /// <summary>
        /// Takes a note on a pay later bill off what the customer owes, instead of cash. It applies as much as the
        /// note, the account and the bill allow, so a repeat finds nothing left to do.
        /// </summary>
        public static object ApplyToAccount(RequestContext rc)
        {
            var info = rc.Auth("cashier", "owner");
            int id = rc.RouteId();
            using (var conn = Db.Open())
            {
                CreditNoteDetail result = null;
                Db.WithImmediate(conn, () =>
                {
                    var note = Load(conn, id, info.HasRole("owner"));
                    if (note.Status == "cancelled") throw new HttpException(409, "credit note was cancelled");
                    if (note.CanApplyCents <= 0) throw new HttpException(409, "nothing on this note can be applied to an account", "nothing_to_apply");
                    long billId = conn.Long("SELECT original_bill_id FROM credit_notes WHERE id=@id", ("@id", id));
                    int customer = (int)conn.Long("SELECT customer_id FROM bills WHERE id=@id", ("@id", billId));
                    CustomerCredit.Add(conn, info.UserId, customer, "return", -note.CanApplyCents, billId: billId, creditNoteId: id);
                    Audit.Write(conn, info.UserId, "credit_note_apply", "credit_note", id,
                        after: new { note.CnNo, amount_cents = note.CanApplyCents, customer_id = customer });
                    result = Load(conn, id, info.HasRole("owner"));
                });
                return result;
            }
        }

        private static CreditNoteDetail Load(SQLiteConnection conn, long id, bool owner)
        {
            long? billId = null;
            var note = conn.Rows(@"SELECT c.id,c.cn_no,c.total_cents,c.status,c.reason,c.issued_at,b.bill_no,c.original_bill_id
                                   FROM credit_notes c LEFT JOIN bills b ON b.id=c.original_bill_id WHERE c.id=@id",
                r =>
                {
                    billId = r.IsDBNull(7) ? (long?)null : r.Num(7);
                    return new CreditNoteDetail
                    {
                        Id = r.Int(0), CnNo = r.Str(1), TotalCents = r.Num(2), Status = r.Str(3), Reason = r.Str(4),
                        IssuedAt = r.Str(5), BillNo = r.Str(6)
                    };
                }, ("@id", id)).FirstOrDefault() ?? throw new HttpException(404, "credit note not found");
            note.Refunds = conn.Rows(@"SELECT m.amount_cents, u.display_name, m.at FROM cash_movements m
                                       JOIN users u ON u.id=m.by_user_id WHERE m.credit_note_id=@id ORDER BY m.id",
                r => new CreditRefund { AmountCents = r.Num(0), By = r.Str(1), At = r.Str(2) }, ("@id", id));
            note.RefundedCents = note.Refunds.Sum(r => r.AmountCents);
            note.AppliedCents = CustomerCredit.Applied(conn, id);
            note.BalanceCents = note.TotalCents - note.RefundedCents - note.AppliedCents;
            note.RefundableCents = note.BalanceCents;
            if (billId != null)
            {
                CapToReceived(conn, note, billId.Value);
                note.CanApplyCents = CustomerCredit.CanApply(conn, note, billId.Value);
            }

            else
            {
                // without the bill nothing shows how it was paid: no cash for anyone, the owner included (owner, OQ-242)
                note.RefundableCents = 0;
                note.CapReason = "No cash refund without the bill. The credit note can be used later.";
            }

            // notes from before refund tracking may have been paid out by hand, so only the owner refunds them
            if (billId != null && note.BalanceCents > 0 && conn.Long(@"SELECT COUNT(*) FROM audit_log
                    WHERE entity_type='credit_note' AND entity_id=@id AND action=@a", ("@id", id), ("@a", Tracked)) == 0)
            {
                note.Warning = "This note is from before refund tracking; check it was not already paid.";
                if (!owner)
                {
                    note.Warning += " Only the owner can refund it.";
                    note.RefundableCents = 0;
                }
            }
            return note;
        }

        /// <summary>
        /// Cash back is limited to the money the bill took other than by card or pay later (owner, OQ-99), over all its
        /// notes together, and cash and pay later account together never give back more than the bill's net.
        /// </summary>
        private static void CapToReceived(SQLiteConnection conn, CreditNoteDetail note, long billId)
        {
            long received = conn.Long(@"SELECT COALESCE((SELECT SUM(amount_cents) FROM bill_payments
                                                          WHERE bill_id=b.id AND method NOT IN ('credit','card')
                                                            AND NOT EXISTS (SELECT 1 FROM cheques q WHERE q.source_type='bill_payment'
                                                                            AND q.source_id=bill_payments.id AND q.status='bounced')),0) - b.change_cents
                                        FROM bills b WHERE b.id=@b", ("@b", billId));
            long refunded = conn.Long(@"SELECT COALESCE(SUM(m.amount_cents),0) FROM credit_notes c
                                        JOIN cash_movements m ON m.credit_note_id=c.id
                                        WHERE c.original_bill_id=@b", ("@b", billId));
            long applied = -conn.Long(@"SELECT COALESCE(SUM(l.amount_cents),0) FROM customer_ledger l
                                        JOIN credit_notes c ON c.id=l.credit_note_id WHERE c.original_bill_id=@b", ("@b", billId));
            long worth = Math.Max(0, conn.Long("SELECT net_cents FROM bills WHERE id=@b", ("@b", billId)) - refunded - applied);
            long left = Math.Max(0, Math.Min(received - refunded, worth));
            if (left >= note.BalanceCents) return;
            note.RefundableCents = left;
            bool cardOrLater = conn.Long("SELECT COUNT(*) FROM bill_payments WHERE bill_id=@b AND method IN ('credit','card')",
                                         ("@b", billId)) > 0;
            note.CapReason = (cardOrLater ? "No cash refund on money paid by card or pay later.\n" : "") +
                             $"Cash refund limited to Rs {Money.Format(left)}: bill {note.BillNo} received " +
                             $"Rs {Money.Format(Math.Max(0, received))} in payments that can be given back in cash" +
                             (refunded > 0 ? $", and Rs {Money.Format(refunded)} of it has been refunded" : "") +
                             (applied > 0 ? $"; Rs {Money.Format(applied)} went to the pay later account." : ".");
        }

        /// <summary>Audit action that marks a note as issued with refund tracking; needs no column.</summary>
        private const string Tracked = "credit_note_tracked";

        /// <summary>Writes the note and its lines and puts returned stock back. Caller holds the transaction.</summary>
        internal static CreditNoteResponse Issue(SQLiteConnection conn, int userId, int? billId, string reason,
                                                 long total, IEnumerable<CreditLineRequest> lines)
        {
            long id = conn.Insert(@"INSERT INTO credit_notes(cn_no,original_bill_id,reason,total_cents,status,issued_by)
                                    VALUES('tmp-'||hex(randomblob(8)),@b,@r,@t,'open',@u)",
                ("@b", billId), ("@r", reason), ("@t", total), ("@u", userId));
            string number = $"CN{id:D6}";
            conn.Exec("UPDATE credit_notes SET cn_no=@n WHERE id=@id", ("@n", number), ("@id", id));
            Audit.Write(conn, userId, Tracked, "credit_note", id);

            var broughtBack = new List<string>();
            var switchedOff = new List<string>();
            foreach (var l in lines)
            {
                conn.Exec(@"INSERT INTO credit_note_lines(credit_note_id,item_id,batch_id,qty,unit_price_cents,return_stock)
                            VALUES(@c,@i,@b,@q,@p,@r)",
                    ("@c", id), ("@i", l.ItemId), ("@b", l.BatchId), ("@q", l.Qty), ("@p", l.UnitPriceCents), ("@r", l.ReturnStock ? 1 : 0));
                if (!l.ReturnStock) continue;
                conn.Exec("UPDATE batches SET remaining_qty=remaining_qty+@q WHERE id=@b", ("@q", l.Qty), ("@b", l.BatchId));
                // stock of a removed product could be neither sold nor seen on the expiry and low stock lists
                var off = conn.Rows("SELECT name, removed_at FROM items WHERE id=@i AND active=0",
                    r => new { Name = r.Str(0), Removed = !r.IsDBNull(1) }, ("@i", l.ItemId)).FirstOrDefault();
                if (off == null) continue;
                // unticked "Active (can be sold)" is the owner stopping sales: the units go back, the product stays off
                if (!off.Removed)
                {
                    if (!switchedOff.Contains(off.Name)) switchedOff.Add(off.Name);
                    continue;
                }
                conn.Exec("UPDATE items SET active=1, removed_at=NULL, updated_at=strftime('%Y-%m-%dT%H:%M:%fZ','now') WHERE id=@i", ("@i", l.ItemId));
                Audit.Write(conn, userId, "item_restore", "item", l.ItemId, after: new { credit_note_id = id });
                broughtBack.Add(off.Name);
            }
            return new CreditNoteResponse { Id = (int)id, CnNo = number, TotalCents = total, Status = "open", BroughtBack = broughtBack, SwitchedOff = switchedOff };
        }
    }
}
