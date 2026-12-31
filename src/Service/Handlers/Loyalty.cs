using System;
using System.Collections.Generic;
using System.Data.SQLite;
using System.Linq;
using Madara.Shared;

namespace Madara.Service.Handlers
{
    /// <summary>
    /// Points (US-23, OQ-103, OQ-104). A customer's points are the sum of loyalty_ledger; customers.loyalty_points is
    /// kept equal to it. Callers hold the BEGIN IMMEDIATE transaction.
    /// </summary>
    internal static class Loyalty
    {
        /// <summary>Cents spent to earn one point; 0 while loyalty is off.</summary>
        internal static long CentsPerPoint(SQLiteConnection conn) => Db.GetIntSetting(conn, "loyalty_cents_per_point", 0);

        internal static long PointValue(SQLiteConnection conn)
            => CentsPerPoint(conn) > 0 ? Db.GetIntSetting(conn, "loyalty_point_value_cents", 0) : 0;

        internal static long Balance(SQLiteConnection conn, int customerId)
            => conn.Long("SELECT COALESCE(SUM(points),0) FROM loyalty_ledger WHERE customer_id=@c", ("@c", customerId));

        internal static void Add(SQLiteConnection conn, int userId, int customerId, string type, long points, long billId, long? noteId = null)
        {
            if (points == 0) return;
            conn.Exec(@"INSERT INTO loyalty_ledger(customer_id,type,points,bill_id,credit_note_id,by_user_id)
                        VALUES(@c,@t,@p,@b,@n,@u)",
                ("@c", customerId), ("@t", type), ("@p", points), ("@b", billId), ("@n", noteId), ("@u", userId));
            conn.Exec("UPDATE customers SET loyalty_points=@p WHERE id=@c", ("@p", Balance(conn, customerId)), ("@c", customerId));
        }

        /// <summary>The discount the points are worth, refusing more than are held or more than the bill.</summary>
        internal static long Redeem(SQLiteConnection conn, CustomerRecord customer, bool wholesale, long points, long gross)
        {
            long value = PointValue(conn);
            if (value <= 0) throw new HttpException(422, "loyalty points are not switched on", "loyalty_off");
            if (customer == null) throw new HttpException(400, "choose the customer whose points are used", "customer_required");
            if (wholesale) throw new HttpException(422, "points are not used on wholesale bills");
            if (points <= 0) throw new HttpException(400, "enter the points to use");
            long held = Balance(conn, customer.Id);
            if (points > held) throw new HttpException(409, $"the customer has only {Math.Max(0, held)} points", "not_enough_points");
            if (points > gross / value) throw new HttpException(422, $"at most {gross / value} points can be used on this bill", "too_many_points");
            return points * value;
        }

        /// <summary>Points for the money paid now (not by pay later) on a retail bill.</summary>
        internal static void Earn(SQLiteConnection conn, int userId, int customerId, long billId, long paidCents)
        {
            long per = CentsPerPoint(conn);
            if (per > 0) Add(conn, userId, customerId, "earn", Math.Max(0, paidCents) / per, billId);
        }

        /// <summary>A cancelled bill gives back every point it used and takes back every point it earned.</summary>
        internal static void Cancel(SQLiteConnection conn, int userId, long billId, long noteId) => Reverse(conn, userId, billId, noteId, 1, 1);

        /// <summary>A return reverses both in proportion to the value of the units returned so far.</summary>
        internal static void Return(SQLiteConnection conn, int userId, long billId, long noteId)
        {
            long gross = conn.Long("SELECT gross_cents FROM bills WHERE id=@b", ("@b", billId));
            long returned = Returned(conn, billId);
            if (gross > 0) Reverse(conn, userId, billId, noteId, Math.Min(returned, gross), gross);
        }

        /// <summary>The value, at the price sold, of the units on the bill's credit notes.</summary>
        private static long Returned(SQLiteConnection conn, long billId)
            => conn.Long(@"SELECT COALESCE(SUM(l.qty * (SELECT MAX(unit_price_cents) FROM bill_lines
                                                        WHERE bill_id=@b AND item_id=l.item_id)),0)
                FROM credit_note_lines l JOIN credit_notes c ON c.id=l.credit_note_id
                WHERE c.original_bill_id=@b AND c.status<>'cancelled'", ("@b", billId));

        /// <summary>
        /// The lines of a return as they are to be credited (OQ-200). Points come back as points (see Return), so on a bill
        /// discounted by points the money for the returned units is their share of what was paid, never the full price.
        /// The running total is rounded down, so a whole return in parts gives back exactly the net. Called before the note
        /// is written. A line that does not divide evenly is split, so that qty x price still adds up to the note's total.
        /// </summary>
        internal static List<CreditLineRequest> LessPoints(SQLiteConnection conn, long billId, List<CreditLineRequest> lines)
        {
            var bill = conn.Rows("SELECT gross_cents, net_cents FROM bills WHERE id=@b AND discount_type='loyalty'",
                r => new { Gross = r.Num(0), Net = r.Num(1) }, ("@b", billId)).FirstOrDefault();
            if (bill == null || bill.Gross <= 0) return lines;

            long before = Math.Min(Returned(conn, billId), bill.Gross);
            long after = Math.Min(bill.Gross, before + lines.Sum(l => l.Qty * conn.Long(
                "SELECT MAX(unit_price_cents) FROM bill_lines WHERE bill_id=@b AND item_id=@i", ("@b", billId), ("@i", l.ItemId))));
            long Money(long value) => (long)((decimal)bill.Net * value / bill.Gross);
            long asked = lines.Sum(l => l.Qty * l.UnitPriceCents);
            long total = Math.Min(asked, Money(after) - Money(before));
            if (total == asked) return lines;

            var result = new List<CreditLineRequest>();
            long seen = 0, given = 0;
            foreach (var l in lines)
            {
                seen += l.Qty * l.UnitPriceCents;
                long amount = (long)((decimal)total * seen / asked) - given;
                given += amount;
                long price = amount / l.Qty;
                int dearer = (int)(amount % l.Qty);
                void Line(int qty, long cents)
                {
                    if (qty > 0) result.Add(new CreditLineRequest { ItemId = l.ItemId, BatchId = l.BatchId, Qty = qty, UnitPriceCents = cents, ReturnStock = l.ReturnStock });
                }
                Line(l.Qty - dearer, price);
                Line(dearer, price + 1);
            }
            return result;
        }

        // rounded down on the running total, so returning a bill piece by piece ends exactly at zero
        private static void Reverse(SQLiteConnection conn, int userId, long billId, long noteId, long part, long whole)
        {
            int customer = (int)conn.Long("SELECT COALESCE(customer_id,0) FROM bills WHERE id=@b", ("@b", billId));
            if (customer == 0) return;
            foreach (var type in new[] { "earn", "redeem" })
            {
                long Sum(string t) => conn.Long("SELECT COALESCE(SUM(points),0) FROM loyalty_ledger WHERE bill_id=@b AND type=@t", ("@b", billId), ("@t", t));
                long original = Sum(type);                              // earned is positive, redeemed negative
                long target = (long)((decimal)original * part / whole);
                long done = -Sum(type + "_reversal");
                Add(conn, userId, customer, type + "_reversal", -(target - done), billId, noteId);
            }
        }
    }
}
