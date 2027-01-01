using System;
using System.Collections.Generic;
using System.Data.SQLite;
using System.Linq;
using Madara.Shared;

namespace Madara.Service.Handlers
{
    /// <summary>
    /// Gross profit (docs/specs/reports.md, "Profit"). Sold lines of bills that were not cancelled, each with its
    /// share of the bill discount and the cost recorded for it at the sale (free units nothing), and the lines returned in the period.
    /// Integer cents throughout. Only owner endpoints may send any of this out.
    /// </summary>
    internal static class Profit
    {
        internal class Line
        {
            public long Bill, Qty, Gross, Net, Cost;
            public string Day;
            public int User, Item;
        }

        /// <summary>
        /// What a returned line takes off: the money refunded, and the cost only of units put back into stock
        /// (a unit refunded but not restocked stays a cost).
        /// </summary>
        internal class Back
        {
            public string Day;
            public int User, Item;
            public long Qty, Refund, Cost;
        }

        /// <param name="from">The FROM and WHERE that pick bills as "b" and their lines as "l".</param>
        internal static List<Line> Sold(SQLiteConnection conn, string from, (string, object)[] p)
        {
            var discounts = new Dictionary<long, long>();
            var lines = conn.Rows($@"SELECT b.id, date(b.paid_at,'localtime'), b.cashier_id, b.gross_cents-b.net_cents,
                                            l.item_id, l.qty, l.line_total_cents, COALESCE(l.cost_cents, l.qty*t.cost_cents)
                                     {from} ORDER BY b.id, l.id",
                r =>
                {
                    discounts[r.GetInt64(0)] = r.Num(3);
                    return new Line { Bill = r.Num(0), Day = r.Str(1), User = r.Int(2), Item = r.Int(4), Qty = r.Num(5), Gross = r.Num(6), Cost = r.Num(7) };
                }, p);
            for (int first = 0, next; first < lines.Count; first = next)
            {
                for (next = first + 1; next < lines.Count && lines[next].Bill == lines[first].Bill; next++) { }
                Share(lines, first, next, discounts[lines[first].Bill]);
            }
            return lines;
        }

        /// <summary>
        /// The bill discount over the bill's lines in proportion to their value, each share rounded down;
        /// the cents left over go to the largest line (the first of them when equal).
        /// </summary>
        private static void Share(List<Line> lines, int first, int next, long discount)
        {
            long total = 0, given = 0;
            int largest = first;
            for (int i = first; i < next; i++)
            {
                total += lines[i].Gross;
                if (lines[i].Gross > lines[largest].Gross) largest = i;
            }
            for (int i = first; i < next; i++)
            {
                long share = total == 0 ? 0 : (long)decimal.Floor((decimal)discount * lines[i].Gross / total);
                lines[i].Net = lines[i].Gross - share;
                given += share;
            }
            lines[largest].Net -= discount - given;
        }

        /// <summary>
        /// Returns by the date of the credit note, filtered as the sales are. The credit note of a cancelled
        /// bill is left out, because its sale is not counted either.
        /// </summary>
        internal static List<Back> Returned(SQLiteConnection conn, (string, object)[] p)
            => conn.Rows(@"
                SELECT date(c.issued_at,'localtime'), COALESCE(b.cashier_id, c.issued_by), l.item_id, l.qty, l.qty*l.unit_price_cents,
                       CASE WHEN l.return_stock=1 THEN COALESCE(l.cost_cents, l.qty*t.cost_cents, 0) ELSE 0 END
                FROM credit_notes c JOIN credit_note_lines l ON l.credit_note_id=c.id
                     LEFT JOIN batches t ON t.id=l.batch_id LEFT JOIN bills b ON b.id=c.original_bill_id
                WHERE c.status<>'cancelled' AND COALESCE(b.status,'')<>'cancelled' AND date(c.issued_at,'localtime') BETWEEN @from AND @to
                  AND (@user=0 OR COALESCE(b.cashier_id, c.issued_by)=@user) AND (@type='' OR b.type=@type)
                  AND (@method='' OR EXISTS(SELECT 1 FROM bill_payments x WHERE x.bill_id=c.original_bill_id AND +x.method=@method))",
                r => new Back { Day = r.Str(0), User = r.Int(1), Item = r.Int(2), Qty = r.Num(3), Refund = r.Num(4), Cost = r.Num(5) }, p);

        /// <summary>Profit over sales in basis points; null when there are no sales to divide by.</summary>
        internal static int? Margin(long sales, long profit)
            => sales <= 0 ? (int?)null : (int)Math.Round((decimal)profit * 10000 / sales, 0, MidpointRounding.AwayFromZero);

        internal static ProfitFigures Figures(IEnumerable<Line> sold, IEnumerable<Back> returned)
        {
            long sales = 0, cost = 0;
            foreach (var l in sold) { sales += l.Net; cost += l.Cost; }
            foreach (var r in returned) { sales -= r.Refund; cost -= r.Cost; }
            return new ProfitFigures { SalesCents = sales, CostCents = cost, ProfitCents = sales - cost, MarginBps = Margin(sales, sales - cost) };
        }
    }
}
