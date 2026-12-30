# Madara Pharmacy POS - HTTP API Contract (Release 1)

Base URL: `http://<main-pc>:5100/api/v1` (on the main PC itself, `http://localhost:5100/api/v1`)
Transport: HTTP/JSON. Run by hand the service listens on localhost only; the installer opens it to the LAN.
Auth: `Authorization: Bearer <token>` plus `X-Station: <station>` on every call after login; the token works only with the station that signed in. Tokens are held in memory, so a service restart signs everyone out.
Errors: `{ error: string, code?: string }`. Codes: `locked`, `price_mismatch`, `no_price`, `discount_override_required`, `shift_required`, `payment_insufficient`, `overpaid`, `card_number_rejected`, `cancel_window_elapsed`, `already_returned`, `non_returnable`, `over_return`, `last_owner`, `card_company_required`, `over_refund`.
Money: all `_cents` fields are `INTEGER` (LKR x 100). Percent fields are basis points (`2000` = 20.00%).
Timestamps: ISO-8601 UTC strings, e.g. `2026-12-30T07:15:21.123Z`.
Common errors: `400` validation, `401` missing/invalid token, `403` role denied, `404` not found, `409` concurrency/stock conflict, `422` business rule violation, `500` internal.

---

## 1. Auth

### POST /auth/login
- Role: public
- Request: `{ username: string, pin: string, station: string }`
- Response 200: `{ token: string, user: { id: int, username: string, display_name: string, role: string, roles: string[], can_manage_stock: bool }, shift_id: int|null, expires_at: string }`
- Errors: 400 invalid body, 401 bad credentials, 403 inactive user.

### POST /auth/logout
- Role: any authenticated
- Request: `{}`
- Response 204: empty
- Errors: 401.

---

## 2. Items

### GET /items/search
- Role: assistant | preparer | cashier | pharmacist | owner
- Query: `q: string (code|barcode|name|generic), limit: int=25, offset: int=0, include_cost: bool=false`
- Response 200: `{ total: int, items: [{ id, code, name, generic_name, manufacturer, rack_location, pack_size, unit_name, is_schedule3, selling_price_cents, wholesale_price_cents, on_hand_qty, nearest_expiry: string|null, cost_cents?: int }] }`
- `cost_cents` is included only when `include_cost=true` AND the caller is the owner or chosen staff.
- Errors: 400, 401, 403.

### GET /items/{id}
- Role: assistant+ (cost stripped for assistant)
- Response 200: full item record, current `item_prices`, categories, barcodes.
- Errors: 401, 403, 404.

### GET /items/{id}/batches
- Role: assistant | preparer | cashier | pharmacist | owner
- Query: `include_expired: bool=false`
- Response 200: `{ batches: [{ id, batch_no, expiry_date, remaining_qty, available_qty, damaged_qty, cost_cents?: int }] }`
- `remaining_qty` and `available_qty` are sellable units; `damaged_qty` is set aside and never sold or reserved. `GET /items` rows also carry `damaged_qty`.
- `available_qty = remaining_qty - sum(open stock_reservations.qty)`. `cost_cents` only for the owner and chosen staff. `include_empty=true` also lists batches with nothing left.
- Errors: 401, 403, 404.

---

## 3. Slips

### POST /slips
- Role: assistant | preparer | cashier
- Request: `{ prescription_id: int|null, lines: [{ item_id: int, batch_id: int, qty: int, unit_price_cents: int }] }`
- Response 201: `{ id, slip_no, status, expires_at, lines: [...] }`
- Behaviour: opens `BEGIN IMMEDIATE`, inserts slip + lines, inserts `stock_reservations` per line, returns slip_no (barcode).
- Errors: 400, 401, 403, 409 (stock insufficient after re-check), 422 (expired batch).

### GET /slips/{id}
- Role: assistant+
- Response 200: slip + lines + reservation status.
- Errors: 401, 404.

