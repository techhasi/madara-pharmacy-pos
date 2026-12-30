# Release 2 and 3 (owner decision 2026-12-31: hand over all releases at once)

## Goal
Build the features that `release1.md` deferred, plus the R2/R3 items in `requirements-audit.md` and TODO.md section 3, so
the shop gets one complete system. Every rule the owner has not decided is written as **Assumed** with an OQ number
(OQ-100 to OQ-130, in `OPEN-QUESTIONS.md`). Work runs as 5 parallel packages (section "Team plan").

## Out of scope
Real SMS/WhatsApp sending, real card-terminal or LankaQR bank links (no vendor SDK, OQ-124/125); HTTPS (OQ-22); payroll;
accounting-software export format (OQ-127); camera barcode scanning on phones (needs HTTPS); an automatic 3% or 5%
discount (OQ-02/OQ-21 closed: discounts stay manual); changing R1 rules not named here.

## Common rules (all packages)
- Money is `long` cents. Stock writes use `BEGIN IMMEDIATE`. Every create/change/cancel is in `audit_log`.
- Patient/customer data (name, phone, DOB, address, member no., claim patient fields, message bodies to a person) is
  stored only through `Crypto.Encrypt`/`Decrypt` (AES-256-CBC + HMAC, OQ-28) and never written to the audit log or logs.
- "Chosen staff" = `users.can_manage_stock` (client `api.CanManageStock`). "Sees cost" = the existing cost rule.
- Every new button shows its key, every list uses `Make.Grid` (sorting), every screen has an empty state and plain errors.
- Every story ships service tests and one UI test that drives the screen (pattern: `UiTests.<Area>.cs`).

## R2 user stories

**US-20 Customers with consent (WP-A).** As a cashier I record a customer only with their consent.
1. POST /customers needs name and at least one consent choice shown (history, refill reminders, promotions); each is
   stored with `consent_at` and `consent_by`. Without history consent the customer can be saved but not put on a bill (400).
2. Name, phone, DOB, address are stored encrypted; a test reads the raw DB file and audit_log and finds none of them in clear.
3. Phone is found through `phone_hash` = HMAC-SHA256 of the normalised phone (digits only, leading 94 -> 0) with a key derived
   from the data key; altered ciphertext is refused (existing tamper test pattern).
4. Owner can deactivate or anonymise a customer (name -> "Removed customer", phone/DOB/address cleared); anonymise is refused
   while the credit balance is not 0. **Assumed (OQ-100, OQ-101).**

**US-21 Customer lookup at Sale and Cashier (WP-A).** 
1. Sale has a Customer box (key printed on it, proposed Ctrl+U); typing a phone finds exact matches, a name finds
   contains-matches; 5,000 customers search in < 300 ms (performance test).
2. The chosen customer is saved on the slip (`slips.customer_id`) and carried to the bill (`bills.customer_id`); the cashier
   can set, change or clear it before payment. Receipt prints the customer name only if a setting allows (default off, OQ-129).
3. A "preferred" customer shows a hint "Preferred - usual discount 5%"; nothing is applied automatically (OQ-102).

**US-22 Purchase history (WP-A).** GET /customers/{id}/history lists the customer's bills (date, bill no, items, qty, net),
newest first, paged. Cashier, pharmacist and owner see it; assistant and preparer get 403. No cost is shown. (OQ-101)

**US-23 Loyalty points (WP-A).** **Assumed (OQ-103, OQ-104):** off until the owner sets `loyalty_cents_per_point` > 0.
1. A paid retail bill with a customer earns floor(net_paid_not_credit / cents_per_point) points; wholesale earns none.
2. Redeeming takes points x `loyalty_point_value_cents` off as discount type `loyalty`, never above the net; it counts
   toward the discount limit (owner PIN above it, as R1).
3. Cancel reverses earned and redeemed points; a return reverses points on the returned share. A ledger
   (`loyalty_ledger`) explains every change; balance = sum of the ledger.

**US-24 Pay later for family members (WP-A, B-10, OQ-85).** **Assumed (OQ-105 to OQ-108).**
1. Only the owner ticks "Pay later allowed" and sets `credit_limit_cents` (> 0) on a customer.
2. Payment method `credit` is refused (400) without a customer, for a customer without pay later, or when balance +
   credit part > limit (409, message shows balance and limit). R1 bills paid by credit with no customer stay as they are and
   show as "Pay later (no account)".
