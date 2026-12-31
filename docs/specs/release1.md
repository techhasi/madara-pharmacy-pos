# Release 1 - Acceptance Criteria

## Goal
Replace the daily counter-to-dispense workflow at Madara Pharmacy with the new POS, covering slip creation, payment, dispensing, GRN, shifts, prescriptions, returns, expiry alerts, role enforcement, PIN login, offline operation, backup, and data migration from Glenzsoft.

## Out of scope (deferred)
Customers & loyalty (R2), profit & loss (R2), bulk price update (R2), SMS/WhatsApp (R3), attendance/commission (R3), external integrations (R3), card terminal integration (R3), LankaQR API (R3).

## Affected files (ownership; no file is owned by more than one role)
- `docs/schema.sql` — Architect
- `docs/api-contract.md` — Architect
- `docs/specs/release1.md` — Architect
- `src/service/**` (C# Windows Service, HTTP/JSON, SQLite access, background workers, encryption) — Developer
- `src/client/**` (C# WinForms counter app, slip/bill/dispense screens, printing, keyboard shortcuts) — Developer
- `src/migrations/**` (SQL migration files, seed data, Glenzsoft import tool) — Developer
- `tests/service/**` (unit + integration tests against SQLite) — QA
- `tests/client/**` (WinForms UI smoke tests, role-based access tests) — QA
- `tests/e2e/**` (end-to-end counter-to-dispense scenarios) — QA
- `infra/installer/**` (MSI, service registration, firewall rules) — DevOps
- `infra/backup/**` (Google Drive sync, nightly SQLite backup scripts) — DevOps
- `.claude/verify.sh` — DevOps
- `README.md`, `docs/stack-comparison.md`, `OPEN-QUESTIONS.md` — Reviewer (docs curator)

## API & data changes
All endpoints in `docs/api-contract.md` sections 1-11. All R1 tables in `docs/schema.sql` must exist and pass PRAGMA + CHECK validation.

---

## User stories & acceptance criteria

### US-01 Item search and add to slip
As an **assistant**, I search for an item by code, barcode, or name and add it to a slip.
1. Typing <= 3 characters returns matching items within 200 ms at 9,000 items.
2. Scanning a barcode that maps to an item adds it to the active slip with qty=1.
3. Items with `active=0` do not appear in search.
4. Assistant response from `/items/search` never contains `cost_cents`.
5. When no batch has `available_qty > 0`, the item is shown but cannot be added (UI blocks, service returns 422).

### US-02 Slip creation with stock reservation
As an **assistant/preparer**, I confirm a slip and the barcode prints.
1. `POST /slips` creates reservations summing to the slip-line qty per batch.
2. `available_qty` of each affected batch drops by the reserved qty on the next read.
3. Two counters creating slips for the same last unit: exactly one 201, the other 409.
4. Slip barcode printed matches `slip_no` returned by the service.
5. Expired batches (expiry_date < today) are rejected with 422.

### US-03 Slip expiry and stock release
As the **system**, I release stock from unpaid slips after the configured timeout (default 30 min).
1. Background worker runs every 60 s and calls `/internal/slips/expire`.
2. Slips with `status=open` and `expires_at < now()` move to `status=expired`.
3. All `stock_reservations` for those slips get `released_at` set.
4. Expired slips cannot be converted to bills (409 from `POST /bills`).
5. Reservation release is visible via `available_qty` within 60 s of expiry.

### US-04 Cashier pays bill from slip
As a **cashier**, I scan a slip barcode, apply a discount, take payment, and save the bill.
1. `POST /bills` with payments summing to >= net returns 201 and writes `paid_at`.
2. `batches.remaining_qty` decreases by the slip-line qty; reservations for that slip are deleted.
3. Discounts above the item's `allowed_discount_pct` require an owner PIN override (recorded in `discount_reason`).
4. `change_cents = max(0, paid_cents - net_cents)`; `change_cents = 0` for non-cash-only payments.
5. Printed receipt includes bill_no, items, discounts, totals, and the cashier's display name.

### US-05 Pharmacist dispenses
As a **pharmacist**, I scan a paid bill and mark it dispensed.
1. `POST /bills/{id}/dispense` moves status to `dispensed` and sets `dispensed_at`, `pharmacist_id`.
2. Attempting to dispense a bill not in `paid` state returns 409.
3. The pharmacist screen shows item, batch_no, expiry, qty - never cost.
4. A paid bill older than 24 h can still be dispensed (no time limit on dispense).
5. Dispense events are written to `audit_log`.

### US-06 Owner cancels a paid bill (within 1 day)
As the **owner**, I cancel a paid bill within 24 h; a credit note is issued.
1. `POST /bills/{id}/cancel` within 24 h of `paid_at` returns 200 with a `credit_note` body.
2. The same endpoint after 24 h returns 422 with code `cancel_window_elapsed`.
3. When `return_to_stock=true`, `batches.remaining_qty` is incremented for each line.
4. Bill status becomes `cancelled`; a new row appears in `credit_notes` with `status=open`.
5. Audit log captures old/new bill JSON and the cancelling user.

### US-07 Customer return / credit note (no original bill)
As a **cashier**, I issue a credit note for a returned item even when the original bill is not found.
1. `POST /credit-notes` with `original_bill_id=null` is accepted when a reason is supplied.
2. Lines with `return_stock=true` increment the referenced batch.
3. `is_non_returnable=1` items are rejected with 422.
4. Credit note number is unique and printed on the voucher.
5. Owner-only setting controls whether assistants can create credit notes (default: cashier yes, assistant no).

### US-08 Shift open/close with cash count
As a **cashier**, I open my shift with a cash float and close it with a counted amount.
1. `POST /shifts/open` creates a shift row; a user cannot open a second overlapping shift (409).
2. All bills created while the shift is open link to `shifts.id`.
3. `POST /shifts/{id}/close` computes `expected_cash_cents` = opening + cash payments + paid_in - paid_out - petty - expense.
4. `variance_cents = counted_cash_cents - expected_cash_cents` is shown and stored in notes if non-zero.
5. Closing a shift locks it; further bills/cash_movements for that shift return 409.
6. Each bill has an order number: 1, 2, 3... for the whole shop each local day, shared by all counters and cashiers
   (owner, 2026-12-30). No bill is saved without the cashier's
   open shift (409 `shift_required`); the Cashier screen warns and offers "Start shift", then saves the bill.
7. The bill number is shown as "Invoice no". The receipt prints the logo, shop details, order number, piece count,
   the saving (bill discount, only when above zero) and the invoice number as a Code 39 barcode.

### US-09 Prescription register entry
As a **pharmacist/owner**, I can keep an optional prescription record.
1. Owner rule (2026-12-30): the system does not request prescriptions. The pharmacist handles them outside it, and
   Schedule III items are sold and dispensed like any other.
2. `patient_name` and `notes` are stored only as AES-256-GCM ciphertext in `_enc` columns.
3. Only pharmacist/owner can decrypt via `GET /prescriptions/{id}`.
4. Prescription list can be filtered by `slmc_no` and date range by owner.
5. Audit log entries do not include plaintext patient data.

### US-10 Expiry alert
As a **preparer/pharmacist/owner**, I see items expiring soon.
1. `GET /reports/expiring-batches?within_days=30` returns batches with `remaining_qty > 0` and `expiry_date <= today+30`.
2. Rows with `days_to_expiry < 7` are flagged red; `< 30` orange (UI).
3. Expired batches (days_to_expiry < 0) are excluded from `/items/{id}/batches?include_expired=false`.
4. A sale attempt using an expired batch is blocked by the service with 422.
5. Threshold value comes from `settings` key `expiry_alert_days` (default 30, owner-editable).

### US-11 Role enforcement
As the **system**, I enforce role boundaries on every endpoint.
1. Assistant calling any endpoint that returns `cost_cents` gets the field stripped or 403 for cost-only endpoints.
2. Cashier calling `PUT /settings/{key}` returns 403.
3. Cashier calling `POST /bills` with a `unit_price_cents` differing from the slip line returns 422 (no price override at pay time).
4. Pharmacist calling `GET /items/{id}` sees selling_price_cents but not cost_cents.
5. All 401/403 outcomes are recorded in `audit_log` with action `auth_denied`.

### US-12 PIN login
As any **staff member**, I log in with my username and 4-6 digit PIN.
1. `POST /auth/login` with a correct PIN returns a token; wrong PIN returns 401.
2. PINs are stored only as bcrypt hashes (cost >= 10); plaintext is never logged.
3. 5 failed attempts in 10 min lock the account for 15 min (403 with code `locked`).
4. Token is bound to the station string supplied at login; reuse from a different station returns 401.
5. Successful and failed logins are audited.

### US-13 Offline operation
As a **counter PC**, I continue to take sales when the LAN is intermittent (service PC is authoritative).
1. Client reconnects to the service automatically within 5 s of LAN restoration.
2. Service remains available on loopback even if LAN is down.
3. Only one writer at a time; SQLite WAL + `BEGIN IMMEDIATE` prevents double-sell.
4. No sale is accepted by the client without a 201 from the service (no local "queue later").
5. Health endpoint `GET /healthz` returns `{ ok: true }` and is polled by every client every 10 s.

### US-14 Backup
As the **owner**, I know a backup ran successfully last night.
1. Nightly scheduled task takes an online SQLite backup (`VACUUM INTO`) at 01:30.
2. Backup file is uploaded to the configured Google Drive folder (OQ-20 resolved before go-live).
3. The last 30 days with a backup are retained locally (setting); older are purged.
6. Backups are also taken hourly during opening hours and when the last shift closes, are encrypted with the
   data key, and are copied to `yyyy-MM` folders for Google Drive and an optional second PC.
7. `MadaraService.exe --restore <file>` restores one, keeping the previous database (`docs/runbooks/restore.md`).
4. `GET /reports/daily-summary` shows a `backup_status` field reflecting the most recent run.
5. A failed backup raises a tray-icon alert on the main PC.

### US-15 Data migration from Glenzsoft
As the **owner**, my opening stock, items, and suppliers import before go-live.
1. CLI tool accepts CSV with columns documented in `src/migrations/README` (items, suppliers, opening batches).
2. Import runs inside a single transaction; any error rolls back the whole file.
3. Duplicate `items.code` values are rejected with a line number.
4. After import, the item count and total stock value match the CSV totals.
5. The tool emits a `migration_report.json` summarising inserts, skips, and errors.

### US-16 Hold and resume a sale
1. "Hold F6" parks the sale under a short name (or its slip number). Its stock stays reserved like a slip and is released
   when the slip time limit passes. It is not offered for payment.
2. "Held sales F7" lists held sales on every counter to resume or discard. Only one counter can resume each.
3. A resumed sale keeps its stock reserved (the time limit starts again) until it is saved, or given up with New sale/Esc.

### US-17 Quotation
1. "Quotation" prints logo, shop details, quote number, lines, total, "Quotation — not a bill" and a valid-until date
   (`quote_valid_days`, default 7). No stock is reserved.
2. "Quote list" reprints a quotation or puts it on the sale at today's prices and stock ("Convert to slip").

### US-18 Wholesale bill
1. Only the owner or chosen staff mark a sale Wholesale; the buyer's name is required.
2. Lines take the wholesale price; the bill type is `wholesale` and prints "WHOLESALE INVOICE" with the buyer.

### US-19 Batch choice, alternatives, favourites
1. Earliest expiry is taken first; a selected line can be moved to another unexpired batch (F8).
2. "Alternatives F4" lists other items with the same generic name, cheapest first, with stock.
3. The owner puts up to 12 items on buttons on the Sale screen (Settings > Favourite items).

---

## Risks
- **R-01 Glenzsoft export format unknown (OQ-16):** may delay migration tool. Mitigation: provide CSV importer first, add native importer later.
- **R-02 SQLite single-writer bottleneck:** 3 counters + background worker. Mitigation: `BEGIN IMMEDIATE` + retry; keep write transactions < 50 ms; measure in QA.
- **R-03 AES key management on Windows:** key must survive service restarts and OS reinstalls. Mitigation: DPAPI-protected keyfile stored under `%ProgramData%\MadaraPOS` with explicit owner-driven backup.
- **R-04 Discount override policy (OQ-02):** stacking rules not yet confirmed. Spec assumes non-stacking; revisit before go-live.
- **R-05 Schedule III scope (OQ-07):** list of drugs flagged `is_schedule3` is a data task owned by the pharmacist; code is ready.
- **R-06 Hardware variance on counter PCs (OQ-13, OQ-18):** 32-bit vs 64-bit unknown. Mitigation: ship AnyCPU WinForms binaries, test on both.

---

## Open questions the owner must resolve before go-live
See `OPEN-QUESTIONS.md` for the full list. Items that block Release 1 sign-off: OQ-01, OQ-02, OQ-07, OQ-13, OQ-16, OQ-17, OQ-20.
