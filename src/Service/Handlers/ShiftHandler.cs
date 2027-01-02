using System;
using System.Collections.Generic;
using System.Data.SQLite;
using System.Linq;
using Madara.Shared;

namespace Madara.Service.Handlers
{
    public static class ShiftHandler
    {
        // the same ceiling as a supplier payment; far above any drawer, far below where the sums overflow
        private const long MaxCents = 1_000_000_000_000;

        /// <summary>Supplier bills paid from this drawer; a reversed one is money that never left it.</summary>
        internal static long SupplierBills(SQLiteConnection conn, long shiftId) => conn.Long(
            "SELECT COALESCE(SUM(amount_cents),0) FROM supplier_payments WHERE shift_id=@id AND id NOT IN " +
            ReversalHandler.Ids("supplier_payment"), ("@id", shiftId));

        /// <summary>
        /// Opening float + cash taken (less change given) + paid in - paid out - petty - expense - supplier bills paid.
        /// A cancelled bill stays in: the customer holds a credit note, so no cash left the drawer.
        /// A cash refund is a paid_out movement that names its credit note (CreditNoteHandler.Refund).
        /// </summary>
        private static long ExpectedCash(SQLiteConnection conn, long shiftId) => conn.Long(@"
            SELECT s.opening_cash_cents
              + COALESCE((SELECT SUM(p.amount_cents) FROM bill_payments p JOIN bills b ON b.id=p.bill_id
                           WHERE b.shift_id=s.id AND p.method='cash'),0)
              - COALESCE((SELECT SUM(b.change_cents) FROM bills b WHERE b.shift_id=s.id),0)
              + COALESCE((SELECT SUM(CASE WHEN type='paid_in' THEN amount_cents ELSE -amount_cents END)
                            FROM cash_movements WHERE shift_id=s.id),0)
            FROM shifts s WHERE s.id=@id", ("@id", shiftId)) - SupplierBills(conn, shiftId);

        // ── POST /api/v1/shifts/open ─────────────────────────────────────────
        public static object Open(RequestContext rc)
        {
            var info = rc.Auth("cashier", "pharmacist", "owner");
            var req = rc.Required<OpenShiftRequest>();
            if (req.OpeningCashCents < 0) throw new HttpException(400, "opening cash cannot be negative");
            if (req.OpeningCashCents > MaxCents) throw new HttpException(400, "opening cash is too large");

            using (var conn = Db.Open())
            {
                long id = 0;
                Db.WithImmediate(conn, () =>
                {
                    if (conn.Scalar("SELECT id FROM shifts WHERE opened_by=@u AND closed_at IS NULL", ("@u", info.UserId)) != null)
                        throw new HttpException(409, "shift already open");
                    id = conn.Insert("INSERT INTO shifts(opened_by,opening_cash_cents,notes) VALUES(@u,@c,@n)",
                        ("@u", info.UserId), ("@c", req.OpeningCashCents), ("@n", req.Notes));
                    Audit.Write(conn, info.UserId, "shift_open", "shift", id, after: new { req.OpeningCashCents });
                });
                return new { id, opened_at = conn.Text("SELECT opened_at FROM shifts WHERE id=@id", ("@id", id)) };
            }
        }

        // ── POST /api/v1/shifts/{id}/cash-movements ──────────────────────────
        public static object AddCashMovement(RequestContext rc)
        {
            var info = rc.Auth("cashier", "owner");
            int shiftId = rc.RouteId();
            var req = rc.Required<CashMovementRequest>();
            if (!new[] { "paid_in", "paid_out", "petty", "expense" }.Contains(req.Type)) throw new HttpException(400, "unknown movement type");
            if (req.AmountCents <= 0) throw new HttpException(400, "amount must be positive");
            if (req.AmountCents > MaxCents) throw new HttpException(400, "amount is too large");
            if (string.IsNullOrWhiteSpace(req.Reason)) throw new HttpException(400, "reason required");
            string requestId = Audit.RequestId(req.RequestId), reason = req.Reason.Trim();

            using (var conn = Db.Open())
            {
                long id = 0;
                string savedAt = null;          // set when this is a repeat of a movement already recorded
                Db.WithImmediate(conn, () =>
                {
                    // checked first: a retry must succeed even if the shift has been closed since
                    var earlier = Audit.Earlier(conn, "cash_movement", "shift", requestId);
                    if (earlier != null)
                    {
                        var (shift, user, after, at) = earlier.Value;
                        if (shift != shiftId || user != info.UserId || (string)after["Type"] != req.Type ||
                            (long)after["AmountCents"] != req.AmountCents || (string)after["Reason"] != reason)
                            throw new HttpException(409, "request_id was already used for another cash movement", "request_reused");
                        id = (long)after["id"];
                        savedAt = at;
                        return;
                    }
                    RequireOpenShift(conn, shiftId, info);
                    id = conn.Insert("INSERT INTO cash_movements(shift_id,type,amount_cents,reason,by_user_id) VALUES(@s,@t,@a,@r,@u)",
                        ("@s", shiftId), ("@t", req.Type), ("@a", req.AmountCents), ("@r", reason), ("@u", info.UserId));
                    Audit.Write(conn, info.UserId, "cash_movement", "shift", shiftId,
                        after: new { req.Type, req.AmountCents, Reason = reason, id }, requestId: requestId);
                });
                return new { id, already_saved_at = savedAt };
            }
        }

        private static void RequireOpenShift(SQLiteConnection conn, int shiftId, TokenInfo info)
        {
            var shift = conn.Rows("SELECT opened_by, closed_at FROM shifts WHERE id=@id",
                r => new { OpenedBy = r.Int(0), Closed = r.Str(1) != null }, ("@id", shiftId)).FirstOrDefault()
                ?? throw new HttpException(404, "shift not found");
            if (!info.HasRole("owner") && shift.OpenedBy != info.UserId) throw new HttpException(403, "forbidden");
            if (shift.Closed) throw new HttpException(409, "shift already closed");
        }

        // ── POST /api/v1/shifts/{id}/close ───────────────────────────────────
        public static object Close(RequestContext rc)
        {
            var info = rc.Auth("cashier", "pharmacist", "owner");      // whoever may open one
            int id = rc.RouteId();
            var req = rc.Required<CloseShiftRequest>();
            if (req.CountedCashCents < 0) throw new HttpException(400, "counted cash cannot be negative");
            if (req.CountedCashCents > MaxCents) throw new HttpException(400, "counted cash is too large");

            using (var conn = Db.Open())
            {
                ShiftCloseResponse result = null;
                Db.WithImmediate(conn, () =>
                {
                    RequireOpenShift(conn, id, info);
                    long expected = ExpectedCash(conn, id);
                    long variance = checked(req.CountedCashCents - expected);
                    string note = req.Notes?.Trim() ?? "";
                    if (variance != 0) note = $"{note} variance_cents={variance}".Trim();
                    conn.Exec(@"UPDATE shifts SET closed_at=datetime('now'), closed_by=@u, counted_cash_cents=@c,
                                  expected_cash_cents=@e, variance_cents=@v, notes=TRIM(COALESCE(notes,'')||' '||@n)
                                WHERE id=@id",
                        ("@u", info.UserId), ("@c", req.CountedCashCents), ("@e", expected), ("@v", variance), ("@n", note), ("@id", id));
                    Audit.Write(conn, info.UserId, "shift_close", "shift", id, after: new { expected, counted = req.CountedCashCents, variance });
                    result = conn.Rows(@"SELECT u.display_name, s.opened_at, s.closed_at, s.opening_cash_cents,
                                                (SELECT COUNT(*) FROM bills WHERE shift_id=s.id),
                                                COALESCE((SELECT SUM(p.amount_cents) FROM bill_payments p JOIN bills b ON b.id=p.bill_id
                                                           WHERE b.shift_id=s.id AND p.method='cash'),0)
                                                  - COALESCE((SELECT SUM(change_cents) FROM bills WHERE shift_id=s.id),0),
                                                COALESCE((SELECT SUM(amount_cents) FROM cash_movements
                                                           WHERE shift_id=s.id AND credit_note_id IS NOT NULL),0)
                                         FROM shifts s JOIN users u ON u.id=s.opened_by WHERE s.id=@id",
                        r => new ShiftCloseResponse
                        {
                            Id = id, Cashier = r.Str(0), OpenedAt = r.Str(1), ClosedAt = r.Str(2), OpeningCashCents = r.Num(3),
                            Bills = r.Int(4), CashInCents = r.Num(5), RefundsCents = r.Num(6),
                            ExpectedCashCents = expected, CountedCashCents = req.CountedCashCents, VarianceCents = variance
                        }, ("@id", id))[0];
                    result.Cards = CardTotals(conn, "bills b CROSS JOIN bill_payments p ON p.bill_id=b.id WHERE b.shift_id=@id", ("@id", id));
                    result.CardInCents = result.Cards.Sum(c => c.AmountCents);
                    result.SupplierBillsCents = SupplierBills(conn, id);
                    // refunds have their own figure, so they are left out of paid out
                    var moved = conn.Rows(@"SELECT type, SUM(amount_cents) FROM cash_movements
                                            WHERE shift_id=@id AND credit_note_id IS NULL AND " + Standing + " GROUP BY type",
                        r => new { Type = r.Str(0), Amount = r.Num(1) }, ("@id", id)).ToDictionary(m => m.Type, m => m.Amount);
                    long Moved(string type) => moved.TryGetValue(type, out var amount) ? amount : 0;
                    result.PaidInCents = Moved("paid_in");
                    result.PaidOutCents = Moved("paid_out");
                    result.PettyCents = Moved("petty");
                    result.ExpenseCents = Moved("expense");
                });
                // the day's takings are complete once nobody has a shift open
                if (conn.Long("SELECT COUNT(*) FROM shifts WHERE closed_at IS NULL") == 0)
                {
                    MessageHandler.QueueClosingFor(conn, id);
                    Backup.Current?.RunInBackground();
                }
                return result;
            }
        }

        /// <summary>
        /// For the "Paid in", "Paid out", "Petty" and "Expense" figures: a reversed entry and its reversal are left
        /// out of both. The expected cash counts the two, which cancel each other.
        /// </summary>
        internal const string Standing =
            "reverses_id IS NULL AND id NOT IN (SELECT reverses_id FROM cash_movements WHERE reverses_id IS NOT NULL)";

        /// <summary>Card takings by company. The source joins bills b to bill_payments p and ends in a WHERE clause.</summary>
        internal static List<CardTotal> CardTotals(SQLiteConnection conn, string source, params (string, object)[] args)
            => conn.Rows("SELECT COALESCE(p.card_company,'Not recorded'), COUNT(DISTINCT p.bill_id), SUM(p.amount_cents) FROM " + source +
                         " AND +p.method='card' GROUP BY 1 ORDER BY 3 DESC, 1",
                r => new CardTotal { Company = r.Str(0), Bills = r.Int(1), AmountCents = r.Num(2) }, args);

        // ── GET /api/v1/shifts/current ───────────────────────────────────────
        public static object Current(RequestContext rc)
        {
            var info = rc.Auth();
            using (var conn = Db.Open())
            {
                var shift = conn.Rows(@"
                    SELECT s.id, s.opened_by, s.opened_at, s.opening_cash_cents,
                           COUNT(b.id), COALESCE(SUM(b.net_cents),0)
                    FROM shifts s
                    LEFT JOIN bills b ON b.shift_id=s.id AND b.status IN ('paid','dispensed')
                    WHERE s.opened_by=@u AND s.closed_at IS NULL
                    GROUP BY s.id",
                    r => (object)new
                    {
                        id = r.Int(0), opened_by = r.Int(1), opened_at = r.Str(2), opening_cash_cents = r.Num(3),
                        bills_count = r.Int(4), bills_net_cents = r.Num(5)
                    }, ("@u", info.UserId)).FirstOrDefault();
                return shift ?? new { current = (object)null };
            }
        }
    }
}
