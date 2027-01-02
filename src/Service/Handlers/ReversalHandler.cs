using System;
using System.Collections.Generic;
using System.Data.SQLite;
using System.Linq;
using Madara.Shared;

namespace Madara.Service.Handlers
{
    /// <summary>
    /// Undoing money entered by mistake (OQ-228): owner only, with a reason. The payment, deposit or cheque is never
    /// changed or erased; a row in reversals takes its effect out of the balances, inside one BEGIN IMMEDIATE.
    /// </summary>
    public static class ReversalHandler
    {
        /// <summary>The ids of one kind that were reversed, for "AND x.id NOT IN" in the balance queries.</summary>
        internal static string Ids(string kind) => $"(SELECT source_id FROM reversals WHERE kind='{kind}')";

        internal static string Reason(RequestContext rc)
        {
            string reason = rc.Required<CancelRequest>().Reason?.Trim() ?? "";
            if (reason == "") throw new HttpException(400, "reason required");
            if (reason.Length > 100) throw new HttpException(400, "the reason is too long");
            return reason;
        }

        // ── POST /api/v1/supplier-payments/{id}/reverse ──────────────────────
        public static object SupplierPayment(RequestContext rc) => Run(rc, SupplierPayment);

        // ── POST /api/v1/customer-payments/{id}/reverse ──────────────────────
        public static object CustomerPayment(RequestContext rc) => Run(rc, CustomerPayment);

        // ── POST /api/v1/bank-deposits/{id}/reverse ──────────────────────────
        public static object Deposit(RequestContext rc) => Run(rc, Deposit);

        // ── POST /api/v1/cheques/{id}/reverse ────────────────────────────────
        public static object Cheque(RequestContext rc) => Run(rc, Cheque);

        private static object Run(RequestContext rc, Action<SQLiteConnection, int, long, string> reverse)
        {
            var info = rc.Auth("owner");
            long id = rc.RouteId();
            string reason = Reason(rc);
            using (var conn = Db.Open())
            {
                Db.WithImmediate(conn, () => reverse(conn, info.UserId, id, reason));
                return new { id };
            }
        }

        private static void Record(SQLiteConnection conn, int user, string kind, long id, string reason, object details)
        {
            if (conn.Long("SELECT COUNT(*) FROM reversals WHERE kind=@k AND source_id=@s", ("@k", kind), ("@s", id)) > 0)
                throw new HttpException(409, "this was already reversed", "already_reversed");
            conn.Exec("INSERT INTO reversals(kind,source_id,reason,reversed_by) VALUES(@k,@s,@r,@u)", ("@k", kind), ("@s", id), ("@r", reason), ("@u", user));
            Audit.Write(conn, user, kind + "_reverse", kind, id, after: new { reason, details });
        }

        /// <summary>A cheque still waiting is cancelled with its payment. One already banked means the money moved.</summary>
        private static void DropCheque(SQLiteConnection conn, int user, string source, long id)
        {
            var cheque = conn.Rows("SELECT id, status FROM cheques WHERE source_type=@t AND source_id=@s",
                r => new { Id = r.Num(0), Status = r.Str(1) }, ("@t", source), ("@s", id)).FirstOrDefault();
            if (cheque == null) return;
            if (cheque.Status == "deposited" || cheque.Status == "cleared")
                throw new HttpException(409, "its cheque is already banked; reverse the deposit first, or it was not a mistake", "cheque_banked");
            // a bounced cheque stays bounced: its deposit total is worked out from that
            if (cheque.Status == "pending")
                conn.Exec("UPDATE cheques SET status='cancelled', closed_on=@d, closed_by=@u WHERE id=@id", ("@d", Db.Today), ("@u", user), ("@id", cheque.Id));
        }

