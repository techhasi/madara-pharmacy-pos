# Reports screen

Owner only. Endpoints: `docs/api-contract.md` section 13.

## Screen
- Filter row: period (Today, Yesterday, Last 7 days, This month, Last month, Custom with From/To),
  group by day/week/month, staff, payment method, Refresh.
- Tiles for the filtered range: net sales, bills, average bill, discounts, returns.
- Views, each a chart with a table of the same numbers and Export CSV:
  sales over time (column, line, area), payment method (bar, doughnut), staff (bar),
  top items (bar), stock value expiring by month (column; filters do not apply).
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

Choices still to be confirmed by the owner: OQ-32 to OQ-34.
