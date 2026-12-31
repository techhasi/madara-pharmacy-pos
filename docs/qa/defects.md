# QA defects (hunt of 2026-12-31, on 61486ff)

Each has a test in `src/Tests/QaHunt*.cs` marked `[Fact(Skip = "DEFECT QH-n: ...")]`. Remove the Skip to reproduce;
every one has been seen to fail with its Skip removed.
Paths below are under `src/`. No blockers found.

## Major

### QH-1 Sinhala (any non-ASCII) search finds nothing (FIXED)
- Breaks: US-01 (search by name).
- Steps: add an item with a Sinhala name; search the first letters of it (`GET /items/search?q=<UTF-8, percent encoded>`).
- Expected: the item. Actual: `total: 0`.
- Where: `Service/Http/Router.cs:87`. `HttpListenerRequest.QueryString` decodes a GET with the PC's ANSI code page, not UTF-8. Affects every query-string text (`q`, bill and supplier item search).

### QH-2 A return against a bill can put stock into a batch that was not sold on it (FIXED)
- Breaks: US-07.2 (lines with return_stock increment the sold, referenced batch); stock accuracy.
- Steps: item with batches SOLD and OTHER (5 each); sell 2 from SOLD; `POST /credit-notes` against that bill, batch OTHER, qty 2, return_stock true.
- Expected: 400/422. Actual: 201; OTHER holds 7 of 5 received.
- Where: `Service/Handlers/CreditNoteHandler.cs:60` checks only that the batch belongs to the item.

### QH-3 A bill returned in full can still be dispensed (FIXED)
- Breaks: US-05.2 with US-07.2 (the goods are back in stock, so there is nothing to hand out).
- Steps: sell 2; credit note for 2 with return_stock; pharmacist `POST /bills/{id}/dispense`.
- Expected: 409/422. Actual: 200; the medicine can leave the shop while stock counts it on the shelf.
- Where: `Service/Handlers/BillHandler.cs:174`.

### QH-4 A preparer who is not chosen can read cost prices from the supplier statement (FIXED)
- Breaks: US-11.1 and the cost-hiding rule (supplier returns give null totals to non-chosen staff).
- Steps: preparer (not chosen) returns 1 unit (cost 12.34) to the supplier: `total_cents` is null; then `GET /suppliers/{id}/statement`.
- Expected: no return value. Actual: `credit_cents: 1234`, the unit cost.
- Where: `Service/Handlers/SupplierHandler.cs:186`.

## Minor

### QH-5 A null entry in a list gives 500 (FIXED)
- Breaks: API contract (400 for invalid bodies).
- Steps: `POST /slips {"lines":[null]}`; also bills `payments`, credit-notes, quotations, supplier-returns, supplier-payments `allocations`, prescriptions.
- Expected: 400. Actual: 500.
- Where: `SlipHandler.cs:44`, `BillHandler.cs:151`, `CreditNoteHandler.cs:19`, `QuotationHandler.cs:29`, `SupplierHandler.cs:225`, `SupplierHandler.cs:323`, `PrescriptionHandler.cs:25` (GRN and stock adjustment already check).

### QH-6 Invoice date 9999-12-31 with supplier credit days gives 500 (FIXED)
- Breaks: API contract (400). Steps: supplier with credit_days 30, `POST /grns` with that date. Actual: 500.
- Where: `Service/Handlers/GrnHandler.cs:71`.

### QH-7 Negative patient age or dose duration gives 500 (FIXED)
- Breaks: API contract (400). Steps: `POST /prescriptions` with `patient_age: -1` or `duration_days: -3`. Actual: 500 (database CHECK).
- Where: `Service/Handlers/PrescriptionHandler.cs:24` and `:31`.

### QH-8 A huge cash movement leaves a shift that can never be closed (FIXED)
- Breaks: US-08.3. API only; the screen limits amounts.
- Steps: two `paid_in` movements of 9223372036854775807; close the shift. Actual: 500 every time.
- Where: `Service/Handlers/ShiftHandler.cs:54` (no upper limit).

### QH-9 A huge product price breaks the stock report (fixed)
- Breaks: money validation (GRN caps a unit price at 1,000,000,000 cents; the product form does not).
- Steps: `PUT /items/{id} {"selling_price_cents": 9223372036854775807}`; `GET /reports/stock`. Actual: 400 "number out of range".
- Where: `Service/Handlers/ItemHandler.cs:292`.

### QH-10 A huge counted quantity breaks item search (fixed)
- Breaks: US-01. Steps: two batches; adjust one to counted 2147483647; search the item. Actual: 400 "number out of range".
- Where: `Service/Handlers/StockAdjustmentHandler.cs:85` (no sensible upper limit).

### QH-11 The second supplier of a batch number cannot be sent a return (fixed)
- Breaks: `docs/specs/suppliers.md` returns (stock that came from the supplier).
- Steps: receive LOT7 (same expiry) from First, then from Second; return 5 to Second. Actual: 422 wrong_supplier.
- Where: `Service/Handlers/SupplierHandler.cs:342`; the merged batch keeps the first supplier only.

### QH-12 A misplaced comma is read as a much larger amount (fixed)
- Breaks: money entry (`Money.TryParse` says anything else is rejected).
- Steps: type `12,50` in any money box. Actual: Rs 1,250.00. `1,2,3` and `5,,0` are accepted too.
- Where: `Shared/Money.cs:20`.

### QH-13 Sign-ins to locked or removed accounts are not audited (fixed)
- Breaks: US-12.5 and US-11.5.
- Steps: five wrong PINs, then sign in again (403 locked); or sign in as a deactivated user. Actual: no audit row.
- Where: `Service/Security/Credentials.cs:42-44`.

