# Madara Pharmacy POS - HTTP API Contract (Release 1)

Base URL: `http://<main-pc>:5100/api/v1` (on the main PC itself, `http://localhost:5100/api/v1`)
Transport: HTTP/JSON. Run by hand the service listens on localhost only; the installer opens it to the LAN.
Auth: `Authorization: Bearer <token>` plus `X-Station: <station>` on every call after login; the token works only with the station that signed in. Tokens are held in memory, so a service restart signs everyone out.
Errors: `{ error: string, code?: string }`. Codes: `locked`, `price_mismatch`, `no_price`, `discount_override_required`, `shift_required`, `payment_insufficient`, `overpaid`, `card_number_rejected`, `cancel_window_elapsed`, `already_returned`, `non_returnable`, `over_return`, `last_owner`, `card_company_required`, `over_refund`.
Money: all `_cents` fields are `INTEGER` (LKR x 100). Percent fields are basis points (`2000` = 20.00%).
Timestamps: ISO-8601 UTC strings, e.g. `2026-12-30T07:15:21.123Z`.
A response field whose value is null is left out.
Common errors: `400` validation, `401` missing/invalid token, `403` role denied, `404` not found, `409` concurrency/stock conflict, `422` business rule violation, `500` internal.
A request body over 1 MB is refused with `413`; a sign-in `station` over 64 characters with `400`.

---

## 1. Auth

### POST /auth/login
- Role: public
- Request: `{ username: string, pin: string, station: string }`
- Response 200: `{ token: string, user: { id: int, username: string, display_name: string, role: string, roles: string[], can_manage_stock: bool }, shift_id: int|null, expires_at: string }`
- Errors: 400 invalid body, 401 bad credentials (an unknown name is answered the same); the 3rd and 4th failures in 10 minutes say how many tries are left (2, then 1) and the 5th is 401 `locked` "locked for 15 minutes"; after that 403 `locked` (any name), 403 inactive user (only with the right PIN), 429 `too_many_attempts`.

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
- Response 200: the fields of one `/items/search` row. Barcodes and the editable fields are in `GET /items/{id}/details` (section 13); categories are not returned.
- Errors: 401, 403, 404.

### GET /items/{id}/batches
- Role: assistant | preparer | cashier | pharmacist | owner
- Query: `include_expired: bool=false`
- Response 200: `{ batches: [{ id, batch_no, expiry_date, remaining_qty, available_qty, damaged_qty, cost_cents?: int }] }`
- `remaining_qty` and `available_qty` are sellable units; `damaged_qty` is set aside and never sold or reserved. `GET /items` rows also carry `damaged_qty`.
- `free_qty` (batches and `GET /items` rows) is how many of the sellable units came free: invoice bonus units and expiry replacements. Paid units are taken as sold first. Free units cost nothing: profit and every stock, damaged and write-off value count paid units only.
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
- Response 200: `{ id, slip_no, status, expires_at, wholesale, lines: [...] }`. `status` `open` means the stock is still reserved.
- Errors: 401, 404.

### GET /slips?status=open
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
- Errors: 401, 403, 404, 409 (not in `paid` state, or `fully_returned`).

### POST /bills/{id}/cancel
- Role: owner
- Request: `{ reason: string, return_to_stock: bool }`
- Response 200: `{ bill: { id, status: "cancelled" }, credit_note: { id, cn_no, total_cents, status }, account_reversed_cents }`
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
- Role: cashier | pharmacist | owner (must be the opener or owner)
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

The SMS settings (`sms_*`) are neither listed nor changed here; see `/sms` in section 19.

### PUT /settings/{key}
- Role: owner
- Request: `{ value: string }`
- Response 200: `{ key, value }`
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
- Changing roles, PIN or deactivating signs the person out; a value sent unchanged does not. Changing `can_manage_stock`
  takes effect at once in the service; responses to that person then carry `X-Permissions-Changed: 1`, and the counter
  signs them out at the next change of screen.
  Role changes are written to the audit log.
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
- `GET /slips?slip_no=SL000001` (cashier, owner). Slip lines include `name`, `batch_no`, `expiry_date`. A loaded slip and a bill also give each line `mrp_cents`, the printed retail of one unit from the latest confirmed delivery of that batch (null when none recorded it).
- `POST /slips` refuses a price that is not the current selling price (422 `price_mismatch`).
- `POST /bills` accepts `override_username` and `override_pin` (owner) for a discount above the limit.
  `discount_type` is `percent` (value in basis points) or `fixed` (value in cents).
