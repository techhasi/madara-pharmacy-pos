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

# Hunt 3 - data (2027-01-01, database and data integrity, on 6bffdc1)

Tests are in `src/Tests/QaHunt3*.cs`; old schemas of earlier builds are in `src/Tests/Fixtures`. No blockers found.

## Major

### QD-2 A supplier payment or cash in/out sent again after a lost answer is recorded twice (FIXED)
- Breaks: money must not be double counted (as customer settlements and refunds, which carry a request id).
- Severity: major.
- Steps: `POST /supplier-payments` (or `/shifts/{id}/cash-movements`); lose the answer; send the same again. Expected:
  one record. Actual: two, and the supplier's balance or the drawer's expected cash is wrong.
- Root cause: neither request carried anything to tell a retry from a second payment.
- Fix: optional `request_id`, kept in the indexed column `audit_log.request_id` and looked up under the write lock; a
  repeat by the same person answers `already_saved_at`. The screens bring the entry back as typed until a definite
  answer: OK unchanged sends it again, a change makes a new one, Cancel drops it. A request without an id behaves as
  before. The cheque register code is unchanged; it reads the one payment row.
- Tests: `QaHunt3Defects.QD2_*` and `UiTests.QD2_*` (a proxy drops the answer).

## Minor

### QD-1 Two users whose names differ only in capitals are both accepted (FIXED)
- Breaks: duplicate prevention (as QH-14 for item codes); US-12 (the audit and reports must tell staff apart).
- Severity: minor.
- Steps: `POST /users {"username":"Nimal",...}`, then `{"username":"nimal",...}`. Expected 409. Actual 201.
- Root cause: `Service/Handlers/UserHandler.cs` compared `username=@u`, which is case-sensitive, as is the UNIQUE index.
- Fix: the check at creation uses `COLLATE NOCASE` (English letters only). Sign-in is unchanged, and pairs that
  already exist keep working.
- Test: `QaHunt3Defects.QD1_usernames_differing_only_in_capitals_are_refused` (seen to fail without the fix).

## Probed and holding
- Many counters at once (last units, pay twice, cancel against return, refunds against pay later account, settlements,
  credit limit, supplier allocation, goods received confirm, count post against sales, holds, shift open and close).
- Every write of the counter, stock, supplier and office requests made to fail in turn: nothing half-written.
- 2,200 random operations: stock, bill, drawer, account, points and supplier figures agree with every report.
- Upgrades from versions 1, 6, 7, 8, 10, 15 and 16: data kept, second run changes nothing, same schema as a new install.
- Service killed during sales (6 times); write-ahead log cut short or garbled (80 times); backup and restore on a new
  PC with a wrong and a right PIN; Sinhala text end to end.

## Notes (not counted)
- The database has no foreign key on `stock_reservations.slip_id` and no unique index on `bills.slip_id`; the code
  keeps both right today.
- Delete dependencies: every delete of a referenced row is refused by the database. No screen deletes items or
  suppliers on this base.
- A return on a bill with an ordinary discount can be worth more than the bill (OQ-98, already open). The cash given
  back stays within the net.

## Hunt 3 - security

API, backend and security hunt on 6bffdc1. Tests in `src/Tests/QaHunt3Security.cs`; QS-1 to QS-8 were seen to
fail on 6bffdc1 (the tests added after review were not run against the code before their fix). Paths are under `src/`.

### QS-1 A chunked request body had no size limit (major, fixed)
- Breaks: the 1 MB request limit (413).
- Steps: with no sign-in, `POST /auth/login` with `Transfer-Encoding: chunked` and a body over 1 MB. Expected: 413. Actual: 200 (read into memory whole).
- Root cause: `Service/Http/HttpServer.cs` checked only `Content-Length`, which a chunked request does not send.
- Fix: the body is counted as it is read. Test: `QS1_a_chunked_body_is_held_to_the_same_size_limit`.

### QS-2 PINs sent side by side got past the lockout (major, fixed)
- Breaks: US-12.3 (5 failed attempts in 10 minutes lock the account).
- Steps: send 15 wrong sign-ins for one user at the same moment. Expected: 5 tried, then `locked`. Actual: 14 of 15 PINs were checked.
  A right PIN among them would sign in and clear the lock. The owner's PIN on a discount approval goes the same way.
- Root cause: `Service/Security/Credentials.cs` checked the lock before the slow bcrypt check and counted the failure after it.
- Fix: one PIN check at a time for each user. Test: `QS2_wrong_pins_sent_together_still_lock_after_five`.