### GET /slips?status=open&cashier=unassigned
- Role: cashier | owner
- Response 200: `{ slips: [...] }`
- Each slip: `id`, `slip_no`, `status`, `expires_at`, `created_at`, `created_by` (display name), `total_cents`. Newest first, at most 100.

### POST /slips/{id}/cancel
- Role: preparer | cashier | owner
- Request: `{ reason: string }`
- Response 200: `{ status: "cancelled" }`
- Side effect: releases reservations.
- Errors: 401, 403, 404, 409 (already paid).

### POST /internal/slips/expire (background worker, loopback-only)
- Role: service-internal (no bearer; refused from non-loopback)
- Request: `{}`
- Response 200: `{ expired_count: int }`
- Marks `open` slips with `expires_at < now()` as `expired` and releases reservations.

---

## 4. Bills

### POST /bills
- Role: cashier | owner
- Request: `{ slip_id: int, type: string, discount_type: string, discount_value: int, discount_reason?: string, payments: [{ method: string, amount_cents: int, reference?: string, card_last4?: string }] }`
- Response 201: `{ id, bill_no, status: "paid", gross_cents, net_cents, change_cents, paid_at }`
- Behaviour: `BEGIN IMMEDIATE`; re-validates reservations, decrements `batches.remaining_qty`, deletes reservations, inserts bill + lines + payments, marks slip `paid`.
- Errors: 400, 401, 403, 409 (slip not open / stock race), 422 (sum(payments) < net).

### POST /bills/{id}/dispense
- Role: pharmacist | owner
- Request: `{ notes?: string }`
- Response 200: `{ id, status: "dispensed", dispensed_at, pharmacist_id }`
- Errors: 401, 403, 404, 409 (not in `paid` state).

### POST /bills/{id}/cancel
- Role: owner
- Request: `{ reason: string, return_to_stock: bool }`
- Response 200: `{ bill: {...}, credit_note: { id, cn_no, total_cents } }`
- Rule: only within 24 h of `paid_at`; creates credit note; if `return_to_stock=true`, increments batches.
- Errors: 401, 403, 404, 409 (outside 24 h window → 422).

### GET /bills/{id}
- Role: cashier | pharmacist | owner
- Response 200: bill + lines + payments. Pharmacist response omits `cost_cents` derived fields.

---

## 5. Credit notes

### POST /credit-notes
- Role: cashier | owner
- Request: `{ original_bill_id: int|null, reason: string, lines: [{ item_id, batch_id?, qty, unit_price_cents, return_stock: bool }] }`
- Response 201: `{ id, cn_no, total_cents, status: "open" }`
- Errors: 400, 401, 403, 404, 422.

---

## 6. GRN

### POST /grns
- Role: owner or chosen staff (`can_manage_stock`), any role; others 403 `not_chosen`
- More fields: see "Supplier invoices on goods received" below.
- Request: `{ supplier_id, invoice_no, invoice_date, lines: [{ item_id, batch_no, expiry_date, ordered_qty, received_qty, free_qty, unit_cost_cents, selling_price_cents, wholesale_price_cents }] }`
- Response 201: `{ id, status: "pending" }` (stock not yet added)
- Errors: 400, 401, 403.

### POST /grns/{id}/confirm
- Role: owner or chosen staff
- Request: `{}`
- Response 200: `{ id, status: "confirmed", batches_created: int }`
- Side effect: creates/updates `batches`, inserts new `item_prices` row per line.
- Errors: 401, 403, 404, 409 (already confirmed).

---

## 7. Shifts

### POST /shifts/open
- Role: cashier | pharmacist | owner
- Request: `{ opening_cash_cents: int, notes?: string }`
- Response 201: `{ id, opened_at }`
- Errors: 401, 403, 409 (shift already open for this user).