- `GET /bills?bill_no=BL000001` and `GET /bills/{id}` also return `discount_cents`, `discount_reason`, `cashier`,
  `dispensed_at`, `returned_in_full`, `receipt_header`, `receipt_footer`, `lines`, `payments`.

- `GET /bills?bill_no=BL000001` and `GET /bills/{id}` also return `discount_cents`, `discount_reason`, `cashier`, `fully_returned`,
  `dispensed_at`, `receipt_header`, `receipt_footer`, `lines`, `payments`.
- `POST /credit-notes` also allows assistant when the setting `assistant_can_create_credit_notes` is `1`.
- `POST /shifts/{id}/cash-movements` (cashier, owner): `{ type: paid_in|paid_out|petty|expense, amount_cents, reason, request_id? }` -> 201 `{ id, already_saved_at? }` (set on a repeat). A repeat of `request_id` (a GUID) returns the first `id` and records nothing; with anything else changed, 409 `request_reused`.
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
  `{ bills: [...], counts: { <status>: n } }`, newest first, at most 200. Dates default to today. A paid bill returned
  in full is not in `status=paid` and is counted as `returned` (its own status stays `paid`).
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
  "paid_qty", "free_qty",                // unexpired units: paid for, and free (bonus and replacements)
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
  max_stock, expiry_notice_days, is_non_returnable, active, is_schedule3, allowed_discount_bps, selling_price_cents, wholesale_price_cents,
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
- `POST /free-stock` (chosen): free units for expired products, with no invoice: `{ item_id, batch_no, expiry_date, qty, supplier_id,
  rep_name?, replaces_batch_id?, note? }` -> 201 `{ id, batch_id }`. A new batch costs 0; a batch with the same number and expiry
  keeps its cost and supplier. No price row and nothing owed. 422 for an unknown item or supplier, or a replaced batch that has not expired.
- `GET /stock-adjustments?limit=50` (chosen): newest first, `{ adjustments: [{ id, item_id, code, name, batch_id, batch_no,
  expiry_date, qty_before, qty_after, qty_change, damaged_change, reason, note, user, adjusted_at }] }`
- `GET /reports/expiring-batches?band=N`: N is one of the `expiry_alert_bands` setting figures and selects the batches after the
  band below it. The response adds `band` to each batch and `bands: [{ days, from, count }]`.
- Expired batches with stock (active items) are listed too, with negative `days_to_expiry` and `band` 0, unless a band is
  asked for; `band=expired` gives only them. The response adds `expired: { batches, items }`; `items` matches the
  dashboard's `expired_count`.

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
- `GET /supplier-accounts` (preparer, owner): `{ suppliers: [ { id, name, phone, address, credit_days, cheque_payee, outstanding_cents, overdue_cents, due_week_cents, credit_limit_cents } ] }`
- `credit_limit_cents` (0 = none) is also taken by `POST /suppliers` and `PATCH /suppliers/{id}`, from the owner only (403 for others).
- `GET /suppliers/{id}/credit` (owner and chosen staff): `{ outstanding_cents, credit_limit_cents, last_grn_no }` (`last_grn_no` null if none).
  The limit is a warning on the goods received screen; the service does not refuse anything because of it.
- `GET /suppliers/{id}/statement` (preparer, owner): `{ supplier, entries: [ { date, type: grn|return|payment, id, number, details, charge_cents, credit_cents, balance_cents } ], invoices: [ open ones: { grn_id, invoice_no, invoice_date, due_date, total_cents, paid_cents, open_cents } ], unallocated_cents }`
  Staff who are not chosen get no `credit_cents` on returns, no `balance_cents` from the first return onward and no `unallocated_cents`.
