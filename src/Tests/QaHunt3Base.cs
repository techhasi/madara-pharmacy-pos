using System;
using System.Collections.Generic;
using System.Data.SQLite;
using System.Linq;
using Madara.Service;
using Newtonsoft.Json.Linq;
using Xunit;

namespace Madara.Tests
{
    /// <summary>Shared checks of hunt 3: what must be true of the database whatever was done to it.</summary>
    internal static class Hunt3
    {
        /// <summary>Each query lists the rows that break a rule; all must come back empty.</summary>
        private static readonly (string Rule, string Sql)[] Rules =
        {
            ("stock below zero", "SELECT id FROM batches WHERE remaining_qty<0 OR damaged_qty<0 OR free_qty<0 OR free_qty>remaining_qty"),
            ("more reserved than is there", @"SELECT b.id FROM batches b WHERE b.remaining_qty <
                (SELECT COALESCE(SUM(qty),0) FROM stock_reservations WHERE batch_id=b.id AND released_at IS NULL)"),
            ("stock held by a slip that is not open", @"SELECT r.id FROM stock_reservations r JOIN slips s ON s.id=r.slip_id
                WHERE r.released_at IS NULL AND s.status<>'open'"),
            ("stock does not add up from its movements", @"SELECT b.id FROM batches b WHERE b.remaining_qty <> b.received_qty
                - (SELECT COALESCE(SUM(qty),0) FROM bill_lines WHERE batch_id=b.id)
                + (SELECT COALESCE(SUM(qty),0) FROM credit_note_lines WHERE batch_id=b.id AND return_stock=1)
                + (SELECT COALESCE(SUM(qty_change),0) FROM stock_adjustments WHERE batch_id=b.id)
                - (SELECT COALESCE(SUM(qty),0) FROM supplier_return_lines WHERE batch_id=b.id AND from_damaged=0)"),
            ("damaged stock does not add up", @"SELECT b.id FROM batches b WHERE b.damaged_qty <>
                  (SELECT COALESCE(SUM(damaged_change),0) FROM stock_adjustments WHERE batch_id=b.id)
                - (SELECT COALESCE(SUM(qty),0) FROM supplier_return_lines WHERE batch_id=b.id AND from_damaged=1)"),
            ("bill totals", @"SELECT b.id FROM bills b WHERE
                   b.gross_cents <> (SELECT COALESCE(SUM(line_total_cents),0) FROM bill_lines WHERE bill_id=b.id)
                OR b.paid_cents <> (SELECT COALESCE(SUM(amount_cents),0) FROM bill_payments WHERE bill_id=b.id)
                OR b.change_cents <> b.paid_cents - b.net_cents OR b.net_cents > b.gross_cents
                OR NOT EXISTS(SELECT 1 FROM bill_lines WHERE bill_id=b.id)
                OR b.change_cents > (SELECT COALESCE(SUM(amount_cents),0) FROM bill_payments WHERE bill_id=b.id AND method='cash')"),
            ("line totals", "SELECT id FROM bill_lines WHERE line_total_cents <> qty*unit_price_cents"),
            ("one slip billed twice", "SELECT slip_id FROM bills GROUP BY slip_id HAVING COUNT(*)>1"),
            ("order numbers repeat or skip", "SELECT order_date FROM bills GROUP BY order_date HAVING COUNT(*)<>MAX(order_no) OR COUNT(DISTINCT order_no)<>COUNT(*)"),
            ("more returned than sold", @"SELECT c.original_bill_id, l.item_id FROM credit_note_lines l JOIN credit_notes c ON c.id=l.credit_note_id
                WHERE c.original_bill_id IS NOT NULL AND c.status<>'cancelled' GROUP BY 1,2
                HAVING SUM(l.qty) > (SELECT COALESCE(SUM(qty),0) FROM bill_lines WHERE bill_id=c.original_bill_id AND item_id=l.item_id)"),
            // an ordinary discount is not taken off a return yet (OQ-98), so those bills are left out
            ("notes of a bill are worth more than the bill", @"SELECT b.id FROM bills b WHERE b.discount_type IN ('none','loyalty') AND b.net_cents <
                (SELECT COALESCE(SUM(total_cents),0) FROM credit_notes WHERE original_bill_id=b.id AND status<>'cancelled')"),
            ("note paid out more than it is worth", @"SELECT n.id FROM credit_notes n WHERE n.total_cents <
                  (SELECT COALESCE(SUM(amount_cents),0) FROM cash_movements WHERE credit_note_id=n.id)
                - (SELECT COALESCE(SUM(amount_cents),0) FROM customer_ledger WHERE credit_note_id=n.id)"),
            ("more cash back than the bill took", @"SELECT b.id FROM bills b WHERE
                (SELECT COALESCE(SUM(m.amount_cents),0) FROM cash_movements m JOIN credit_notes c ON c.id=m.credit_note_id WHERE c.original_bill_id=b.id)
                > MAX(0, (SELECT COALESCE(SUM(amount_cents),0) FROM bill_payments WHERE bill_id=b.id AND method NOT IN ('credit','card')) - b.change_cents)"),
            ("cash and account together give back more than the net", @"SELECT b.id FROM bills b WHERE b.net_cents <
                  (SELECT COALESCE(SUM(m.amount_cents),0) FROM cash_movements m JOIN credit_notes c ON c.id=m.credit_note_id WHERE c.original_bill_id=b.id)
                - (SELECT COALESCE(SUM(l.amount_cents),0) FROM customer_ledger l JOIN credit_notes c ON c.id=l.credit_note_id WHERE c.original_bill_id=b.id)"),
            ("customer owes less than nothing", "SELECT customer_id FROM customer_ledger GROUP BY customer_id HAVING SUM(amount_cents)<0"),
            ("pay later bill not on the account", @"SELECT p.bill_id FROM bill_payments p JOIN bills b ON b.id=p.bill_id
                WHERE p.method='credit' AND b.customer_id IS NOT NULL GROUP BY p.bill_id HAVING SUM(p.amount_cents) <>
                (SELECT COALESCE(SUM(amount_cents),0) FROM customer_ledger WHERE bill_id=p.bill_id AND type='bill')"),
            ("settlement not on the account exactly once", @"SELECT p.id FROM customer_payments p WHERE -p.amount_cents <>
                (SELECT COALESCE(SUM(amount_cents),0) FROM customer_ledger WHERE payment_id=p.id)"),
            ("cash settlements and drawer disagree", @"SELECT 1 WHERE
                (SELECT COALESCE(SUM(amount_cents),0) FROM customer_payments WHERE method='cash') <>
                (SELECT COALESCE(SUM(amount_cents),0) FROM cash_movements WHERE reason LIKE 'Pay later settlement %')"),
            ("points not equal to their ledger", @"SELECT c.id FROM customers c WHERE c.loyalty_points <>
                (SELECT COALESCE(SUM(points),0) FROM loyalty_ledger WHERE customer_id=c.id)"),
            ("points of a bill reversed past what it had", @"SELECT bill_id, substr(type,1,4) FROM loyalty_ledger GROUP BY 1,2
                HAVING ABS(SUM(CASE WHEN type LIKE '%reversal' THEN points ELSE 0 END)) > ABS(SUM(CASE WHEN type LIKE '%reversal' THEN 0 ELSE points END))"),
            ("invoice paid more than its value", @"SELECT g.id FROM grns g WHERE g.invoice_total_cents <
                (SELECT COALESCE(SUM(amount_cents),0) FROM supplier_payment_allocations WHERE grn_id=g.id)"),
            ("payment set against more than it is", @"SELECT p.id FROM supplier_payments p WHERE p.amount_cents <
                (SELECT COALESCE(SUM(amount_cents),0) FROM supplier_payment_allocations WHERE payment_id=p.id)"),
            ("shift expected cash", @"SELECT s.id FROM shifts s WHERE s.closed_at IS NOT NULL AND (s.expected_cash_cents <>
                  s.opening_cash_cents
                + (SELECT COALESCE(SUM(p.amount_cents),0) FROM bill_payments p JOIN bills b ON b.id=p.bill_id WHERE b.shift_id=s.id AND p.method='cash')
                - (SELECT COALESCE(SUM(change_cents),0) FROM bills WHERE shift_id=s.id)
                + (SELECT COALESCE(SUM(CASE type WHEN 'paid_in' THEN amount_cents ELSE -amount_cents END),0) FROM cash_movements WHERE shift_id=s.id)
                OR s.variance_cents <> s.counted_cash_cents - s.expected_cash_cents)"),
        };

        public static List<string> Broken(SQLiteConnection conn)
        {
            var broken = Rules.Where(r => conn.Rows(r.Sql, x => x.Num(0)).Count > 0)
                .Select(r => r.Rule + " " + string.Join(",", conn.Rows(r.Sql, x => x.Num(0)).Take(5))).ToList();
            if (conn.Text("PRAGMA integrity_check") != "ok") broken.Add("integrity_check");
            if (conn.Rows("PRAGMA foreign_key_check", x => x.Str(0)).Count > 0) broken.Add("foreign_key_check");
            return broken;
        }

        public static void AssertSound(TestService t, string when = "")
            => t.Sql(c => { var broken = Broken(c); Assert.True(broken.Count == 0, when + ": " + string.Join("; ", broken)); return 0; });

        public static List<string> Tables(SQLiteConnection conn)
            => conn.Rows("SELECT name FROM sqlite_master WHERE type='table' AND name NOT LIKE 'sqlite!_%' ESCAPE '!' AND name<>'fuse' ORDER BY name", r => r.Str(0));

        /// <summary>Every row of every table, as text.</summary>
        public static List<string> Dump(SQLiteConnection conn)
        {
            var rows = new List<string>();
            foreach (var table in Tables(conn))
                rows.AddRange(conn.Rows($"SELECT * FROM \"{table}\"", r =>
                {
                    var cells = new string[r.FieldCount];
                    for (int i = 0; i < r.FieldCount; i++)
                        cells[i] = r.GetName(i) + "=" + (r.IsDBNull(i) ? "null" : r.GetValue(i) is byte[] b ? Convert.ToBase64String(b) : r.Str(i));
                    return table + "|" + string.Join("|", cells);
                }).OrderBy(x => x, StringComparer.Ordinal));
            return rows;
        }

        /// <summary>A second seller, with a PIN of 9999.</summary>
        public static Session Seller(TestService t, Session owner, string name, string role = "cashier")
        {
            owner.Ok("users", new { username = name, pin = "9999", role });
            return t.Login(name, "ST-" + name, "9999");
        }

        public static JObject Customer(Session owner, string name, long limit = 0, string phone = null)
        {
            var made = owner.Ok("customers", new { name, phone, consent_history = true });
            if (limit > 0)
            {
                var r = owner.Send("PUT", "/api/v1/customers/" + made["id"], new { credit_allowed = true, credit_limit_cents = limit });
                Assert.Equal(200, r.Status);
            }
            return made;
        }
    }
}