        private static void SupplierPayment(SQLiteConnection conn, int user, long id, string reason)
        {
            var payment = conn.Rows(@"SELECT p.supplier_id, p.amount_cents, p.method, s.active FROM supplier_payments p
                                      JOIN suppliers s ON s.id=p.supplier_id WHERE p.id=@id",
                r => new { Supplier = r.Num(0), Cents = r.Num(1), Method = r.Str(2), Active = r.Num(3) == 1 }, ("@id", id)).FirstOrDefault()
                ?? throw new HttpException(404, "payment not found");
            if (!payment.Active) throw new HttpException(409, "this supplier was removed; add it again first", "supplier_removed");
            // as for a paid in / out: cash out of a drawer already counted stays as it was counted (OQ-442)
            if (conn.Long("SELECT COUNT(*) FROM supplier_payments p JOIN shifts s ON s.id=p.shift_id WHERE p.id=@id AND s.closed_at IS NOT NULL", ("@id", id)) > 0)
                throw new HttpException(409, "that shift is closed and its cash was counted; it cannot be changed", "shift_closed");
            DropCheque(conn, user, "supplier_payment", id);
            Record(conn, user, "supplier_payment", id, reason, new { supplier_id = payment.Supplier, amount_cents = payment.Cents, method = payment.Method });
        }

        private static void CustomerPayment(SQLiteConnection conn, int user, long id, string reason)
        {
            var payment = conn.Rows("SELECT customer_id, amount_cents, method, shift_id FROM customer_payments WHERE id=@id",
                r => new { Customer = r.Int(0), Cents = r.Num(1), Method = r.Str(2), Shift = r.Num(3) }, ("@id", id)).FirstOrDefault()
                ?? throw new HttpException(404, "payment not found");
            DropCheque(conn, user, "customer_payment", id);
            Record(conn, user, "customer_payment", id, reason, new { customer_id = payment.Customer, amount_cents = payment.Cents, method = payment.Method });
            // the debt comes back as a 'cancel' line that names the payment
            CustomerCredit.Add(conn, user, payment.Customer, "cancel", payment.Cents, paymentId: id);
            // cash of a shift still open leaves its expected drawer again; a closed shift was counted as it was
            if (payment.Method == "cash" && conn.Long("SELECT COUNT(*) FROM shifts WHERE id=@s AND closed_at IS NULL", ("@s", payment.Shift)) == 1)
                conn.Exec("INSERT INTO cash_movements(shift_id,type,amount_cents,reason,by_user_id) VALUES(@s,'paid_out',@a,@r,@u)",
                    ("@s", payment.Shift), ("@a", payment.Cents), ("@r", $"Reversal of CP{id:D6}"), ("@u", user));
        }

        /// <summary>
        /// A cheque that was not paid (OQ-151): what it had paid off is owed again, by a reversal record. Returns whose
        /// account moved: supplier, customer, or none / no_account / bill_cancelled when there is nothing to move.
        /// The caller holds the write transaction and marks the cheque itself.
        /// </summary>
        internal static string NotPaid(SQLiteConnection conn, int user, long chequeId, string reason)
        {
            var cheque = conn.Rows("SELECT source_type, source_id FROM cheques WHERE id=@id",
                r => new { Source = r.Str(0), SourceId = r.Num(1) }, ("@id", chequeId)).First();
            string why = "Cheque not paid - " + reason;
            if (cheque.Source == "supplier_payment")
            {
                var p = conn.Rows("SELECT supplier_id, amount_cents FROM supplier_payments WHERE id=@id",
                    r => new { Supplier = r.Num(0), Cents = r.Num(1) }, ("@id", cheque.SourceId)).First();
                Record(conn, user, "supplier_payment", cheque.SourceId, why, new { supplier_id = p.Supplier, amount_cents = p.Cents, cheque_id = chequeId });
                return "supplier";
            }
            if (cheque.Source == "customer_payment")
            {
                var p = conn.Rows("SELECT customer_id, amount_cents FROM customer_payments WHERE id=@id",
                    r => new { Customer = r.Int(0), Cents = r.Num(1) }, ("@id", cheque.SourceId)).First();
                Record(conn, user, "customer_payment", cheque.SourceId, why, new { customer_id = p.Customer, amount_cents = p.Cents, cheque_id = chequeId });
                CustomerCredit.Add(conn, user, p.Customer, "cancel", p.Cents, paymentId: cheque.SourceId);
                return "customer";
            }
            if (cheque.Source != "bill_payment") return "none";
            var bill = conn.Rows(@"SELECT b.id, COALESCE(b.customer_id,0), b.status, p.amount_cents
                                   FROM bill_payments p JOIN bills b ON b.id=p.bill_id WHERE p.id=@id",
                r => new { Id = r.Num(0), Customer = r.Int(1), Status = r.Str(2), Cents = r.Num(3) }, ("@id", cheque.SourceId)).First();
            Record(conn, user, "cheque", chequeId, why, new { bill_id = bill.Id, amount_cents = bill.Cents });
            if (bill.Status == "cancelled") return "bill_cancelled";
            if (bill.Customer == 0) return "no_account";
            CustomerCredit.Add(conn, user, bill.Customer, "cancel", bill.Cents, billId: bill.Id);
            return "customer";
        }