### POST /shifts/{id}/close
- Role: cashier | owner (must be the opener or owner)
- Request: `{ counted_cash_cents: int, notes?: string }`
- Response 200: `{ id, expected_cash_cents, counted_cash_cents, variance_cents, closed_at }`
- Errors: 401, 403, 404, 409 (already closed).

### GET /shifts/current
- Role: any authenticated
- Response 200: `{ id, opened_by, opened_at, opening_cash_cents, bills_count, bills_net_cents }` or `{ current: null }`.

---

## 8. Settings

### GET /settings
- Role: owner
- Response 200: `{ settings: [{ key, value, updated_at, updated_by }] }`

### PUT /settings/{key}
- Role: owner
- Request: `{ value: string }`
- Response 200: `{ key, value, updated_at }`
- Audit: writes before/after to `audit_log`.
- Errors: 400, 401, 403, 404.

---

## 9. Users

### GET /users
- Role: owner
- Response 200: `{ users: [{ id, username, display_name, role, roles, active, created_at, can_manage_stock }] }`
- A person may hold several roles (`roles`). `role` is the main one and is `owner` whenever owner is held.
- Every `Role:` line in this document passes if the caller holds any of the listed roles.

### POST /users
- Role: owner
- Request: `{ username, display_name, pin, roles: string[], can_manage_stock? }` (`role: string` alone is read as that one role)
- At least one role, each of assistant | preparer | cashier | pharmacist | owner.
- Response 201: `{ id, username, display_name, role, roles, active, can_manage_stock }`
- Errors: 400 (no role or unknown role), 401, 403, 409 (username taken).

### PATCH /users/{id}
- Role: owner
- Request: `{ display_name?, pin?, roles?, active?, can_manage_stock? }` (`roles` replaces the whole set)
- Only an owner may grant or remove the owner role (the endpoint is owner only).
- Changing roles, PIN or deactivating signs the person out. Role changes are written to the audit log.
- Response 200: user record.
- Errors: 400, 401, 403, 404, 422 `last_owner` (the last active owner keeps the owner role).

---

## 10. Prescriptions

### POST /prescriptions
- Role: assistant | preparer | pharmacist | owner
- Request: `{ patient_name: string, patient_age?: int, doctor_name?: string, slmc_no?: string, notes?: string, lines: [{ item_id, dose, duration_days, instructions }] }`
- Response 201: `{ id, created_at }`
- Behaviour: service encrypts `patient_name` and `notes` with AES-256-GCM using the data key; stores ciphertext in `_enc` columns.
- Errors: 400, 401, 403.

### GET /prescriptions/{id}
- Role: pharmacist | owner (decrypts and returns plaintext)
- Response 200: full prescription + lines.
- Errors: 401, 403, 404.

---

## 11. Reports (read-only)

### GET /reports/daily-summary?date=YYYY-MM-DD
- Role: owner
- Response 200: `{ date, bills_count, gross_cents, discount_cents, net_cents, by_payment_method: [{ method, amount_cents }], returns_cents }`

### GET /reports/cashier-summary?shift_id=int
- Role: cashier (own shift) | owner (any)
- Response 200: `{ shift_id, cashier, bills_count, gross_cents, net_cents, cash_in_cents, card_in_cents, variance_cents }`

### GET /reports/expiring-batches?within_days=int
- Role: preparer | pharmacist | owner
- Response 200: `{ batches: [{ item_id, item_name, batch_no, expiry_date, remaining_qty, days_to_expiry }] }`

---

## Concurrency & conflict rules
- All stock-mutating writes (`POST /slips`, `POST /bills`, `POST /slips/{id}/cancel`, `POST /grns/{id}/confirm`, `POST /credit-notes`, `POST /bills/{id}/cancel`) run inside `BEGIN IMMEDIATE`.
- If a concurrent writer holds the lock, the service retries up to 3 times with 50 ms backoff before returning `409`.
- Clients MUST retry `409` only once and surface a user-visible message.

---

## 12. Changes and additions made during Release 1

Where this section differs from the text above, this section is what the service does.

