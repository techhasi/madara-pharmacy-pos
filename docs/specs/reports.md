# Reports screen

Owner only. Endpoints: `docs/api-contract.md` section 13.

## Screen
- Filter row: period (Today, Yesterday, Last 7 days, This month, Last month, Custom with From/To),
  group by day/week/month, staff, payment method, sale type (All, Retail, Wholesale), Refresh.
- Tiles for the filtered range: net sales, bills, average bill, discounts, returns, gross profit, margin %.
- Views, each a chart with a table of the same numbers and Export (see below):
  sales over time (column, line, area), payment method (bar, doughnut), staff (bar),
  top items by value or by profit (bar), profit over time (column, line) or by staff (bar),
  stock value expiring by month (column; filters do not apply).
- Daily summary view: the earlier daily report, Back up now, and bill cancellation (US-06, US-14).

## Acceptance criteria
1. Net, gross, discount, returns and bill count equal the daily summary for the same day.
2. Payment method amounts add up to net sales when no method is chosen (cash net of change).
3. Days without sales appear as zero; weeks start on Monday; days are local dates.
4. The staff and method filters change the tiles, charts and tables together.
5. A range with no sales says "No sales in this period" instead of drawing a chart.
6. Figures and captions do not overlap at the smallest window (1000 x 640).
7. Money is shown as rupees with 2 decimals; a tooltip on each bar, point or slice gives the exact value.
8. A range over 400 days, `from` after `to`, or an unknown value gets 400; other roles get 403.
9. A report over 400 days with 20,000 bills answers within 1 second.

A sale counts for the cashier who took the payment, not whoever made the slip, in the staff breakdown and in the
staff filter of both report screens (OQ-32, answered).

Choices still to be confirmed by the owner: OQ-33.

# Profit

Owner only; the service refuses every other role, so no other role receives a cost or profit figure.

- Gross profit = sales for profit minus cost of goods sold.
- Sales for profit = line totals of bills paid in the range, less each line's share of the bill discount, less the
  money refunded on credit notes dated in the range.
- Cost of a sold line = paid units in it x the batch's cost when sold (`bill_lines.cost_cents`); free units cost nothing.
  Paid units of a batch are sold first; a returned line gives back its free units first.
- The bill discount is shared over the bill's lines in proportion to line value, each share rounded down to the
  cent; the cents left over go to the largest line (the first when equal).
- A return counts in the period of the credit note, not of the sale. The refund always comes off sales; the cost
  comes off only for units put back into stock (OQ-56).
- Cancelled bills are not sales: they and their credit notes are left out. Net sales, the bill count and returns on
  the Reports tiles still include them, as the daily summary does, so net sales minus cost is not the profit; the
  screen says so and exports carry "Sales for profit".
- Margin % = profit / sales for profit, held in basis points; "-" when there are no sales to divide by.
- Red rows are a loss; amber rows have a margin under 10% (OQ-55).
- Profit is not split by payment method, because one bill may be paid several ways. The payment filter keeps whole
  bills, as elsewhere.
- Retail is a counter sale (`bills.type` normal), wholesale is `wholesale`. A return without a bill has no type and
  is left out when a type is chosen.

# Medicine sales screen

Owner only, its own menu entry. Endpoints: `docs/api-contract.md` section 13.

## Screen
- Filter row as on Reports: period, From/To, group by day/week/month, staff, payment method, Refresh.
- Second row: search (Enter applies), manufacturer, supplier, rack, show (All / Selling / Not selling),
  sort (Units / Net / Name / Profit), Schedule III only. Sale type is on the first row.
- Tiles: medicines sold, units sold, net.
- One chart of units or rupees per day, week or month for the listed medicines. Clicking a row shows that
  medicine's chart; "All medicines" goes back.
- Table: medicine, units, net, bills, average per day, in stock, last sold, profit, margin %, cost, returned, code,
  generic name.
- Export (the table, every row) and Export by day/week/month (units, one column per period).

## Acceptance criteria
1. Units, net and bills per medicine equal the lines of the bills paid in the range; cancelled bills are
   left out. Net is after the line's share of the bill discount and less refunds, as under Profit, as in Top items.
2. Returned units count on the day of the credit note and are not taken off units; the refund is taken off net
   on that day. The credit note of a cancelled bill is not counted.
3. Days are local dates; periods without sales show as zero; day and month columns add up to the units.
4. Every filter changes the tiles, chart, table and both exports together.
5. "Not selling" lists active medicines with nothing sold in the range.
6. In stock is unexpired units now. Last sold is the latest sale of any date, whatever the filters.
7. At the smallest window no figure is cut off or overlaps; the columns up to Last sold are in view and the
   rest scroll sideways.
8. Bad parameters get 400 and other roles 403, as on Reports; at most 500 rows come per request.
9. With 9,000 items and 20,000 bills every request answers within 1 second.

Choices still to be confirmed by the owner: OQ-40, OQ-41, OQ-55 to OQ-57.

# Export (both report screens)

The Export buttons offer Excel (.xlsx), PDF and CSV. Code: `src/Client/ReportExport.cs`.

## Acceptance criteria
1. The file holds the current tab (Reports) or the listed medicines, every page of them (Medicine sales), with
   the filters and period of the figures on the screen. The by-day/week/month export has one column per period.
2. CSV is the table only, as before. Excel and PDF of the sales, method, staff, top items and profit tabs also
   list the tile figures, profit and margin included, above the table.
3. Excel: title block (shop, address, phone, email, report, period, filters, printed on), bold frozen header,
   numbers as numbers (money `#,##0.00`), a totals row, the sheet named after the report.
4. PDF: A4, landscape when the columns need it. Every page has the shop name and report title, a dotted rule,
   address, "TP:", email, "FROM .. TO .." (stock: "AS AT"), "Printed On", the filters, and "Page n of m".
   The table has a "#" column and a totals row. A wide day-by-day export is split into several tables.
5. "Include chart in PDF" adds the chart on the screen to the first page.
6. Text that a spreadsheet would read as a formula stays text in Excel and CSV.
7. Everything works offline; no native files. A file that is open elsewhere gives a message, not a crash.
