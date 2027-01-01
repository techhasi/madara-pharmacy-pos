using System;
using System.Collections.Generic;
using System.Data.SQLite;
using Madara.Service;
using Madara.Service.Handlers;

namespace Madara.Tests
{
    /// <summary>
    /// The sold lines as the reports read them before QP-13: one query joining bills, lines and batches, and the bill
    /// discount shared over them. Kept here, apart from the service, as what its figures must still equal.
    /// </summary>
    internal static class OldProfit
    {
        internal static List<Profit.Line> Sold(SQLiteConnection conn, (string, object)[] p)
        {
            var discounts = new Dictionary<long, long>();
            var lines = conn.Rows($@"SELECT b.id, date(b.paid_at,'localtime'), b.cashier_id, b.gross_cents-b.net_cents,
                                            l.item_id, l.qty, l.line_total_cents, COALESCE(l.cost_cents, l.qty*t.cost_cents)
                                     FROM bills b CROSS JOIN bill_lines l ON l.bill_id=b.id JOIN batches t ON t.id=l.batch_id
                                     WHERE b.status<>'cancelled' AND {SalesReportHandler.Filtered} ORDER BY b.id, l.id",
                r =>
                {
                    discounts[r.GetInt64(0)] = r.Num(3);
                    return new Profit.Line { Bill = r.Num(0), Day = r.Str(1), User = r.Int(2), Item = r.Int(4), Qty = r.Num(5), Gross = r.Num(6), Cost = r.Num(7) };
                }, p);
            for (int first = 0, next; first < lines.Count; first = next)
            {
                long total = 0, given = 0, discount = discounts[lines[first].Bill];
                int largest = first;
                for (next = first; next < lines.Count && lines[next].Bill == lines[first].Bill; next++)
                {
                    total += lines[next].Gross;
                    if (lines[next].Gross > lines[largest].Gross) largest = next;
                }
                for (int i = first; i < next; i++)
                {
                    long share = total == 0 ? 0 : (long)decimal.Floor((decimal)discount * lines[i].Gross / total);
                    lines[i].Net = lines[i].Gross - share;
                    given += share;
                }
                lines[largest].Net -= discount - given;
            }
            return lines;
        }
    }
}
