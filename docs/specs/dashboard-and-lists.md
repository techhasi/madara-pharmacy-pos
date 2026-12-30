# Dashboard, items, bills, cart buttons, settings menu

Requested by the owner on 2026-12-30 from design references. Layout ideas only; no third-party code or images.

## Acceptance criteria
1. The owner opens on a dashboard: today's net sales and bill count (same figures as the daily report),
   yesterday's sales, low and out of stock counts, expired and expiring counts, 7-day sales, payments today,
   top 5 items of 30 days, running-low / expiry / latest-bill lists. Other roles get 403.
2. The side menu groups screens under headings with icons. Each role sees only its own screens.
3. Items (preparer, pharmacist, owner): search, filters All / Low / Out / Expiring / Expired with counts,
   50 per page, batch details, add item (preparer, owner). Cost is shown to the owner only.
4. Bills (cashier, pharmacist, owner): by date range, status and number, with details.
   Cashier and owner can reprint; a reprint is marked COPY, and CANCELLED when it applies.
5. The quantity cell of a slip line has - and + buttons (also the - and + keys). + follows first-expiry-first-out
   and cannot exceed free stock; - removes the line at zero.
6. Settings are grouped: Sales rules, Stock, Receipt, Backup, Other.
7. Items list and dashboard answer within 1 s at 9,000 items.