- `GET /items/search` also returns `barcode_item_id` (set when `q` is a barcode) and `available_qty` per item.
  `cost_cents` is only ever sent to the owner and chosen staff (users with `can_manage_stock`).
- `POST /items` (owner and chosen staff): `{ code, name, generic_name?, unit_name?, pack_size?, barcode?, is_schedule3?, is_non_returnable?, allowed_discount_bps? }`
- `GET /suppliers`, `POST /suppliers` (preparer, owner, chosen staff): `{ name, phone?, address? }`
- `GET /slips?slip_no=SL000001` (cashier, owner). Slip lines include `name`, `batch_no`, `expiry_date`.
- `POST /slips` refuses a price that is not the current selling price (422 `price_mismatch`).
- `POST /bills` accepts `override_username` and `override_pin` (owner) for a discount above the limit.
  `discount_type` is `percent` (value in basis points) or `fixed` (value in cents).
- `GET /bills?bill_no=BL000001` and `GET /bills/{id}` also return `discount_cents`, `discount_reason`, `cashier`,
  `dispensed_at`, `receipt_header`, `receipt_footer`, `lines`, `payments`.
- `POST /credit-notes` also allows assistant when the setting `assistant_can_create_credit_notes` is `1`.
- `POST /shifts/{id}/cash-movements` (cashier, owner): `{ type: paid_in|paid_out|petty|expense, amount_cents, reason }`
- `GET /prescriptions?slmc_no=&from=&to=` (pharmacist, owner). Prescriptions are an optional record; no sale needs one.
- `GET /shop` (any signed-in role): `{ shop_name, shop_address, shop_phone, shop_email, expiry_alert_bands }`
  (the bands, e.g. `30,60,90`, colour the expiry bar at the Sale screen).
- `POST /bills`, `GET /bills/{id}` and each row of `GET /bills` return `order_no` (int; null only on bills made before shifts
  were required). `POST /bills` answers 409 `shift_required` when the caller has no open shift.
  A single bill also returns `shop` with the four fields above.
- `GET /labels/settings` (assistant, preparer, pharmacist, owner): `{ settings: { label_frequencies, ... } }`, only the
  `label_*` phrase lists, one phrase per line. Label contents, including the patient name, are never sent to the service.
- `GET /backup/status` (any signed-in user): `{ state, last_run, uploaded, warning, targets }` (`warning`: the backup was made but, for example, carries no owner PIN), where `targets` has
  `local`, and `drive`, `second`, `rclone` when configured, each `{ state, last_success }`.
- `POST /backup/run` (owner): the full status, with the file path and error texts.
  `GET /reports/daily-summary` also returns `backup_status`.
- `GET /items?filter=all|low|out|expiring|expired&q=&limit=50&offset=` (preparer, pharmacist, owner):
  `{ total, counts: { all, low, out, expiring, expired }, items: [ item + min_stock, expired_qty, expiring_qty ] }`
- `GET /bills?from=&to=&status=paid|dispensed|cancelled&q=` without `bill_no` (cashier, pharmacist, owner):
  `{ bills: [...], counts: { <status>: n } }`, newest first, at most 200. Dates default to today.
- `GET /reports/dashboard` (owner): today's and yesterday's totals, `week`, `methods`, `top_items`,
  stock counts, `stock_alerts`, `expiry`.

## 13. Sales and stock reports

Both are owner only (403 for every other role). Money is integer cents; dates are the main PC's local dates.

### GET /reports/sales?from=YYYY-MM-DD&to=YYYY-MM-DD&group=day|week|month&user_id=int&method=string&sale_type=retail|wholesale

All parameters are optional: `from` defaults to today, `to` to `from`, `group` to `day`.
400 for a bad date, `from` after `to`, more than 400 days, an unknown `group` or `method`, or a `user_id`
that is not a positive number. `method` is one of the `bill_payments.method` values.

