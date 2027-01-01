using System;
using System.Collections.Generic;
using System.Data.SQLite;
using System.Linq;
using Madara.Shared;
using Newtonsoft.Json.Linq;

namespace Madara.Service.Handlers
{
    /// <summary>
    /// "Remove" for records that others point to (deactivated, never deleted), and the owner's reversal of a paid in /
    /// paid out (OQ-386 to OQ-392). The audit rows carry ids and amounts, never a name.
    /// </summary>
    public static class RemovalHandler
    {
        // ── POST /api/v1/items/{id}/deactivate ───────────────────────────────
        public static object Item(RequestContext rc)
        {
            var info = rc.Auth();
            int id = rc.RouteId();
            using (var conn = Db.Open())
            {
                StockAccess.Demand(conn, info);
                Db.WithImmediate(conn, () =>
                {
                    if (!Active(conn, "items", id, "item")) return;
                    if (conn.Long("SELECT COUNT(*) FROM batches WHERE item_id=@id AND (remaining_qty>0 OR damaged_qty>0)", ("@id", id)) > 0)
                        throw new HttpException(409, "this product still has stock; sell, return or adjust it to zero first", "has_stock");
                    if (conn.Long(@"SELECT COUNT(*) FROM purchase_order_lines l JOIN purchase_orders o ON o.id=l.po_id
                                    WHERE l.item_id=@id AND o.status IN ('draft','sent','part_received')", ("@id", id)) > 0)
                        throw new HttpException(409, "this product is on an open purchase order; cancel or close the order first", "order_open");
                    if (conn.Long(@"SELECT COUNT(*) FROM grn_lines l JOIN grns g ON g.id=l.grn_id
                                    WHERE l.item_id=@id AND g.status='pending'", ("@id", id)) > 0)
                        throw new HttpException(409, "this product is on goods received not yet confirmed", "grn_pending");
                    conn.Exec("UPDATE items SET active=0, removed_at=strftime('%Y-%m-%dT%H:%M:%fZ','now'), updated_at=strftime('%Y-%m-%dT%H:%M:%fZ','now') WHERE id=@id", ("@id", id));
                    Audit.Write(conn, info.UserId, "item_deactivate", "item", id);
                });
                return new { id };
            }
        }

        // ── POST /api/v1/customers/{id}/deactivate ───────────────────────────
        public static object Customer(RequestContext rc)
        {
            var info = rc.Auth("owner");
            int id = rc.RouteId();
            using (var conn = Db.Open())
            {
                Db.WithImmediate(conn, () =>
                {
                    if (!Active(conn, "customers", id, "customer")) return;
                    if (CustomerCredit.Balance(conn, id) != 0)
                        throw new HttpException(409, "money is still owed on this account; settle it first", "balance_open");
                    if (conn.Long("SELECT COUNT(*) FROM slips WHERE customer_id=@id AND status='open'", ("@id", id)) > 0)
                        throw new HttpException(409, "a slip of this customer is waiting to be paid", "slip_open");
                    // pay later goes off with the customer (limit kept), so no way of bringing them back lends again by itself
                    conn.Exec("UPDATE customers SET active=0, credit_allowed=0 WHERE id=@id", ("@id", id));
                    Audit.Write(conn, info.UserId, "customer_deactivate", "customer", id);
                });
                return new { id };
            }
        }

        // ── POST /api/v1/users/{id}/deactivate ───────────────────────────────
        public static object User(RequestContext rc)
        {
            var info = rc.Auth("owner");
            int id = rc.RouteId();
            if (id == info.UserId) throw new HttpException(409, "you cannot remove yourself", "self");
            using (var conn = Db.Open())
            {
                Db.WithImmediate(conn, () =>
                {
                    if (!Active(conn, "users", id, "user")) return;
                    if (conn.Long("SELECT COUNT(*) FROM shifts WHERE opened_by=@id AND closed_at IS NULL", ("@id", id)) > 0)
                        throw new HttpException(409, "this user has a shift open; close it first", "shift_open");
                    conn.Exec("UPDATE users SET active=0 WHERE id=@id", ("@id", id));
                    if (conn.Long("SELECT COUNT(*) FROM users WHERE role='owner' AND active=1") == 0)
                        throw new HttpException(422, "there must be at least one active owner", "last_owner");
                    Audit.Write(conn, info.UserId, "user_deactivate", "user", id);
                });
                TokenStore.RevokeUser(id);
                OwnerKeys.Current.Remove(id);
                return new { id };
            }
        }

        /// <summary>True while the record is in use; one already removed is left alone, so a repeat is not an error.</summary>
        private static bool Active(SQLiteConnection conn, string table, int id, string what)
        {
            var active = conn.Scalar($"SELECT active FROM {table} WHERE id=@id", ("@id", id))
                         ?? throw new HttpException(404, what + " not found");
            return Convert.ToInt64(active) == 1;
        }

        // ── POST /api/v1/quotations/{id}/remove ──────────────────────────────
        public static object Quotation(RequestContext rc)
        {
            var info = rc.Auth("assistant", "preparer", "cashier", "owner");      // whoever may make one
            int id = rc.RouteId();
            using (var conn = Db.Open())
            {
                Db.WithImmediate(conn, () =>
                {
                    var found = conn.Rows("SELECT quote_no, total_cents, removed_at FROM quotations WHERE id=@id",
                        r => new { No = r.Str(0), Total = r.Num(1), Removed = r.Str(2) != null }, ("@id", id)).FirstOrDefault()
                        ?? throw new HttpException(404, "quotation not found");
                    if (found.Removed) return;
                    // marked, not deleted: its number is printed on paper and must never be given out again
                    conn.Exec("UPDATE quotations SET removed_at=strftime('%Y-%m-%dT%H:%M:%fZ','now'), removed_by=@u WHERE id=@id",
                        ("@u", info.UserId), ("@id", id));
                    Audit.Write(conn, info.UserId, "quotation_remove", "quotation", id, after: new { quote_no = found.No, total_cents = found.Total });
                });
                return new { id };
            }
        }

        // ── GET /api/v1/cash-movements ───────────────────────────────────────
        public static object OpenMovements(RequestContext rc)
        {
            rc.Auth("owner");
            using (var conn = Db.Open())
            {
                var rows = conn.Rows(@"SELECT m.id, m.shift_id, u.display_name, m.type, m.reason, m.at, m.amount_cents
                                       FROM shifts s JOIN cash_movements m ON m.shift_id=s.id JOIN users u ON u.id=s.opened_by
                                       WHERE s.closed_at IS NULL AND m.reverses_id IS NULL
                                         AND m.id NOT IN (SELECT reverses_id FROM cash_movements WHERE reverses_id IS NOT NULL)
                                       ORDER BY m.id DESC",
                    r => new OpenCashMovement
                    {
                        Id = r.Int(0), ShiftId = r.Int(1), Cashier = r.Str(2), Type = r.Str(3), Reason = r.Str(4), At = r.Str(5), AmountCents = r.Num(6)
                    });
                var typed = rows.Select(m => m.ShiftId).Distinct().SelectMany(shift => TypedByHand(conn, shift)).ToList();
                return new OpenCashMovementList { Movements = rows.Where(m => typed.Contains(m.Id)).ToList() };
            }
        }

        /// <summary>
        /// The movements of a shift that were entered on the Paid in / out form. The others (cash refunds, pay later
        /// money, reversed payments) belong to another record and are undone there, never on the drawer alone.
        /// </summary>
        private static List<int> TypedByHand(SQLiteConnection conn, long shiftId)
            => conn.Rows("SELECT new_json FROM audit_log WHERE entity_type='shift' AND entity_id=@s AND action='cash_movement'",
                   r => (int?)JObject.Parse(r.Str(0))["id"], ("@s", shiftId)).Where(id => id != null).Select(id => id.Value).ToList();

        // ── POST /api/v1/cash-movements/{id}/reverse ─────────────────────────
        public static object ReverseMovement(RequestContext rc)
        {
            var info = rc.Auth("owner");
            int id = rc.RouteId();
            var req = rc.Required<CashReverseRequest>();
            string reason = req.Reason?.Trim() ?? "";
            if (reason == "") throw new HttpException(400, "reason required");
            if (reason.Length > 100) throw new HttpException(400, "the reason is too long");
            string requestId = Audit.RequestId(req.RequestId);

            using (var conn = Db.Open())
            {
                long made = 0;
                string savedAt = null;
                Db.WithImmediate(conn, () =>
                {
                    // checked first: a retry must succeed even if the shift has been closed since
                    var earlier = Audit.Earlier(conn, "cash_movement_reverse", "shift", requestId);
                    if (earlier != null)
                    {
                        var (_, user, after, at) = earlier.Value;
                        if (user != info.UserId || (int)after["reversed_id"] != id || (string)after["reason"] != reason)
                            throw new HttpException(409, "request_id was already used for another reversal", "request_reused");
                        made = (long)after["id"];
                        savedAt = at;
                        return;
                    }
                    var m = conn.Rows(@"SELECT m.shift_id, m.type, m.amount_cents, m.reverses_id, s.closed_at
                                        FROM cash_movements m JOIN shifts s ON s.id=m.shift_id WHERE m.id=@id",
                        r => new { Shift = r.Num(0), Type = r.Str(1), Cents = r.Num(2), IsReversal = !r.IsDBNull(3), Closed = !r.IsDBNull(4) },
                        ("@id", id)).FirstOrDefault() ?? throw new HttpException(404, "cash movement not found");
                    if (m.IsReversal || !TypedByHand(conn, m.Shift).Contains(id))
                        throw new HttpException(409, "only a paid in or paid out typed on this form can be reversed", "not_reversible");
                    if (conn.Long("SELECT COUNT(*) FROM cash_movements WHERE reverses_id=@id", ("@id", id)) > 0)
                        throw new HttpException(409, "this was already reversed", "already_reversed");
                    if (m.Closed)
                        throw new HttpException(409, "that shift is closed and its cash was counted; it cannot be changed", "shift_closed");

                    // the opposite way, so the drawer is expected to hold what it held before
                    made = conn.Insert("INSERT INTO cash_movements(shift_id,type,amount_cents,reason,by_user_id,reverses_id) VALUES(@s,@t,@a,@r,@u,@v)",
                        ("@s", m.Shift), ("@t", m.Type == "paid_in" ? "paid_out" : "paid_in"), ("@a", m.Cents),
                        ("@r", "Reversal: " + reason), ("@u", info.UserId), ("@v", id));
                    Audit.Write(conn, info.UserId, "cash_movement_reverse", "shift", m.Shift,
                        after: new { id = made, reversed_id = id, type = m.Type, amount_cents = m.Cents, reason }, requestId: requestId);
                });
                return new { id = made, already_saved_at = savedAt };
            }
        }
    }
}