3. Two counters putting the same customer over the limit at once: only one succeeds (BEGIN IMMEDIATE test).
4. Settlement (POST /customers/{id}/payments: cash, card, cheque, transfer) lowers the balance; cash taken at the Cashier
   counts in that shift's expected cash. Overpaying the balance is refused.
5. Cancelling a bill reverses its credit part on the account; a credit note on a credit bill may be "applied to account"
   instead of cash (lowers the balance, reduces the note's balance like a refund).
6. Statement for a period: opening balance, each bill and payment, closing balance; prints 80 mm and exports PDF/Excel.
   Balance always = sum of `customer_ledger` (test over random sequences).

**US-25 Profit and loss (WP-C, B-43).** Owner only. GET /reports/profit-loss?from&to, old-system layout: Total sales, less
returns, Net sales, Cost of sales, less cost of restocked returns, Gross profit, Expenses (paid-outs of type expense and
petty, by reason), Net profit. Profit rules are those of `reports.md` "Profit". Gross profit equals the Profit report's
total for the same dates (test). Exports Excel/PDF. **Assumed (OQ-109).**

**US-26 Bulk price update (WP-B, B-49).** Owner and chosen staff.
1. Pick items by supplier, manufacturer, category, name text or all; choose +/- % on selling (and optionally wholesale) or
   "margin % over latest cost"; optional round up to Rs 1/5/10. **Assumed (OQ-110).**
2. Preview shows old/new and flags below cost and differs from printed retail; Apply writes one `item_prices` row per item
   with reason `bulk` and one audit entry per batch of changes, in one transaction (all or nothing).
3. Bills and slips already saved keep their prices; open slips keep their reserved price.

**US-27 Price comparison (WP-B).** **Assumed (OQ-111):** compares supplier costs, not other shops. Per item: last unit cost
from each supplier in 12 months, date, current selling, margin; cheapest marked. Sees cost only.

**US-28 Purchase suggestions (WP-B, B-29).** **Assumed (OQ-112):** avg daily = units sold in `reorder_sales_days` (30) / days;
need = max(min_stock, ceil(avg x `reorder_cover_days` (14))) - unexpired sellable - open PO qty, capped at max_stock when set,
rounded up to whole order packs; only need > 0 listed. Tests with fixed sales give exact numbers. "Add to PO" per supplier.

**US-29 Purchase orders (WP-B).** Owner and chosen staff (same as GRN).
1. Draft -> Sent (printed A4 or PDF) -> Part received -> Received; Cancel from Draft/Sent. One supplier per PO; price = last
   cost (estimate only). No stock or dues change from a PO.
2. "Receive" opens Goods received with the supplier and outstanding lines filled; batch, expiry and cost are still entered.
   Confirming the GRN adds received qty to the PO lines (`grns.purchase_order_id`); fully received closes it.
3. Part received stays open until closed by hand. **Assumed (OQ-113).**

**US-30 Cheques and banking (WP-C, OQ-63/OQ-06).** Owner only. **Assumed (OQ-114, OQ-115).**
1. Register lists cheques given (from supplier payments and paid-now) and received (bill payments, customer settlements,
   manual entry), with party, number, bank, due date, amount, status. Rows from sources are added idempotently on read
   (`UNIQUE(source_type, source_id)`); running twice adds nothing.
2. Status: pending -> deposited -> cleared, or bounced / cancelled, each with date and user. Bouncing changes no balance by
   itself; the screen tells the owner to record the correction.
3. "Due in the next N days" filter (default 7); totals in/out. Bank accounts list; bank deposits (cash or cheques) recorded
   against an account; a cash deposit from the drawer is still the cashier's paid-out (OQ-64).

**US-31 Exception report (WP-C, B-49).** Owner. **Assumed (OQ-116):** one list by time of: cancelled bills, discounts that
needed the owner PIN, sales below cost, prices set off printed retail, stock adjustments and write-offs, returns without a
bill, cash refunds, reprints, denied actions, login lock-outs, shift cash differences. Filter by type/user; export.

**US-32 Non-moving items on the dashboard (WP-E, B-40/B-44).** **Assumed (OQ-117):** active items with stock > 0 and nothing
sold in `non_moving_days` (90); dashboard card shows the top 10 by stock value at cost and the count; link to the full list.

**US-33 Stock count from PC, phone or browser (WP-D, B-28).** **Assumed (OQ-118, OQ-119).**
1. A count has a name and scope (all, rack, supplier); preparer, pharmacist, owner and chosen staff enter counts per batch;
   expected qty is hidden while counting and shown on review. Recounts replace the earlier figure (audited).
2. Posting (chosen staff only) turns differences into `stock_adjustments` reason `counted` in one BEGIN IMMEDIATE
   transaction; uncounted batches are not touched; batches with units held by unpaid slips are refused and listed.
3. A batch found on the shelf but not in the system is noted, not posted (needs a GRN or adjustment with cost).

**US-34 Phone pages (WP-D, B-54).** **Assumed (OQ-119).**
1. With setting `phone_access_enabled` = 1 (owner, default 0) the service serves `/m/` (HTML/JS/CSS embedded in the service);
   otherwise 404. Login is username + PIN; the 5-failure lock applies; X-Station is `phone-<id>` stored in the browser.
2. Pages: Stock count (US-33 roles) and Dashboard (owner only: today's sales, bills, payments, low/expiring counts, targets).
3. Works on a 360 px wide screen; all data through the same `/api/v1` routes and role checks (403 tests from a phone station).

## R3 user stories

**US-40 SMS/WhatsApp outbox (WP-E).** **Assumed (OQ-120, OQ-121).**
1. POST /messages queues {channel sms|whatsapp, customer_id or phone, kind, body}; phone and body are encrypted.
2. Provider is an interface (`IMessageProvider`); none is configured, so messages stay `queued` and the Messages screen shows
   "Provider not set". A fake provider in tests marks them `sent`/`failed` with retries (max 3).
3. Promotions need `consent_promo`, refill reminders `consent_refill`; otherwise 400. Owner can cancel a queued message.
4. Closing message (B-49): when the last open shift closes, the day summary (sales, bills, by method, expected/counted cash,
   returns, cancels) is built and queued to `owner_phone` if set; GET /reports/closing-message?date= shows and prints it.

**US-41 Attendance (WP-E, B-35).** **Assumed (OQ-122).** A counter login (not a phone) clocks the user in if they have no open
record today; Attendance screen has Clock out (own record) and, for the owner, corrections with a reason (audited). Records
left open at midnight are flagged. Report: hours per staff per day/month.

**US-42 Commission and targets (WP-E, B-35, B-40).** **Assumed (OQ-123, OQ-124).** Owner sets a monthly shop target and
per-staff targets, and a commission rate (basis points) per staff. Sales count for the cashier who took payment, less
their returns (OQ-32). Commission = net x rate, rounded half-up to the cent. Dashboard shows month-to-date vs target and
today vs monthly/days-in-month.

**US-43 Card terminal and LankaQR adapters (WP-A, B-63).** **Assumed (OQ-125, OQ-126).** Client interfaces
`IPaymentTerminal.Charge(amountCents, billRef)` and `ILankaQr.Request/Check`; per-counter choice in local settings:
Manual (today's entry of approval code, last 4, card company) is the default and the fallback when the device fails or
times out; Fake (tests only) returns approved/declined/timeout. Declined or timed out never saves a payment.

**US-44 Insurance claim bill (WP-E, OQ-91/OQ-96).** Cashier, pharmacist, owner. **Assumed (OQ-127):** from a paid or dispensed
(not cancelled) bill: insurer (from an owner-kept list), member/policy no., patient name, optional doctor; one claim per bill
(CL000001); A4 page: shop header, "INSURANCE CLAIM BILL", claim/bill no and date, insurer, member no., patient, lines
(item, qty, unit price, amount), discount, net, signature lines; reprints say COPY. Member no. and patient are encrypted.

**US-45 Other integrations.** Only questions (OQ-128); nothing built.

## Data changes (each package appends its own section to `docs/schema.sql`)
- v11 WP-A: customers + `phone_hash, dob_enc, address_enc, active, credit_allowed, credit_limit_cents, consent_history_at,
  consent_by, anonymised_at`; `slips.customer_id`, `bills.customer_id`; `customer_ledger`, `customer_payments`
  (method, cheque_no, cheque_date, bank, shift_id), `loyalty_ledger`. Fix the "GCM" comment on customers to CBC+HMAC.
- v12 WP-B: `purchase_orders`, `purchase_order_lines`, `grns.purchase_order_id`, `item_prices.change_reason`.
- v13 WP-C: `cheques`, `bank_accounts`, `bank_deposits`.
- v14 WP-D: `stock_counts`, `stock_count_lines` (UNIQUE count_id, batch_id).
- v15 WP-E: `outbox_messages`, `attendance`, `staff_commission`, `sales_targets`, `insurers`, `insurance_claims`.
Settings are seeded with INSERT OR IGNORE by the package that owns them.

## Migration rule (any merge order)
- Each package writes `src/Service/Database/UpgradeNN.cs` (`internal static class UpgradeNN { internal static void
  Apply(SQLiteConnection conn) }`) and adds one line `UpgradeNN.Apply(conn);` after `UpgradeToVersion10` in `Db.Migrate`.
- `Apply` runs every start, not behind `if (version < NN)`: CREATE TABLE/INDEX IF NOT EXISTS, `pragma_table_info` check
  before each ALTER, INSERT OR IGNORE; ends with `PRAGMA user_version = NN` only if the current value is lower. One transaction.
- Tests per package: a v10 database upgrades; running Apply twice changes nothing; a fresh DB (schema.sql) and an upgraded
  DB have the same columns for the package's tables.

## API (each package appends its section to `docs/api-contract.md`; prefix /api/v1)
A: /customers (GET search?q, POST, PUT/{id}, POST/{id}/anonymise, GET/{id}/history, GET/{id}/statement, POST/{id}/payments,
POST/{id}/loyalty/redeem-preview); slips/bills accept `customer_id`; POST /credit-notes/{id}/apply-to-account.
B: /purchase-orders (GET, POST, PUT/{id}, POST/{id}/send|cancel|close), GET /reorder-suggestions, POST /prices/bulk-preview,
POST /prices/bulk-apply, GET /reports/price-comparison; POST /grns accepts `purchase_order_id`.
C: GET /reports/profit-loss, GET /reports/exceptions, /cheques (GET, POST, POST/{id}/status), /bank-accounts, /bank-deposits.
D: GET /m/, GET /m/{file}; /stock-counts (GET, POST, GET/{id}, PUT/{id}/lines, POST/{id}/post|cancel).
E: /messages (GET, POST, POST/{id}/cancel), GET /reports/closing-message, /attendance (GET, POST clock-out, PUT/{id}),
/targets, /commission (GET report, PUT rates), /insurers, /claims (POST, GET/{id}); dashboard gains `non_moving`, `targets`.

## Screens: tab, group, roles
| Tab | Group | Roles |
|---|---|---|
| Customers (+ Accounts, statements) | SALES | assistant, cashier, pharmacist, owner; limits/anonymise owner |
| Claim bills | SALES | cashier, pharmacist, owner |
| Purchase orders, Reorder | STOCK | chosen staff (owner included); Reorder also preparer, no cost shown |
| Price update (+ Price comparison) | STOCK | chosen staff |
| Stock count | STOCK | preparer, pharmacist, chosen staff; Post: chosen staff |
| Cheques & banking | MONEY (new) | owner |
| Attendance | STAFF (new) | everyone (own); owner all |
| Targets & commission | STAFF | owner |
| Messages | ADMIN | owner |
| Reports: P&L and Exceptions tabs | ADMIN | owner |
Sale and Cashier gain the customer box, Pay later and terminal buttons (roles unchanged). Dashboard gains two cards.

## Team plan (5 packages, parallel worktrees)
- **WP-A Counter: customers, loyalty, pay later, terminals (v11).** Owns: Handlers/CustomerHandler.cs, CustomerCredit.cs,
  Loyalty.cs (new); BillHandler.cs, SlipHandler.cs, CreditNoteHandler.cs, Security/Crypto.cs; Client CashierView.cs,
  SlipView.cs, SlipViewExtras.cs, BillActions.cs, CreditNoteView.cs, LocalSettings.cs, Views/CustomersView.cs,
  Views/CustomerAccountsView.cs, Payments/*.cs (new); Shared/Dtos.Customers.cs; Tests CustomerTests.cs, CreditTests.cs,
  LoyaltyTests.cs, TerminalTests.cs, UiTests.Customers.cs.
- **WP-B Purchasing and prices (v12).** Owns: GrnHandler.cs, ItemHandler.cs, Handlers/PurchaseOrderHandler.cs,
  PriceHandler.cs, Reorder.cs (new); GrnView.cs, GrnLineForm.cs, ItemsView.cs, ProductForm.cs, Views/PurchaseOrderView.cs,
  ReorderView.cs, PriceUpdateView.cs (new); Shared/GrnMath.cs, Dtos.Purchasing.cs; Tests PurchaseOrderTests.cs,
  PriceTests.cs, ReorderTests.cs, UiTests.Purchasing.cs.
- **WP-C Money reports and banking (v13).** Owns: ReportHandler.cs, SalesReportHandler.cs, Profit.cs,
  Handlers/ProfitLossHandler.cs, ExceptionReport.cs, ChequeHandler.cs (new); ReportView.cs, ReportExport.cs,
  Views/ChequesView.cs (new); Shared/Dtos.Money.cs; Tests ProfitLossTests.cs, ExceptionTests.cs, ChequeTests.cs,
  UiTests.Money2.cs.
- **WP-D Phone pages and stock count (v14).** Owns: Http/Router.cs, Http/HttpServer.cs (raw HTML/JS responses),
  StockAdjustmentHandler.cs, StockQueries.cs, Handlers/StockCountHandler.cs, MobileHandler.cs, Service/Mobile/*
  (embedded), Views/StockCountView.cs (new), StockAdjustmentView.cs; Shared/Dtos.StockCount.cs; Tests StockCountTests.cs,
  MobileTests.cs, UiTests.StockCount.cs.
- **WP-E Staff, messages, claims, dashboard (v15).** Owns: AuthHandler.cs, ShiftHandler.cs, DashboardHandler.cs,
  Handlers/MessageHandler.cs, Messaging/*.cs, AttendanceHandler.cs, TargetHandler.cs, ClaimHandler.cs (new);
  DashboardView.cs, Views/MessagesView.cs, AttendanceView.cs, TargetsView.cs, ClaimView.cs, ClaimPrint.cs (new);
  Shared/Dtos.Staff.cs; Tests MessageTests.cs, AttendanceTests.cs, TargetTests.cs, ClaimTests.cs, UiTests.Staff.cs.

## Shared files and their rule (lead merges and resolves; no package rewrites another's lines)
- `Db.cs`: one line `UpgradeNN.Apply(conn);` after UpgradeToVersion10, in order 11-15. Nothing else.
- `docs/schema.sql`: append one section `-- R2/R3 WP-x (user_version NN)` at the end; WP-A may also edit the existing
  customers block. No other existing DDL changes.
- `Dtos.cs`: new types go in `Dtos.<Area>.cs`. To extend an existing DTO, change only `class` to `partial class` on its
  line and add fields in your own file. WP-A alone may add fields to slip/bill DTOs in place.
- `ServiceHost.cs`: one line per package in BuildRoutes calling `<Area>Routes.Register(r)` (own file); WP-E adds one
  outbox timer line. `MainForm.cs`: one `yield return` line per new tab in ViewsFor and one `case` per tab in Place.
- `NavIcons.cs`: append members to the end of the enum in package order A-E, and one drawing method each; else reuse icons.
- `SettingsHandler.cs` Rules and `OwnerViews.cs` Known: append lines in a block commented `// WP-x`. User edit stays as is.
- `docs/api-contract.md`: append section `## 15-19 <Area> (WP-x)` A=15 ... E=19. `OPEN-QUESTIONS.md`: append only;
  new OQs from reserved ranges A 131-139, B 140-149, C 150-159, D 160-169, E 170-179.
- Read-only for packages (lead only): Printing.cs, Ui.cs, Theme.cs, ApiClient.cs, View.cs, DemoData.cs, TestService
  helpers, staff-guide.md, verify.sh. Use their public members; put new helpers in your own files.

## Risks
- Out-of-order merges: covered by always-run idempotent upgrades and the fresh-vs-upgraded test.
- WP-A is the largest and touches the money path; review BillHandler changes first. Credit + cancel + returns interact.
- Phone pages on plain HTTP over Wi-Fi expose PINs and tokens (OQ-22, OQ-119); default off. No camera scanning without HTTPS.
- Name search decrypts every customer; slow above ~20,000 customers (OQ-130). Blind index leaks equal phones (accepted for lookup).
- Cross-package runtime use (WP-C reads `customer_payments`, WP-E reads customers) must check the table exists.
- Many assumptions (OQ-100 to OQ-130); the owner must review them before go-live.