```
{ "from", "to", "group",
  "totals":  { "bills", "gross_cents", "discount_cents", "net_cents", "returns_cents", "average_cents" },
  "series":  [ { "start", "bills", "net_cents" } ],          // every bucket in the range, zeros included
  "methods": [ { "method", "bills", "amount_cents" } ],      // cash is net of change
  "staff":   [ { "user_id", "name", "bills", "gross_cents", "discount_cents", "net_cents",
                 "returns_cents", "average_cents" } ],
  "top_items": [ { "item_id", "name", "qty", "sales_cents", "profit" } ],          // 10 at most, by net value
  "top_profit_items": [ ... ] }                                                    // 10 at most, by profit
```

`totals`, every `series` and `staff` entry and every top item carry
`"profit": { "sales_cents", "cost_cents", "profit_cents", "margin_bps" }` (`margin_bps` null without sales), worked
out as in `docs/specs/reports.md`, "Profit". `sales_cents` of a top item is its line value before the bill discount.
`sale_type` keeps counter (`retail`) or `wholesale` bills and their returns; anything else is 400.

- Sales count every bill paid in the range, cancelled ones included, as the daily summary does.
  Refunds, cancellations among them, are in `returns_cents` by the date the credit note was issued.
- `user_id` is the cashier who took the payment and saved the bill, not whoever made the slip (OQ-32). A return counts for the cashier of its bill, or for the issuer
  when it has no bill.
- `method` keeps whole bills (and their returns) that were paid wholly or partly that way; `methods`
  then lists only the amount taken by that method. Returns without a bill are left out.
- `week` starts on Monday; `start` is the first day of the week or month, which may be before `from`.
- `top_items` leaves cancelled bills out; `sales_cents` is before the bill discount.

### GET /reports/stock

The stock as it is now.

```
{ "cost_cents", "retail_cents",        // unexpired units at batch cost and at the current selling price
  "expired_cost_cents", "low_count", "out_count", "expiring_count", "expired_count",   // as on the dashboard
  "damaged_qty", "damaged_cost_cents",   // damaged units of any date, at batch cost; in none of the figures above
  "expiry": [ { "month", "batches", "qty", "cost_cents" } ] }   // "" = already expired, then 12 months
```

### GET /reports/medicines

How each medicine is selling. Takes `from`, `to`, `group`, `user_id` and `method` as `/reports/sales` does, and:

| parameter | meaning |
|---|---|
| `q` | code or barcode exactly, or part of the name or generic name, as in item search |
| `manufacturer`, `rack` | exact value |
| `supplier_id` | medicines received from that supplier (confirmed GRNs, or imported opening stock) |
| `schedule3` | `1` for Schedule III only |
| `item_id` | one medicine; totals and series are then its own |
| `moving` | `all` (default), `selling`, `not_selling` (active items with nothing sold in the range) |
| `sort` | `qty` (default), `net`, `name`, `profit` |
| `sale_type` | `retail` or `wholesale`, as for `/reports/sales` |
| `limit`, `offset` | `limit` defaults to 500 and is capped there |
| `format` | `pivot` for the export |

400 for anything else, as for `/reports/sales`.

```
{ "from", "to", "group", "days", "total", "limit", "offset",        // total = medicines before paging
  "totals": { "medicines_sold", "qty", "returned_qty", "net_cents", "bills",
              "cost_cents", "profit_cents", "margin_bps" },                         // all pages
  "items":  [ { "item_id", "code", "name", "generic_name", "manufacturer", "qty", "returned_qty", "net_cents",
                "bills", "avg_per_day", "on_hand_qty", "last_sold", "cost_cents", "profit_cents", "margin_bps" } ],
  "series": [ { "start", "qty", "net_cents" } ] }                    // every bucket, all pages
```

With `format=pivot`: `{ "from", "to", "group", "total", "columns": [start], "rows": [ { "item_id", "code",
"name", "total", "values": [units per column] } ] }`, paged the same way.