### QH-14 Item codes differing only in letter case are both accepted (fixed)
- Breaks: US-15.3 (duplicate codes rejected); search ignores case, so both match a typed code.
- Steps: create `abc-1`, then `ABC-1`. Expected 409. Actual 201.
- Where: `Service/Handlers/ItemHandler.cs:208`.

### QH-15 A display name can be edited to blank (fixed)
- Breaks: US-04.5 (receipt prints the cashier's display name).
- Steps: `PATCH /users/{id} {"display_name":"   "}`. Actual: saved blank.
- Where: `Service/Handlers/UserHandler.cs:93`.

### QH-16 A pharmacist can open a shift but not close it (fixed)
- Breaks: US-08 (open and close). The API contract lists the same uneven roles.
- Steps: pharmacist opens a shift, then closes it. Actual: 403; the open shift also holds back the last-shift-close backup.
- Where: `Service/Handlers/ShiftHandler.cs:28` against `:83`.

### QH-17 Sinhala names are empty boxes in PDF exports (fixed)
- Breaks: reports export (names must be readable). CSV and Excel keep them.
- Steps: export any report holding a Sinhala name to PDF.
- Where: `Client/ReportExport.cs:220` (`Segoe UI` has no Sinhala letters).

## Already open with the owner (not counted, no failing test)
- OQ-98: a return against a discounted bill is credited at the price before the discount, so a part return can
  pay back more cash than was paid for those units. This is a money loss and worth deciding before go-live.
- OQ-26: a cashier can issue a credit note with no bill at any price and then refund it in cash.

# Hunt 2 (2026-12-31, Release 2 and 3 on f754237; customers/loyalty not included)

Tests are in `src/Tests/QaHunt2Defects.cs`, marked `[Fact(Skip = "DEFECT QH-n: ...")]`; each has been seen to fail with
its Skip removed. Behaviour that was probed and holds is in `src/Tests/QaHunt2Cover.cs`. Paths are under `src/`.
No blockers found.

## Major

### QH-21 A write-off of damaged stock is valued at Rs 0.00 in the exception report
**Fixed:** a write-off is valued from the damaged figure.
- Breaks: US-31.1 (stock adjustments and write-offs, for the owner to question).
- Steps: batch of cost 20.00; adjust -2 reason `damaged`; then -2 `damaged` with `from_damaged: true`;
  `GET /reports/exceptions?type=stock_adjustment`.
- Expected: the write-off row shows -40.00. Actual: `amount_cents: 0`. Units set aside by a damaged return have no
  earlier adjustment row, so their loss is never valued.
- Where: `Service/Handlers/ExceptionReport.cs:123` (`qty_change * cost`; a write-off changes only `damaged_change`).

### QH-22 Reprints are never listed
**Fixed:** bill reprints are logged (POST /bills/{id}/reprint) and listed with claim copies.
- Breaks: US-31.1 (the list includes reprints).
- Steps: make a claim bill, print it twice (the second answer has `copy: true`); `GET /reports/exceptions?type=reprint`.
- Expected: one row. Actual: none. Bill reprints from Bills / reprint are not recorded at all.
- Where: `Service/Handlers/ExceptionReport.cs:137` looks for `%reprint%`; `Service/Handlers/ClaimHandler.cs:155` writes
  `claim_print`; `Client/Views/BillsView.cs:84` tells the service nothing.

### QH-24 A day's closing message is lost when another day's shift is closed last
**Fixed:** every day with a shift closed since there was last no shift open is queued.
- Breaks: US-40.4 (when the last open shift closes, the day summary is queued).
- Steps: set `owner_phone`; cashier's shift opened yesterday and still open; owner opens one today, sells, closes it;
  then the cashier's shift is closed. No shift is open now.
- Expected: a closing message for today (and yesterday). Actual: yesterday's only; today's is never queued.
- Where: `Service/Handlers/ShiftHandler.cs:138` and `Service/Handlers/MessageHandler.cs:172` (only the date of the
  shift closed last).

## Minor

### QH-23 A price set off the printed retail after goods received is not listed
**Fixed:** bulk and product form changes are listed. Product form edits made before this fix carry no mark and are not listed.
- Breaks: US-31.1 (prices set off printed retail).
- Steps: item received at its printed retail; bulk update +10% (the preview flags `off_retail`), apply;
  `GET /reports/exceptions?type=off_mrp`.
- Expected: the item. Actual: empty; only `price_change` shows it, without the retail. The same for a product form edit.
- Where: `Service/Handlers/ExceptionReport.cs:94` reads goods received lines only.

### QH-25 A count by supplier leaves out a batch that supplier also delivered
**Fixed:** the scope includes batches the supplier delivered.
- Breaks: US-33.1 (scope supplier); differs from the fix of QH-11.
- Steps: receive one batch number (same expiry) from two suppliers; start a count for the second; list or search it.
- Expected: the batch. Actual: not listed, and saving a figure is refused `out_of_scope`.
- Where: `Service/Handlers/StockCountHandler.cs:50` (`b.supplier_id`, the first supplier only).

### QH-26 A phone number with a non-ASCII digit is accepted with that digit dropped
**Fixed:** only 0-9 count as digits.
- Breaks: US-40.1 (the message goes to the number entered).
- Steps: `POST /messages` with phone `077123456` followed by U+FF17. Expected: 400. Actual: 201, queued to `077123456`.
- Where: `Service/Handlers/MessageHandler.cs:41-42` (`char.IsDigit` lets it through, the filter drops it).

## Questions for the owner (not counted, no failing test)
- Do units returned by a customer count as "sold" for purchase suggestions and non-moving items? Both count them today.
- A claim bill can be made for a bill whose goods were all returned; the page shows the full net with a "Returned" line.
- Outside Release 2/3: a bill discounted to exactly zero cannot be saved (`payments required`).
