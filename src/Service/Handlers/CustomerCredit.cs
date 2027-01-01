using System;
using System.Data.SQLite;
using Madara.Shared;

namespace Madara.Service.Handlers
{
    /// <summary>
    /// The pay later account. What a customer owes is the sum of customer_ledger and nothing else. Every caller holds
    /// the BEGIN IMMEDIATE transaction, so two counters cannot take the same customer over the limit.
    /// </summary>
    internal static class CustomerCredit
    {
        internal static long Balance(SQLiteConnection conn, int customerId)
            => conn.Long("SELECT COALESCE(SUM(amount_cents),0) FROM customer_ledger WHERE customer_id=@c", ("@c", customerId));

        internal static void Add(SQLiteConnection conn, int userId, int customerId, string type, long cents,
                                 long? billId = null, long? paymentId = null, long? creditNoteId = null)
            => conn.Exec(@"INSERT INTO customer_ledger(customer_id,type,amount_cents,bill_id,payment_id,credit_note_id,by_user_id)
                           VALUES(@c,@t,@a,@b,@p,@n,@u)",
                ("@c", customerId), ("@t", type), ("@a", cents), ("@b", billId), ("@p", paymentId), ("@n", creditNoteId), ("@u", userId));

        /// <summary>Refuses a pay later part that has no account, or would pass the limit (US-24).</summary>
        internal static void Require(SQLiteConnection conn, CustomerRecord customer, long cents, long change)
        {
            if (customer == null) throw new HttpException(400, "choose the customer for pay later", "customer_required");
            if (!customer.CreditAllowed) throw new HttpException(400, "pay later is not allowed for this customer", "credit_not_allowed");
            if (change > 0) throw new HttpException(422, "pay later cannot be more than what is still due", "overpaid");
            long balance = Balance(conn, customer.Id);
            if (checked(balance + cents) > customer.LimitCents)
                throw new HttpException(409,
                    $"over the pay later limit: owes Rs {Money.Format(balance)}, limit Rs {Money.Format(customer.LimitCents)}", "credit_limit");
        }

        /// <summary>
        /// Takes a cancelled bill's pay later part off the account, but not below zero: what was already settled stays
        /// as value on the credit note (OQ-133). Returns what was taken off.
        /// </summary>
        internal static long Cancel(SQLiteConnection conn, int userId, long billId, long creditNoteId)
        {
            int customer = (int)conn.Long("SELECT COALESCE(customer_id,0) FROM bills WHERE id=@b", ("@b", billId));
            if (customer == 0) return 0;
            long credit = conn.Long("SELECT COALESCE(SUM(amount_cents),0) FROM bill_payments WHERE bill_id=@b AND method='credit'", ("@b", billId));
            // and a cheque of this bill that was not paid, which is owed on the account too (OQ-151)
            credit += conn.Long(@"SELECT COALESCE(SUM(amount_cents),0) FROM customer_ledger
                                  WHERE bill_id=@b AND type='cancel' AND amount_cents>0 AND credit_note_id IS NULL", ("@b", billId));
            long off = Math.Min(credit, Math.Max(0, Balance(conn, customer)));
            if (off > 0) Add(conn, userId, customer, "cancel", -off, billId: billId, creditNoteId: creditNoteId);
            return off;
        }

        /// <summary>What has been taken off an account against this credit note.</summary>
        internal static long Applied(SQLiteConnection conn, long creditNoteId)
            => -conn.Long("SELECT COALESCE(SUM(amount_cents),0) FROM customer_ledger WHERE credit_note_id=@n", ("@n", creditNoteId));

        /// <summary>
        /// The most of a note that can go to the account: its balance, what the customer owes, and never more over all
        /// the bill's notes than the bill was worth.
        /// </summary>
        internal static long CanApply(SQLiteConnection conn, CreditNoteDetail note, long billId)
        {
            if (note.Status == "cancelled") return 0;
            int customer = (int)conn.Long(@"SELECT COALESCE(customer_id,0) FROM bills b WHERE id=@b
                AND EXISTS(SELECT 1 FROM bill_payments WHERE bill_id=b.id AND method='credit')", ("@b", billId));
            if (customer == 0) return 0;
            long used = conn.Long(@"SELECT COALESCE((SELECT SUM(m.amount_cents) FROM cash_movements m JOIN credit_notes c ON c.id=m.credit_note_id
                                                      WHERE c.original_bill_id=@b),0)
                                           - COALESCE((SELECT SUM(l.amount_cents) FROM customer_ledger l JOIN credit_notes c ON c.id=l.credit_note_id
                                                      WHERE c.original_bill_id=@b),0)", ("@b", billId));
            long left = conn.Long("SELECT net_cents FROM bills WHERE id=@b", ("@b", billId)) - used;
            return Math.Max(0, Math.Min(Math.Min(note.BalanceCents, Balance(conn, customer)), left));
        }
    }
}