- Cancelled bills are left out. `net_cents` is the line value less its share of the bill discount, less refunds
  dated in the range.
- `returned_qty` is by the date of the credit note and is not taken off `qty`. Credit notes of
  cancelled bills are left out. `user_id`, `method` and `sale_type` apply to returns as in `/reports/sales`.
- A medicine no longer on sale is listed only if it was sold or returned in the range.
- `avg_per_day` is `qty` over the days in the range, 2 decimals. `on_hand_qty` is unexpired units now.
  `last_sold` is the latest local date it was ever sold (absent if never).

### GET /reports/medicines/filters

Owner only. `{ "manufacturers": [..], "suppliers": [ { "id", "name" } ], "racks": [..] }`, inactive suppliers included.

### Product edit, stock adjustment, chosen staff, expiry bands

"Chosen" means the owner or a user with `can_manage_stock`; anyone else gets 403.

- `POST /users`, `PATCH /users/{id}` (owner) accept `can_manage_stock` (bool). Users and the login response return it.
- `GET /items/{id}/details` (chosen): `{ id, code, name, generic_name, manufacturer, rack_location, unit_name, pack_size, min_stock,
  max_stock, expiry_notice_days, is_non_returnable, active, allowed_discount_bps, selling_price_cents, wholesale_price_cents,
  cost_cents, barcodes: [] }`
- `PUT /items/{id}` (chosen): any of the fields above except `id` and `code`; a field left out is unchanged, `barcodes` replaces the
  list. A price or discount change adds an `item_prices` row. 409 `barcode_used`. Returns the details; audited before and after.
- `POST /items` is also open to chosen staff, and takes `details` (the PUT body, chosen only) to save everything at once.
- `GET /items` is also open to chosen staff; `filter=inactive` lists inactive items and `counts.inactive` counts them.
- `POST /stock-adjustments` (chosen): `{ lines: [{ batch_id, counted_qty | qty_change, expected_qty?, reason, note? }] }`,
  reason `counted|damaged|expired|recalled|other`. All lines or none. 409 `below_reserved`, 409 `stock_changed` (the batch no
  longer holds `expected_qty`). 201 `{ adjustments: [...] }`.
  Units taken off with reason `damaged` are moved to the batch's damaged figure ("Move to damaged"), not thrown away.
  A line with `from_damaged: true` writes off damaged units: its quantities and `expected_qty` are the damaged figure, and it
  can only go down. Each adjustment returns `damaged_change`.
- `GET /stock-adjustments?limit=50` (chosen): newest first, `{ adjustments: [{ id, item_id, code, name, batch_id, batch_no,
  expiry_date, qty_before, qty_after, qty_change, damaged_change, reason, note, user, adjusted_at }] }`
- `GET /reports/expiring-batches?band=N`: N is one of the `expiry_alert_bands` setting figures and selects the batches after the
  band below it. The response adds `band` to each batch and `bands: [{ days, from, count }]`.

## 14. Held sales, quotations, wholesale, alternatives, favourites

"Sellers" below are assistant, preparer, cashier and owner.

- `POST /slips` (sellers; the owner is new) also takes `hold`, `hold_name` (up to 30), `wholesale`, `buyer_name`.
  Wholesale: owner or chosen staff (403 `wholesale_not_allowed`), `buyer_name` required, lines priced at the wholesale price.
- A held slip is left out of `GET /slips`, and `POST /bills` answers 409 `slip_held`. It expires like any slip.
- `GET /holds` (sellers): `{ holds: [ { id, slip_no, name, expires_at, created_by, wholesale, buyer_name, total_cents } ] }`
- `POST /holds/{id}/resume` (sellers): returns the slip with its lines; its stock stays reserved, the time limit starts
  again and it leaves the list. `POST /slips` with `resumed_slip_id` replaces it atomically (409 `hold_gone` if it was
  already saved or discarded). `POST /holds/{id}/discard` releases the stock. 404 not a held sale, 409 `hold_gone` taken or expired.