- `POST /supplier-payments` (owner): `{ supplier_id, amount_cents, method: cash|cheque|transfer, cheque_no?, cheque_date?, reference?, note?, allocations?: [ { grn_id, amount_cents } ], request_id? }` -> 201 `{ id, outstanding_cents, already_saved_at? }` (set on a repeat). 422 `over_allocation`. A repeat of `request_id` (a GUID) returns the first `id` and records nothing; with anything else changed, 409 `request_reused`.
- `GET /suppliers/{id}/batches` (preparer, owner): stock from that supplier, `{ batches: [ { batch_id, name, batch_no, expiry_date, remaining, damaged, reserved, cost_cents } ] }`
- `POST /suppliers/{id}/deactivate` (owner): soft, audited; 409 `balance_open` while anything is owed either way, 409 `order_open` while a purchase order is draft, sent or part received, 409 `grn_pending` while a GRN waits to be confirmed (confirming one for a removed supplier is 409 `supplier_removed`). The supplier leaves `/suppliers` and `/supplier-accounts`; new GRNs, payments and returns answer 422. The owner brings it back with `POST /suppliers` and the same name (others 409).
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
  issued_at, bill_no, refunded_cents, balance_cents, refundable_cents, refunds: [{ amount_cents, by, at }] }`.
- `POST /credit-notes/{id}/refunds` (cashier, owner): `{ amount_cents }` -> 201 with the note as above. Runs inside
  `BEGIN IMMEDIATE`. It is recorded as a `paid_out` cash movement of the caller's open shift that names the note, so it
  comes off that shift's expected cash. 409 `over_refund` above the balance, 409 `shift_required` without an open
  shift, 409 for a cancelled note, 409 `refund_needs_bill` for a note made without the original bill (no override). Audited as `credit_note_refund`.
- `POST /shifts/{id}/close` also returns `cashier`, `bills`, `opened_at`, `opening_cash_cents`, `cash_in_cents`,
  `card_in_cents`, `cards: [{ company, bills, amount_cents }]`, `refunds_cents`, `paid_in_cents`, `paid_out_cents`, `petty_cents` and `expense_cents`.
- `GET /reports/cashier-summary` also returns `cards` and `refunds_cents`. `GET /reports/sales` also returns `cards`
  (empty when filtered to another method). Older card payments show as `Not recorded`.
- Database version 9: `bill_payments.card_company`, `cash_movements.credit_note_id`.

## 16 Purchasing and prices (WP-B)

All need a token. "Buyer" = owner or chosen staff (`users.can_manage_stock`). Money is cents, percentages basis points.

- `GET /purchase-orders?status=open|all&supplier_id=` (buyer): `{ orders: [order without lines] }`, newest first, up to 500.
  Open = `draft`, `sent`, `part_received`. `GET /purchase-orders/{id}`: `{ id, po_no, supplier_id, supplier, status, note,
  created_at, created_by, sent_at, total_cents, line_count, lines: [{ item_id, code, name, unit_name, pack_size, qty,
  received_qty, unit_cost_cents, amount_cents, outstanding }] }`. The cost is the supplier's last, an estimate. `outstanding` is the units still to come.
- `POST /purchase-orders` (buyer) `{ supplier_id, note, lines: [{ item_id, qty }], append_to_draft }` -> 201 order.
  Quantities are units. `append_to_draft` adds to the supplier's latest draft when there is one; 409 `po_full` when that
  would pass 500 lines.
- `PUT /purchase-orders/{id}` (buyer): `{ note, lines }`, drafts only (409 `not_draft`). The supplier cannot change.
- `POST /purchase-orders/{id}/send` (draft), `/cancel` (draft, sent), `/close` (part_received); else 409 `wrong_status`.
- `POST /grns` also takes `purchase_order_id`: the order must be `sent` or `part_received` (409 `po_not_open`) and of the
  same supplier (422 `po_supplier`). Confirming adds each item's paid units (not bonus) to the order's lines; all lines
  met makes it `received`, otherwise `part_received`. An order changes no stock and no dues.
- `GET /reorder-suggestions?supplier_id=` (buyer or preparer): `{ sales_days, cover_days, items: [{ item_id, code, name,
  supplier_id, supplier, sold_qty, on_hand, on_order, min_stock, max_stock, need_qty, pack_size, packs, order_qty,
  unit_cost_cents, amount_cents }] }`. Cost fields are null unless the caller is a buyer. Settings `reorder_sales_days`
  (30), `reorder_cover_days` (14).
- `GET /prices/bulk-filters` (buyer): `{ suppliers: [{id,name}], categories: [{id,name}], manufacturers: [string] }`.
- `POST /prices/bulk-preview` (buyer) `{ supplier_id, manufacturer, category_id, q, all, mode: "percent"|"margin",
  selling_bps, wholesale_bps, round_to_cents: 0|100|500|1000 }` -> `{ rows: [{ item_id, code, name, cost_cents,
  old_selling_cents, new_selling_cents, old_wholesale_cents, new_wholesale_cents, retail_cents, below_cost, off_retail }],
  token, skipped }`. Only items whose price would change. Saves nothing.
- `POST /prices/bulk-apply` (buyer): the same body plus `token` -> `{ changed }`. One transaction: an `item_prices` row per
  item (`change_reason` `bulk`) and one `price_bulk` audit entry. 409 `preview_stale` when the result has changed.
- `GET /reports/price-comparison?q=` (buyer): `{ total_items, rows: [{ item_id, code, name, supplier, cost_cents, date,
  selling_cents, margin_bps, cheapest }] }`, each supplier's last paid unit cost in 12 months, first 200 items.
- Database version 12: `purchase_orders`, `purchase_order_lines`, `grns.purchase_order_id`, `item_prices.change_reason`.

## 17 Money reports and banking (WP-C)

Owner only; every other role gets 403. Money is integer cents. Database version 13: `cheques`, `bank_accounts`,
`bank_deposits`.

- `GET /reports/profit-loss?from&to` (dates `yyyy-MM-dd`, today if empty, at most 400 days):
  `{ from, to, total_sales_cents, returns_cents, net_sales_cents, cost_cents, returned_cost_cents, gross_profit_cents,
  expenses: [{ reason, amount_cents }], expenses_cents, net_profit_cents }`. Down to gross profit as reports.md
  "Profit"; expenses are cash movements of type `expense` and `petty`.
- `GET /reports/exceptions?from&to&type&user_id`: `{ from, to, rows: [{ at, type, label, user_id, user, reference,
  details, amount_cents }] }`, newest first. Types: `cancelled_bill`, `discount_override`, `below_cost`, `off_mrp`,
  `price_change`, `stock_adjustment`, `return_without_bill`, `cash_refund`, `void_sale`, `reprint`, `denied`,
  `lockout`, `cash_difference`.
- `POST /bills/{id}/reprint` (cashier, owner): call after a copy of the receipt has gone to the printer; it is listed
  under `reprint`. 404 if there is no such bill.
- `POST /print-log` (the roles that can print the kind): `{ kind, reference?, item_id?, bill_line_id?, medicine? }` -> `{ again }`. `kind` is `label`
  (`bill_line_id`, or `item_id`, or for a typed label `medicine`), `grn`, `purchase_order`, `day_summary` (a date),
  `quotation` or `supplier_return` (these two are sent only when printed again). 404 if the reference does not exist. A
  print of something already printed is listed under `reprint`.
- `POST /bills` refuses a bill whose net is 0: 409 `zero_bill`.
- Supplier returns credit paid units only: return note lines have `free_qty`, and `GET /suppliers/{id}/batches` rows have
  `free` and `damaged_free`.
- `GET /reorder-suggestions` and `GET /reports/non-moving` take returns of sales made in the period off the units sold.
- `GET /cheques?direction=given|received&status&due_days&limit&offset&show`: `{ cheques: [{ id, direction, source_type, party, cheque_no,
  bank, due_date, amount_cents, status, status_date, status_by, details, bill_cancelled }], received_cents, given_cents,
  total, offset, open }`. Order: pending and deposited first, then the rest; each group by due date (none last), then id.
  `show={id}` (with a limit) gives the page holding that cheque, if the filters include it. `open` counts the pending and
  deposited cheques that pass the filters. `limit` (1 to 2000) gives one page from `offset` (0 or more, only with a limit); without it every
  cheque is sent. `total` counts all that pass the filters, and the money totals are of the pending and deposited cheques
  among all of them (not only the page), leaving out those of cancelled bills. Reading adds the cheques of supplier payments, bill payments and pay
  later settlements once each. `due_days` keeps pending or deposited cheques dated up to that many days ahead, overdue
  ones and those with no date.
- `POST /cheques { party, cheque_no, bank, due_date, amount_cents, note }` -> 201 `{ id }`: a received cheque entered
  by hand. The party is stored encrypted.
- `POST /cheques/{id}/status { status, date, note }`: `pending -> deposited -> cleared`; `bounced` from pending or
  deposited; `cancelled` from pending. Else 409 `wrong_status`. `date` is today if empty, never in the future, and for
  `cleared` or `bounced` not before the deposit date (400). Marking a received cheque `deposited` needs `account_id`
  (400 without) and records a cheque deposit.
- `bounced` means **not paid** (shown so on screen, OQ-151). Owner or preparer (a preparer also has `GET /cheques`, and
  nothing else here; other statuses answer 403). `note` is the reason, 1 to 100 characters. The amount goes back onto
  what the customer owes, or what we owe the supplier, by a reversal record. Returns `account`: `supplier`, `customer`,
  `no_account` (bill without a customer), `bill_cancelled` or `none` (cheque entered by hand). 409 `supplier_removed`.
  No other status change touches a balance or bill.
- A cheque of a cancelled bill (`bill_cancelled` in the list) is left out of the totals and cannot be deposited (422
  `bill_cancelled`). A bounced cheque is taken out of its deposit's `amount_cents` and the account's `deposited_cents`.
- `GET /bank-accounts`: `{ accounts: [{ id, bank, branch, account_name, account_no, deposited_cents }] }`;
  `POST /bank-accounts { bank, branch, account_name, account_no }` -> 201 `{ id }`, 409 if already listed.
- `POST /bank-accounts/{id}/deactivate` (owner): soft, audited; leaves `GET /bank-accounts`, deposits are kept, new deposits into it answer 422. Adding the same bank and number again brings it back.
- `GET /bank-deposits`: `{ deposits: [{ id, date, account, method, amount_cents, cheques, slip_no, note, by }] }`.
- `POST /bank-deposits { account_id, date, method: cash|cheque, amount_cents, cheque_ids, slip_no, note }` -> 201
  `{ id, amount_cents }`. A cheque deposit takes pending received cheques, adds them up and marks them deposited, all in
  one transaction.

## 19 Staff, messages, claims (WP-E)

All under /api/v1. Money is integer cents. Patient and message text is stored encrypted and never written to the audit log.

| Method and path | Roles | Body / query | Answer |
|---|---|---|---|
| GET /sms | owner | | `{enabled, sender_id, promo_sender_id, token_set, problem, held_count}`; the token is never returned; `problem` says why sending is stopped |
| PUT /sms | owner | `{enabled, sender_id, promo_sender_id, token}` (sender IDs: up to 11 letters or numbers; blank `token` keeps the saved one) | as GET; 400 on a bad value, or `enabled` without a sender ID and token. Audited without the token |
| POST /sms/held/send, /sms/held/discard | owner | | as GET /sms; releases or cancels the messages queued before SMS was first switched on or before a restore |
| POST /sms/test | owner | | `{message}` with the Bloomwire balance; 409 without a saved token; 502 `sms_failed` with the reason |
| POST /sms/test-send | owner | `{phone}` (Sri Lankan mobile) | `{message}`; one fixed English SMS, not kept in the outbox; 400 bad number; 409 without sender ID and token; 502 `sms_failed`. Audited without the number |
| GET /messages | owner | `status=` | `{provider, owner_phone_set, messages:[{id, channel, kind, customer_id, phone, body, status, attempts, last_error, created_at, sent_at}]}`; `provider` is absent while none is set (SMS off or no token) |
| POST /messages | owner | `{channel: sms\|whatsapp, customer_id or phone, kind: message\|promotion\|refill, body}` | 201 `{id}`; 400 without the consent the kind needs |
| POST /messages/{id}/cancel, /retry | owner | | cancel: queued or failed; retry: failed; else 409 |
| GET /reports/closing-message | owner | `date=` (today) | `{date, text, bills, sales_cents, returns_cents, methods, cancelled_bills, cancelled_cents, expected_cash_cents, counted_cash_cents, open_shifts}` |
| POST /reports/closing-message/send | owner | `date=` | 201 `{id}`; 409 without `owner_phone` |
| GET /attendance | all | `from=&to=` (this month), `user_id=` (owner) | `{from, to, clocked_in, records, days, months}`; others than the owner see their own |
| POST /attendance/clock-out | all | | `{id}`; 409 when not clocked in today |
| PUT /attendance/{id} | owner | `{clock_in, clock_out` (local `yyyy-MM-dd HH:mm`)`, reason}` | `{id}` |
| GET /targets | owner | `month=yyyy-MM` | `{month, shop_cents, staff:[{user_id, name, target_cents, rate_bps}]}` |
| PUT /targets | owner | `{month, user_id (0 = shop), amount_cents (0 = none)}` | |
| GET /commission | owner | `from=&to=` | `{staff:[{user_id, name, sales_cents, returns_cents, net_cents, rate_bps, commission_cents}]}` |
| PUT /commission/rates | owner | `{user_id, rate_bps 0..10000}` | |
| GET /reports/non-moving | owner | | `{days, count, value_cents, items:[{item_id, code, name, qty, value_cents, last_sold}]}` |
| GET /insurers | cashier, pharmacist, owner | | `{insurers:[{id, name, active}]}`; kept from before 2026-12-31, no screen or claim uses it |
| POST /insurers, PUT /insurers/{id} | owner | `{name, active}` | 409 on a name already listed |
| GET /claims, /claims/{id} | cashier, pharmacist, owner | `q=` claim or invoice number | claim(s) with bill lines, totals, `returns_cents`, `print_count` |
| POST /claims | cashier, pharmacist, owner | `{bill_id or bill_no, patient_name, patient_age (0..130), doctor}` | 201 claim (`patient_age` is null on claims made before it was asked); 409 for a cancelled bill, a fully returned one (`fully_returned`) or a bill that has a claim |
| POST /claims/{id}/print | cashier, pharmacist, owner | | call after the page has gone to the printer; `copy` true after the first; 409 if the bill was cancelled, or if it was fully returned and the claim was never printed |
| POST /claims/{id}/delete | owner | `{reason}` (1 to 100 characters) | erases the claim with its patient details; 400 if the reason names the patient or doctor; audit keeps claim id, bill id and reason; the bill may be claimed again |

SMS goes through Bloomwire (`api.unecast.com/v2`). `promotion` is sent from `promo_sender_id` only, at priority 0 (POST /messages
answers 400 `no_offers_sender` without one), the other kinds from `sender_id` at priority 2. A message fails at once when
Bloomwire rejects it (other 4xx), the number is not a Sri Lankan mobile or the channel is WhatsApp; network errors, timeouts and
5xx are tried 3 times; 429 ends the run without using a try. On 401 to 404 messages stay `queued` and nothing more is sent
until PUT /sms or a successful test. A retry after a timeout can send a message twice. A message cut off while sending becomes
`failed` ("interrupted, may have been sent"). `last_error` never holds Bloomwire's own text.

GET /reports/dashboard also answers `non_moving` (top 10 by cost value, with `count`) and `targets`
`{month, month_target_cents, month_net_cents, today_target_cents, today_net_cents}`.
Login clocks the user in unless the station starts with `phone-`. The closing message covers the shifts opened on its date, including sales after midnight. Closing the last open shift queues it
when `owner_phone` is set. Settings: `owner_phone`, `non_moving_days` (90).

## 18 Stock count and phone pages (WP-D)

Counting roles: preparer, pharmacist, owner and chosen staff (`can_manage_stock`). Post and cancel: owner and chosen staff.
No response carries a cost.

| Method and path | Body / query | Result |
|---|---|---|
| GET /stock-counts | | `{counts:[{id,name,scope,rack,supplier_id,supplier_name,status,created_by,created_at,closed_at,counted}], can_post}`; open first |
| GET /stock-counts/options | | `{racks:[..], suppliers:[{id,name}]}` |
| POST /stock-counts | `{name, scope: all\|rack\|supplier, rack?, supplier_id?}` | 201 count |
| GET /stock-counts/{id}/batches | `q` (code, barcode, name, batch no), `uncounted=true` | `{total, batches:[{batch_id,code,name,rack,batch_no,expiry_date,counted_qty,posted,seen}]}`, at most 100; no system quantity. Without `q`, batches with no stock and no figure are left out |
| GET /stock-counts/{id} | `review=true` | `{count, lines:[..], uncounted, can_post, revision}`; `revision`, `expected`, `difference`, `held`, `sold_during_count` only with review and for those who post |
| PUT /stock-counts/{id}/lines | `{lines:[{batch_id, counted_qty, seen}]}` or `{lines:[{note, counted_qty}]}`; `counted_qty: null` removes (`batch_id`, or `line_id` for a note) | count. 400 `out_of_scope`, 409 `line_posted`, `count_closed`, `stock_moved` (batch sold or changed since listed; `seen` missing or old) |
| POST /stock-counts/{id}/post | `{revision}` from the review | `{status, posted, unchanged, noted, refused:[{batch_id,name,batch_no,reason}]}`; `status` stays `open` when something is refused. 409 `count_closed`, `count_changed` (review again) |
| POST /stock-counts/{id}/cancel | | count; status `posted` if anything was already posted |

Posting is one `BEGIN IMMEDIATE` transaction. For each counted batch the change is `counted - system quantity when counted`,
made as a `counted` stock adjustment. A batch with a change is refused while unpaid slips hold units of it, if units were
held when it was counted, if it was adjusted since it was counted, or if the change would take it below zero.

**Phone pages:** GET `/m/`, `/m/app.js`, `/m/app.css` (not under /api/v1). 404 unless setting `phone_access_enabled` = 1
(owner, `PUT /settings/phone_access_enabled`, default 0). They use the routes above, `auth/login` and
`reports/dashboard`, with `X-Station: phone-<id>` and the bearer token in the header only. While the setting is 0, any
`/api` request from a `phone-` station is 403 `phone_off`.

**Sign-in limit (all clients):** 20 refused sign-ins from one address within 10 minutes give 429 `too_many_attempts`.
A wrong `override_pin` on `POST /bills` counts as one and is answered as a wrong sign-in is (warning and lock included).


## 15 Customers, pay later and loyalty (WP-A)

Prefix /api/v1. Money in cents. Name, phone, date of birth and address are stored encrypted and never logged.
Money figures (balance, limit, points) are sent only to cashier, pharmacist and owner; date of birth and address are not sent to a preparer.

| Method and path | Roles | Body / answer |
|---|---|---|
| GET /customers/search?q=&all=&accounts=&limit= | all | {total, customers[], no_account_cents, no_account_bills}. A phone number (7+ digits, 94 = 0) matches exactly, other text matches part of the name. accounts=true: pay later accounts only (cashier, pharmacist, owner) |
| GET /customers/{id} | all | CustomerDto |
| POST /customers | assistant, cashier, pharmacist, owner | {name, phone, dob, address, consent_history, consent_refill, consent_promo}; 400 consent_required when none is true |
| PUT /customers/{id} | same | fields left out are unchanged; credit_allowed, credit_limit_cents, tier, active: owner only (403); 400 limit_required |
| POST /customers/{id}/anonymise | owner | 409 balance_not_zero; empties the number and text of their messages and cancels unsent ones |
| GET /customers/{id}/history?offset=&limit= | cashier, pharmacist, owner | {total, bills[]} newest first, no cost; 400 no_consent |
| GET /customers/{id}/statement?from=&to= | cashier, pharmacist, owner | {customer, opening_cents, entries[], closing_cents}; default this month |
| POST /customers/{id}/payments | cashier, owner | {amount_cents, method cash/card/cheque/transfer, cheque_no, cheque_date, bank, reference, card_company, card_last4, request_id}; 201 {id, number CP000001, amount_cents, balance_cents}. Cash needs an open shift and is a paid_in of it. 409 over_payment, shift_required, request_reused |
| POST /customers/{id}/loyalty/redeem-preview | cashier, owner | {gross_cents, points} -> {enabled, balance_points, point_value_cents, max_points, points, discount_cents} |
| POST /credit-notes/{id}/apply-to-account | cashier, owner | CreditNoteDetail (applied_cents, can_apply_cents); 409 nothing_to_apply |
| GET /bills?slip_id= | as GET /bills | BillDetail of the slip's bill; 404 if the slip has none |

Changes to earlier endpoints:
- POST /slips takes customer_id; slip answers carry customer_id and customer_name. 400 no_consent, customer_inactive.
- POST /bills takes customer_id (left out: the slip's; 0: none) and discount_type "loyalty" with discount_value = points (422 loyalty_off, too_many_points; 409 not_enough_points; the discount limit applies).
  Payment method credit now needs a customer (400 customer_required) with pay later allowed (400 credit_not_allowed), within the limit (409 credit_limit) and never giving change (422 overpaid).
- GET /bills/{id} carries customer_id, and customer_name only when setting receipt_show_customer = 1.
- POST /bills/{id}/cancel also answers account_reversed_cents.
- Credit note balance = total - cash refunded - applied to the account.
- Settings: loyalty_cents_per_point, loyalty_point_value_cents, receipt_show_customer (all default 0).

## Supplier bills paid at the cashier (owner, 2027-01-02)

- `POST /grns/{id}/confirm` also takes `pay_at_cashier?: bool`; 400 together with `paid_now`. `GET /grns/check` rows also
  carry `pay_at_cashier`.
- `GET /cashier/supplier-bills` (cashier, owner): `{ bills: [ { grn_id, supplier, invoice_no, invoice_date, due_cents } ] }`, the
  marked bills still owed. `due_cents` is what is open on the invoice less supplier returns and payments set against no
  invoice (OQ-441).
- `POST /cashier/supplier-bills/{grn_id}/pay` (cashier, owner): `{ amount_cents, due_cents, request_id? }` -> 201
  `{ id, due_cents, already_saved_at? }`. Runs inside `BEGIN IMMEDIATE`: a cash supplier payment set against the GRN and
  tied to the caller's open shift (`supplier_payments.shift_id`). No cash movement is written. `due_cents` in the request is
  the figure the cashier saw. 403 `not_for_cashier`, 409 `no_shift`, `already_paid`, `due_changed`, `request_reused`,
  422 `over_allocation`.
- That payment comes off the shift's expected cash. `POST /shifts/{id}/close` and `GET /reports/cashier-summary` also return
  `supplier_bills_cents`.
- The owner undoes it with `POST /supplier-payments/{id}/reverse`; 409 `shift_closed` once that shift is closed.

## Removing and reversing (user_version 17, owner only)

All take `{reason}` (1 to 100 characters) and are audited. 403 for every other role.

- `POST /supplier-payments/{id}/reverse`, `/customer-payments/{id}/reverse`, `/bank-deposits/{id}/reverse`, `/cheques/{id}/reverse`:
  the original row is kept and a `reversals` row takes it out of the balances. 409 `already_reversed`, `cheque_banked`,
  `cheque_moved` (deposit), `bill_cheque`, `supplier_removed`. A cheque from a payment reverses that payment. Cash settled in a
  shift that is still open also writes a `paid_out`. Statements show a `reversal` line (customer entries carry `id`); deposits
  carry `reversed`.
- `POST /attendance/{id}/delete`: the record is deleted; the audit row keeps its times.
- `POST /prescriptions/{id}/delete`: patient, doctor, notes and lines are erased; 400 if the reason names the patient or doctor.
  `GET /bills/{id}` then returns `prescription_deleted`.

## Remove and reverse, second batch (OQ-386 to OQ-392)

- `GET /cash-movements` (owner): `{movements:[{id, shift_id, cashier, type, amount_cents, reason, at}]}`, the hand-typed paid in / out
  of shifts still open that are not yet reversed.
- `POST /cash-movements/{id}/reverse` (owner): `{reason, request_id?}` -> `{id, already_saved_at?}`. Records the opposite movement
  (`reverses_id`) in the same shift. Both count in expected cash and neither in paid in / paid out / petty / expense or profit.
  400 no reason; 409 `shift_closed`, `already_reversed`, `not_reversible` (a reversal, a refund, pay later or reversed-payment
  movement), `request_reused`.
- `POST /quotations/{id}/remove` (sellers): marked removed, never deleted; leaves the list and `GET /quotations/{id}` answers 404.
- `POST /items/{id}/deactivate` (owner and chosen staff): 409 `has_stock`, `order_open`, `grn_pending`. `POST /items` with the same
  code and name brings it back (`restored: true`; the other fields sent are ignored).
- `POST /customers/{id}/deactivate` (owner): 409 `balance_open`, `slip_open`. `POST /customers` with the same name and telephone
  brings them back (owner; others 409 `customer_inactive`) with `restored: true`; blank date of birth or address keeps the stored one
  and `credit_allowed` is set off. Removing also sets `credit_allowed` off. A credit note or bill cancel that returns stock of a product removed by this call makes it
  active again (`brought_back`); one only unticked `active` stays off (`switched_off`).
- `POST /users/{id}/deactivate` (owner): signs them out; 409 `self`, `shift_open`; 422 `last_owner`. `POST /users` with the same
  username and full name brings them back with the PIN and roles sent.
- All the deactivate / remove calls answer 200 and change nothing when repeated.
- `POST /slips/{id}/cancel` (unchanged) is now used by the cashier screen.
- A removed product takes no new stock (OQ-393): `POST /grns`, `POST /free-stock` and a rise in `POST /stock-adjustments` answer
  409 `item_removed`; a stock count posting refuses that line only.