### QS-3 A device with no sign-in could write large rows to the audit log (minor, fixed)
- Breaks: the audit log is append-only, so what a stranger writes there stays.
- Steps: `POST /auth/login` with a 1 MB `station`, or any 401 with a long `X-Station`. Expected: refused or cut. Actual: stored whole.
- Root cause: no length limit on the station name (`AuthHandler.cs`, `Router.AuditDenied`, `Audit.Write`).
- Fix: sign-in refuses a station over 64 characters (400); the audit cuts the station at 64 and a denied path at 200.
  Test: `QS3_a_very_long_station_name_is_not_written_to_the_audit_log`.

### QS-4 Settings saved values the service then could not read (minor, fixed)
- Breaks: `PUT /settings/{key}` answers 400 for an invalid value.
- Steps: as owner save `phone_access_enabled` = `"1\n"`, or `max_discount_pct_bps` in non-ASCII digits. Expected: 400. Actual: 200; the pages stay off, the discount limit falls back to the default.
- Root cause: `Service/Handlers/SettingsHandler.cs` rules used `\d` (any script's digits) and `$` (allows a final line break).
- Fix: `[0-9]` and a whole-value match. Test: `QS4_a_setting_the_service_could_not_read_is_refused`.

### QS-6 Sign-in told a stranger which usernames exist (minor, fixed)
- Breaks: a sign-in answer must not say whether the name exists.
- Steps: `POST /auth/login` for a made-up name and for a real one with a wrong PIN. Expected: the same answer in about the same time.
  Actual: the made-up name answered at once and never locked; an inactive name answered 403 without its PIN.
- Root cause: `Service/Security/Credentials.cs` skipped the PIN check for an unknown name and checked active before the PIN.
- Fix: an unknown name is checked against a stand-in hash and locks after 5 failures as a real one does (held in memory);
  inactive is said only after the right PIN. Tests: `QS6_*`.

### QS-7 Refused requests could fill the disk with audit rows (major, fixed)
- Breaks: the audit log is append-only, so a stranger must not be able to grow it without limit.
- Steps: repeat `GET /users` with no token. Expected: a bounded number of rows that still show the attempts. Actual: one row each.
- Root cause: `Router.AuditDenied` and `Credentials.Verify` wrote a row for every refusal.
- Fix: `Service/Security/RefusalLog.cs`: per address and minute the first 10 one by one, 100 from all addresses; the rest are
  counted and written as one `auth_suppressed` row for each address. What is left out does not use up the 100, so one
  noisy address does not hide another. A 403 to a signed-in user is always written. Refusal rows hold the sender's
  address beside the station it claims. At most 1,000 unknown-name locks are held. An owner PIN given for a discount
  counts against the address as a sign-in does. Tests: `QS7_*`.

### QS-8 The supplier statement sent internal fields (minor, fixed)
- Breaks: docs/api-contract.md, the shape of `GET /suppliers/{id}/statement`.
- Steps: confirm a GRN, `GET /suppliers/1/statement`. Expected: the listed invoice fields. Actual: also `supplierId`, `vatCents`, `cashBill`.
- Root cause: a private subclass in `Service/Handlers/SupplierHandler.cs` had public fields, which are serialized.
- Fix: `JsonIgnore`. Test: `QS8_the_statement_answer_has_only_the_documented_field_names`.

### QS-9 Wrong PINs sent from the network could keep a sole owner locked out (major, recovery added)
- Steps: every 15 minutes send 5 wrong PINs for the owner. Actual: the owner never gets in, and nothing ends the lock.
- Fix: `MadaraService --unlock <username>` at the main PC (`docs/runbooks/owner-locked-out.md`), written to the audit log.
  The owner keeps the rule itself (OQ-324) and asked for a warning: after the 3rd wrong PIN 2 tries are left, after the
  4th 1, the 5th says locked for 15 minutes, the same for an unknown name. Shown at the counter, the discount approval
  and the phone page. Tests: `QS9_*`, `OQ324_*`.
- Left: the exceptions report (`ExceptionReport.cs`, another developer's) counts from the last sign-in, not the last
  unlock, so a wrong PIN within 10 minutes after an unlock can be listed as a lockout.

### Found in areas other developers are changing (not fixed)
- QS-5 (minor, customer removal) `POST /customers/{id}/anonymise` leaves the person's telephone number and message text
  (encrypted) in `outbox_messages`. Steps: queue a message to a customer, anonymise, `GET /messages` as owner: the number
  is still shown. Breaks: US-20 owner anonymise (phone cleared), `docs/specs/release2-3.md:29`.
  Where: `Service/Handlers/CustomerHandler.cs`, `Anonymise`.

### Checked and found right
Token needed on every route except health, sign-in, the phone files and the loopback expiry call; forged, signed-out and
changed-PIN tokens refused; token bound to its station; shift and cashier summary of another user refused; no SQL built
from request text; phone pages render stored markup as text (headless Chrome), their policy blocks inline script, no
cookie so no CSRF; write bodies with each nested value, array and line replaced by wrong types and extremes (owner and the
roles that reach the route) gave no 500, stack trace or SQL text, and refusals are `{ error, code }`; `dotnet list package --vulnerable --include-transitive` lists nothing.

# Hunt 3 - flows (on 6bffdc1)

## Major

### QF-1 Any edit of a user signs that person out, the owner included (FIXED)
- Breaks: `docs/api-contract.md`, users: "Changing roles, PIN or deactivating signs the person out." A rename, or an
  edit that changes no permission, is none of these.
- Steps: sign in as an assistant at a counter; the owner opens Users, edits that person, changes only the display name and
  saves. Expected: the assistant carries on. Actual: the next action is refused (401) and the counter must sign in again,
  losing what was on screen. The owner renaming their own account is signed out.
- Root cause: `UserView.Edit` always sends the ticked roles, and `UserHandler.Patch` treated any `roles` field as a role change.
- Fix: an unchanged role list is no change. A changed chosen-staff flag is applied at once by the service and the counter
  signs the person out at the next change of screen (`UserHandler`, `TokenStore.MarkStale`, `MainForm.CheckSession`).
- Test: `QaHunt3FlowTests.Renaming_a_person_does_not_sign_them_out`; `A_changed_role_still_signs_the_person_out`;
  `Changing_chosen_staff_makes_the_counter_sign_the_person_in_afresh`.

### QF-2 A bill returned in full is still shown as waiting to be dispensed (FIXED)
- Breaks: OQ-180, "a bill returned in full can no longer be dispensed"; the screens and counts did not follow it.
- Steps: return every unit of a paid bill; open the dashboard, Bills > To dispense, and Dispense with that invoice.
- Expected: not counted, not listed, no Dispense button. Actual: counted in "to dispense", listed, and offered a
  Dispense button that the service refused.
- Root cause: only the dispense route applied the rule; the dashboard, bill list and bill detail went by status alone.
- Fix: one rule in `BillHandler.ReturnedInFull`, used by all four; bill detail gives `returned_in_full`. The stored
  status stays `paid` (OQ-300).
- Test: `QaHunt3FlowTests.A_bill_returned_in_full_leaves_the_dispensing_queue_and_counts`;
  `UiTests.A_day_typed_into_the_screens_reads_back_right_everywhere`.

### QF-3 The main window opens with its screen squeezed into a 200 x 100 corner (FIXED)
- Severity: blocker. Every role, every sign-in, until the window is maximised or resized.
- Breaks: US-01 (each role signs in to its screens).
- Steps: sign in and leave the window at its opening size. Actual: only a corner of the first screen shows, and the
  same for every menu page.
- Root cause: `MainForm` sized the page area only from `ClientSizeChanged`, subscribed after docking had already given
  the area its size, so at the default size it was never called. The default height was also 6 px short of the 540 a
  screen needs, which brought scroll bars once it was sized.
- Fix: size it once in the constructor; default client size 1180 x 680.
- Test: `UiTests.The_main_window_opens_with_its_first_screen_filling_it`.

## Questions for the owner (not counted, no failing test)
- OQ-300: what status a bill returned in full should read (the queue and counts are QF-2).

## Checked with no defect
- Data typed into the screens for the main flows, read back in grids, record pop-up, dashboard and reports
  (`UiTests.Entry.cs`).
- Every button and F1-F12 on every menu page for owner, assistant, preparer, cashier, pharmacist, chosen staff and a
  multi-role user (`UiTests.Flows.cs`), pop-ups cancelled and then accepted, with and without a row selected.
- A day of mixed trading: daily summary, sales report, dashboard, cashier summary, closing message, commission, medicine
  report and shift close agree with the bills to the cent (`QaHunt3Flows.cs`).
- No sign-in is refused on every listed route; a power cut while a settlement or refund is saved; a held sale whose batch
  expires; two counters on the last held unit (`QaHunt3Flows.cs`).