- Bills: `type` is `normal` (retail) or `wholesale`, taken from the slip; returned by `GET /bills` and
  `GET /bills/{id}`, the latter with `buyer_name`.
- `order_no` is one sequence for the whole shop per local day.
- `POST /quotations` (sellers) `{ lines: [ { item_id, qty } ], wholesale, buyer_name }` -> 201
  `{ id, quote_no, created_at, valid_until, wholesale, buyer_name, total_cents, created_by, lines }`. Reserves nothing.
  `GET /quotations` (latest 100, without lines), `GET /quotations/{id}`.
- `GET /items/{id}/alternatives` (any role): other active, priced items with the same generic name, cheapest first,
  in the shape of `/items/search`.
- `GET /favourites` (sellers): `{ items: [ item ] }` in button order. `PUT /favourites` (owner) `{ item_ids }`, at most 12.
- Setting `quote_valid_days` (1-999, default 7).

## Suppliers: dues, payments, returns

Money is integer cents. See docs/specs/suppliers.md. 403 for roles not listed.

- `POST /suppliers` also takes `credit_days` (0 to 365). `PATCH /suppliers/{id}` (preparer, owner): `{ name?, phone?, address?, credit_days? }`.
- `POST /grns` also takes `invoice_total_cents?`, `due_date?`, and on a line `packs`, `free_packs?`, `pack_cost_cents` in place of
  `received_qty` and `unit_cost_cents`. Response adds `invoice_total_cents`, `rounding_cents`.
- `GET /supplier-accounts` (preparer, owner): `{ suppliers: [ { id, name, phone, address, credit_days, outstanding_cents, overdue_cents, due_week_cents, credit_limit_cents } ] }`
- `credit_limit_cents` (0 = none) is also taken by `POST /suppliers` and `PATCH /suppliers/{id}`, from the owner only (403 for others).
- `GET /suppliers/{id}/credit` (owner and chosen staff): `{ outstanding_cents, credit_limit_cents, last_grn_no }` (`last_grn_no` null if none).
  The limit is a warning on the goods received screen; the service does not refuse anything because of it.
- `GET /suppliers/{id}/statement` (preparer, owner): `{ supplier, entries: [ { date, type: grn|return|payment, id, number, details, charge_cents, credit_cents, balance_cents } ], invoices: [ open ones: { grn_id, invoice_no, invoice_date, due_date, total_cents, paid_cents, open_cents } ], unallocated_cents }`
- `POST /supplier-payments` (owner): `{ supplier_id, amount_cents, method: cash|cheque|transfer, cheque_no?, cheque_date?, reference?, note?, allocations?: [ { grn_id, amount_cents } ] }` -> 201 `{ id, outstanding_cents }`. 422 `over_allocation`.
- `GET /suppliers/{id}/batches` (preparer, owner): stock from that supplier, `{ batches: [ { batch_id, name, batch_no, expiry_date, remaining, damaged, reserved, cost_cents } ] }`
- `POST /supplier-returns` (preparer, owner): `{ supplier_id, reason: expired|damaged|recalled|wrong_item|other, note?, lines: [ { batch_id, qty, from_damaged? } ] }` -> 201 the return note. A batch may appear once from sellable and once from damaged stock. 409 `insufficient_stock`, 422 `wrong_supplier`.
- `GET /supplier-returns/{id}` (preparer, owner): the return note, for a reprint.

## Supplier invoices on goods received

See docs/specs/supplier-invoices.md. Money is integer cents. All three below: owner and chosen staff.

