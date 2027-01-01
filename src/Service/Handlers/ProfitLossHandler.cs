using System.Linq;
using Madara.Shared;

namespace Madara.Service.Handlers
{
    /// <summary>
    /// US-25: the profit and loss statement. Down to gross profit it is the Profit report (docs/specs/reports.md);
    /// expenses are the shift cash movements of type expense and petty (OQ-109).
    /// </summary>
    internal static class ProfitLossHandler
    {
        // ── GET /api/v1/reports/profit-loss?from=&to= ────────────────────────
        public static object Get(RequestContext rc)
        {
            rc.Auth("owner");
            var period = SalesReportHandler.Period(rc);
            string from = SalesReportHandler.Iso(period.From), to = SalesReportHandler.Iso(period.To);
            var p = new (string, object)[] { ("@from", from), ("@to", to), ("@user", 0), ("@method", ""), ("@type", "") };
            var report = new ProfitLossDto { From = from, To = to };
            using (var conn = Db.Open())
            // one read transaction, so sales, returns and expenses are of the same moment
            using (conn.BeginTransaction(System.Data.IsolationLevel.ReadCommitted))
            {
                // Only totals are shown, so no line has to be read here (QP-13): the shares of a bill's discount add up
                // to the discount, whichever lines they fall on. Grouped in paid_at order, as the index gives the bills.
                var sold = conn.Rows($@"SELECT COALESCE(SUM(gross - discount),0), COALESCE(SUM(cost),0) FROM (
                                            SELECT SUM(l.line_total_cents) AS gross, b.gross_cents-b.net_cents AS discount,
                                                   SUM(COALESCE(l.cost_cents, l.qty*t.cost_cents)) AS cost
                                            FROM bills b CROSS JOIN bill_lines l ON l.bill_id=b.id CROSS JOIN batches t ON t.id=l.batch_id
                                            WHERE {SalesReportHandler.Filtered} AND b.status<>'cancelled'
                                            GROUP BY b.paid_at, b.id)",
                    r => new { Net = r.Num(0), Cost = r.Num(1) }, p)[0];
                var back = Profit.Returned(conn, p);
                report.TotalSalesCents = sold.Net;
                report.ReturnsCents = back.Sum(r => r.Refund);
                report.NetSalesCents = report.TotalSalesCents - report.ReturnsCents;
                report.CostCents = sold.Cost;
                report.ReturnedCostCents = back.Sum(r => r.Cost);
                report.GrossProfitCents = report.NetSalesCents - (report.CostCents - report.ReturnedCostCents);
                // cash refunds are paid_out rows, so they are not counted a second time here
                report.Expenses = conn.Rows(@"SELECT MIN(TRIM(reason)), SUM(amount_cents) FROM cash_movements
                                              WHERE type IN ('expense','petty') AND date(at,'localtime') BETWEEN @from AND @to AND " + ShiftHandler.Standing + @"
                                              GROUP BY TRIM(reason) COLLATE NOCASE ORDER BY 1 COLLATE NOCASE",
                    r => new ExpenseLine { Reason = r.Str(0), AmountCents = r.Num(1) }, p);
                report.ExpensesCents = report.Expenses.Sum(e => e.AmountCents);
                report.NetProfitCents = report.GrossProfitCents - report.ExpensesCents;
            }
            return report;
        }
    }
}