        private static void Deposit(SQLiteConnection conn, int user, long id, string reason)
        {
            var deposit = conn.Rows("SELECT account_id, amount_cents, method FROM bank_deposits WHERE id=@id",
                r => new { Account = r.Num(0), Cents = r.Num(1), Method = r.Str(2) }, ("@id", id)).FirstOrDefault()
                ?? throw new HttpException(404, "deposit not found");
            if (conn.Long("SELECT COUNT(*) FROM cheques WHERE deposit_id=@id AND status<>'deposited'", ("@id", id)) > 0)
                throw new HttpException(409, "a cheque of this deposit has cleared or bounced, so it did reach the bank", "cheque_moved");
            var cheques = conn.Rows("SELECT id FROM cheques WHERE deposit_id=@id", r => r.Num(0), ("@id", id));
            Record(conn, user, "bank_deposit", id, reason, new { account_id = deposit.Account, amount_cents = deposit.Cents, method = deposit.Method, cheque_ids = cheques });
            conn.Exec("UPDATE cheques SET status='pending', deposit_id=NULL, deposited_on=NULL, deposited_by=NULL WHERE deposit_id=@id", ("@id", id));
        }

        private static void Cheque(SQLiteConnection conn, int user, long id, string reason)
        {
            var cheque = conn.Rows("SELECT source_type, source_id, status, deposit_id, amount_cents FROM cheques WHERE id=@id",
                r => new { Source = r.Str(0), SourceId = r.Num(1), Status = r.Str(2), Deposit = r.Num(3), Cents = r.Num(4) }, ("@id", id)).FirstOrDefault()
                ?? throw new HttpException(404, "cheque not found");
            // a cheque that came with a payment is undone with that payment
            if (cheque.Source == "supplier_payment") SupplierPayment(conn, user, cheque.SourceId, reason);
            else if (cheque.Source == "customer_payment") CustomerPayment(conn, user, cheque.SourceId, reason);
            else if (cheque.Source != "manual") throw new HttpException(409, "this cheque paid a bill; cancel the bill instead", "bill_cheque");
            else
            {
                if (conn.Long("SELECT COUNT(*) FROM bank_deposits WHERE id=@d AND id NOT IN " + Ids("bank_deposit"), ("@d", cheque.Deposit)) > 0)
                    throw new HttpException(409, "reverse the deposit it is in first", "cheque_banked");
                Record(conn, user, "cheque", id, reason, new { amount_cents = cheque.Cents, status = cheque.Status });
                conn.Exec("UPDATE cheques SET status='cancelled', closed_on=@d, closed_by=@u WHERE id=@id", ("@d", Db.Today), ("@u", user), ("@id", id));
            }
        }
    }
}