- `POST /grns` also takes `invoice_gross_cents?`, `invoice_discount_cents?` (all discounts), `extra_discount_cents?` (the part on no
  line) and `invoice_total_cents?` (net); gross, discount and net are required (400) and each must equal the lines, else 422 `invoice_mismatch` with the difference.
  On a line: `pack_size?`, `loose_qty?`, `discount_bps?`, `retail_price_cents?` (MRP per pack), `supplier_code?`, `supplier_name?`,
  `line_no?` (the same number = batches of one priced line). The stored unit cost is after the line discount.
- `extra_discount_cents` may not exceed the gross (400).
- `POST /grns` also takes `vat_cents?` (net = gross - discount + VAT; not part of unit cost) and `cash_bill?` (recorded only).
  On a line, `retail_per_unit?`: `retail_price_cents` is per unit instead of per pack. Items return `mrp_per_unit`.
- `POST /grns/{id}/confirm` takes `paid_now?: { method: cash|cheque, cheque_no?, cheque_date? (default today), payee? }` and
  records a supplier payment of the net against the GRN in the same transaction; returns `payment_id` (null when not paid).
  `cheque_no` is at most 30 characters and `payee` at most 100 (400 if longer). A GRN that is already confirmed returns
  409 `already_confirmed`.
- `GET /reports/purchases?from=&to=` (owner): confirmed GRNs by invoice date, `{ from, to, rows, gross_cents,
  discount_cents, vat_cents, net_cents }`. Statement entries carry `vat_cents`; `GET /suppliers` returns `cheque_payee`.
- Staff who are not chosen get null `cost_cents`, `unit_cost_cents` and `total_cents` on `/suppliers/{id}/batches` and supplier returns.
- `GET /grns/check?supplier_id=&invoice_no=` -> `{ grns: [ { id, invoice_date, paid_cents, paid_method, cheque_no } ] }`: confirmed ones with that number.
- `GET /suppliers/{id}/items?q=` or `?item_id=` -> `{ items: [ { item_id, code, supplier_code, supplier_name } ] }`: exact match.
- Suppliers take and return `cheque_payee`; `POST /supplier-payments` takes `payee?` (cheques; default the supplier's).

## 14. Card company, cash refunds and bill inquiry (owner, 2026-12-30)

- `GET /card-companies` (cashier, owner): `{ companies: [string] }` from the setting `card_companies` (one per line;
  default Visa, Mastercard, Amex, Other; letters, spaces and `. & ' -` only).
- `POST /bills`: each payment with `method: "card"` needs `card_company` from that list (any letter case), else 422
  `card_company_required`. It is ignored on other methods. `GET /bills/{id}` returns it on each payment.
- `GET /bills?order_no=int&date=YYYY-MM-DD` (cashier, pharmacist, owner): one bill, as `GET /bills/{id}`. `date`
  defaults to today. 404 when there is none.
- `POST /bills/{id}/cancel` is unchanged: owner only (403 for others).
- `GET /credit-notes?cn_no=CN000001` (assistant, cashier, owner): `{ id, cn_no, total_cents, status, reason,
  issued_at, bill_no, refunded_cents, balance_cents, refunds: [{ amount_cents, by, at }] }`.
- `POST /credit-notes/{id}/refunds` (cashier, owner): `{ amount_cents }` -> 201 with the note as above. Runs inside
  `BEGIN IMMEDIATE`. It is recorded as a `paid_out` cash movement of the caller's open shift that names the note, so it
  comes off that shift's expected cash. 409 `over_refund` above the balance, 409 `shift_required` without an open
  shift, 409 for a cancelled note. Audited as `credit_note_refund`.
- `POST /shifts/{id}/close` also returns `cashier`, `bills`, `opened_at`, `opening_cash_cents`, `cash_in_cents`,
  `card_in_cents`, `cards: [{ company, bills, amount_cents }]` and `refunds_cents`.
- `GET /reports/cashier-summary` also returns `cards` and `refunds_cents`. `GET /reports/sales` also returns `cards`
  (empty when filtered to another method). Older card payments show as `Not recorded`.
- Database version 9: `bill_payments.card_company`, `cash_movements.credit_note_id`.
