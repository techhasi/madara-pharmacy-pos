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
