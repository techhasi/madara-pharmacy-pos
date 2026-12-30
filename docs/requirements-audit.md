# Requirements audit (2026-12-30)

Scope: main tree `src/` (committed and uncommitted), the labels worktree `.claude/worktrees/agent-a8bbaab89b952c1d1`
(not merged) and the in-progress export work (`src/Client/ReportExport.cs`, `src/Tests/UiTests.Export.cs`, untracked).
Rule used: **Done** needs code evidence and a test (or a screenshot taken by a test). Code without a test is **Partly**.
Tests were read, not run; `bash .claude/verify.sh` was not run for this audit.

**Totals:** Done 120, Partly 50, Missing 19, Deferred by spec 9, Superseded by owner 5, Not verifiable 1 (plus the list at the end).

## 1. Original brief (`madara-pos-claude-code-prompt.md`)

| Requirement | Status | Evidence | Gap |
|---|---|---|---|
| B-01 Search by brand, generic name, barcode | Partly | ItemHandler.cs:30; `Search_matches_code_barcode_and_name_and_hides_inactive` | Generic-name match not tested |
| B-02 Suggest generic or cheaper alternatives | Missing | none | No alternatives on the Sale screen |
| B-03 Sell and price by unit | Done | `Slip_reserves_stock_and_bill_takes_it` | |
| B-04 Convert supplier packs to units on receiving | Missing | GrnView.cs:93 stores pack size only | GRN takes units; no packs x pack size entry |
| B-05 Print own item barcodes | Missing | Code39 used for slip/bill/credit note only (Printing.cs:41,95,105) | No item barcode label |
| B-06 Hold and resume bills | Missing | none | OQ-35 / TODO 3 |
| B-07 Quotations, proforma bills | Missing | none | OQ-35 |
| B-08 Wholesale price level | Missing | wholesale price stored (GrnHandler.cs:50) | Retail bills only (OQ-11, OQ-25) |
| B-09 Cash, card, LankaQR, transfer, wallet, voucher, cheque, part and mixed payments | Done | BillHandler.cs:13; `Split_payment_gives_change_from_the_cash_part`, `Card_cannot_overpay...` | Terminal/LankaQR API is R3 |
| B-10 Credit for family members only | Deferred by spec | "credit" method has no account check | Needs customers (R2) |
| B-11 Loyalty points and offers | Deferred by spec | OQ-02, OQ-05, OQ-21 | Auto 3% over Rs 7,000 not built |
| B-12 Returns with a reason | Done | `Credit_note_rules` | |
| B-13 Margin default, per item or group | Partly | schema.sql:127 `margin_pct` | No UI, not used (OQ-04) |
| B-14 Opening/closing cash, paid in/out, petty, expenses | Done | `Shift_cash_allows_for_change_and_cash_movements`, `Counting_notes_fills_the_closing_figure` | |
| B-15 Prescription record (patient, age, doctor, SLMC, dose, duration) | Superseded by owner | PrescriptionView.cs:49 | Optional record only (OQ-36); dose/duration not captured |
| B-16 Prescription register and Schedule III report | Superseded by owner | `Schedule_III_is_sold_without_a_prescription` | OQ-36 |
| B-17 Dosage labels for eye drops and syrups | Partly | worktree Labels.cs, LabelView.cs; worktree `LabelUiTests` (9 tests) | Not merged into main |
| B-18 Item fields (barcodes, rack, min/max, manufacturer, categories, notice days, order price/pack) | Partly | schema.sql:87-135; Import.cs:102-118; GrnView.cs:90-96 | Only CSV import sets most fields; no edit screen (TODO 3, OQ-30) |
| B-19 Batch and expiry on every receipt | Done | `Grn_keeps_expiry_dates_apart_and_confirms_once` | |
| B-20 Earliest expiry first; staff may pick another batch | Partly | SlipView.cs:220-240; `Dashboard_items_bills_and_cart_buttons` | Cannot choose another batch |
| B-21 Expired sales blocked | Done | `Expired_batch_is_refused_on_slip_and_on_bill` | |
| B-22 Expiry alerts 30/60/90/185/365, configurable | Partly | `expiry_alert_days`; `Expiry_report_uses_the_setting` | One threshold, no bands |
| B-23 Owner + two chosen staff add items and adjust stock with reason | Partly | POST /items (ServiceHost.cs:75) | No stock adjustment; no per-user "chosen staff" |
| B-24 Supplier returns (R1 per brief 6) | Missing | schema.sql:400 tables only | No endpoint or screen |
| B-25 Supplier return list before the window closes | Missing | none | Return window per supplier unknown |
| B-26 Expired and recalled stock write-off | Missing | none | No write-off with reason |
| B-27 Fridge temperature/humidity log | Missing | schema.sql:441 table only | OQ-14; not in brief's R1 list |
| B-28 Stock count from phone | Deferred by spec | | R2 |
| B-29 Purchasing (receiving, free qty, suggestions, dues) | Partly | GrnHandler.cs; `Grn_keeps_expiry_dates...` | Suggestions R2; dues OQ-06 |
| B-30 Customers and consent | Deferred by spec | | R2 |
| B-31 PIN login and five roles | Done | `Login_locks_after_five_failures`, `Each_role_gets_its_own_tabs` | |
| B-32 Only owner and chosen staff change prices, refund, discount, see cost | Partly | `Only_cashier_and_owner_see_cost`; api-contract.md:240; `Discount_above_the_limit_needs_the_owner_pin` | Cashier sees cost by role; no chosen-staff flag; no price change at all |
| B-33 Purchase history owner only | Partly | GRN routes owner/preparer | No purchase history screen (OQ-08) |
| B-34 Full audit log | Done | Audit.cs; `Audit_log_cannot_be_edited`, `Roles_are_enforced_and_denials_audited` | No viewer screen |
| B-36 Hashed PINs | Done | `Pins_are_bcrypt_hashes` | |
| B-37 Encrypted patient data | Partly | `Patient_data_is_stored_encrypted_and_never_audited`, `Altered_ciphertext_is_rejected` | CBC+HMAC, not GCM (OQ-28) |
| B-38 Encrypted LAN traffic | Missing | plain HTTP | OQ-22 |
| B-39 Database not exposed | Partly | clients use HTTP only (ApiClient.cs) | Firewall rule not verified |
| B-40 Daily dashboard (sales, profit, short expiry, non moving, target) | Partly | `Dashboard_totals_match_the_bills` | No profit (OQ-34), target (R3), non-moving |
| B-41 Sales by cashier and payment | Done | `Totals_methods_staff_and_items_match_the_bills` | |
| B-42 Sales by category | Missing | item_categories unused | No categories assigned |
| B-43 Profit by item, profit and loss | Deferred by spec | | P&L R2; profit OQ-34 |
| B-44 Fast, slow, dead stock | Partly | `Selling_not_selling_sort_and_paging` | No dead-stock definition (OQ-41) |
| B-45 Daily medicine movement | Done | MedicineReportTests (8 tests) | |
| B-46 Stock value | Done | `Stock_report_values_batches_and_counts_alerts` | |
| B-47 Supplier dues | Missing | none | OQ-06 |
| B-48 Accountant export | Partly | CSV export; Excel/PDF in progress | No agreed accountant format |
| B-49 Price comparison, bulk price, exception report, closing message | Deferred by spec | | R2 |
| B-50 Favourite keys (R1 per brief 6) | Missing | schema.sql:430 table only | No screen or endpoint |
| B-51 Rack location | Partly | SlipView.cs:45,181 shows it | Set only by CSV import |
| B-52 Encrypted backup hourly and at last shift close, to second PC and Google Drive monthly folder | Partly | Backup.cs:46-107; `Backup_schedule`, `Backup_is_a_readable_copy_and_keeps_fourteen` | Nightly 01:30 only (runs at next boot); not encrypted; no second PC; no month folder |
| B-53 Restore scripted and tested | Missing | `--import-key` only (Program.cs:18) | No restore script or test |
| B-54 Phone dashboard | Deferred by spec | | R2 |
| B-55 Glenzsoft import | Partly | `Import_loads_opening_data_and_totals_match` | CSV only; backup format OQ-16 |
| B-56 Sri Lankan VAT invoice format | Missing | no VAT fields | OQ-03 |
| B-57 Update all PCs from main PC, migrations, rollback | Partly | `A_database_from_before_order_numbers_is_upgraded` | No update script, no rollback (OQ-29) |
| B-58 Service auto-starts, survives power cut | Partly | Install-MadaraService.ps1:32-34; Db.cs:22 WAL+FULL; `Power_cut_while_seeding_leaves_an_empty_database` | Real power cut untested |
| B-59 Billing with no internet | Done | all flows local; UI tests | |
| B-60 Targets: search/scan < 100 ms, save < 500 ms, start < 3 s, RAM < 150 MB | Partly | `Search_is_under_200ms_with_9000_items` | Client targets unmeasured |
| B-61 README, install guide, backup/restore runbook, staff guide | Partly | README.md:49-68 | No restore runbook, no staff guide |
| B-62 Cash drawer opens on cash sale | Missing | none | Drawer connection unknown |
| B-35, B-63 Attendance/commission/targets; card terminal | Deferred by spec | | R3 |

## 2. Release 1 spec (`docs/specs/release1.md`)

| Requirement | Status | Evidence | Gap |
|---|---|---|---|
| US-01 AC1-4 | Done | `Search_is_under_200ms_with_9000_items`, `Counter_to_dispense_through_the_screens`, `Only_cashier_and_owner_see_cost` | |
| US-01 AC5 | Partly | `Two_lines_on_one_batch_cannot_exceed_its_stock` | 409, not 422 (OQ-27) |
| US-02 AC1-5 | Done | `Slip_reserves...`, `Two_counters_cannot_reserve_the_same_last_unit`, UiTests:218 | |
| US-03 AC2-4 | Done | `Unpaid_slip_expires_and_releases_stock` | |
| US-03 AC1, AC5 | Partly | ServiceHost.cs:39-44 (60 s timer) | Timer not tested |
| US-04 AC1-5 | Done | `Payment_below_net_is_refused...`, `Discount_above_the_limit...`, `Large_discount_asks_for_the_owner` | |
| US-05 AC1-3, AC5 | Done | `Pharmacist_sees_lines_without_cost_and_dispenses_once` | |
| US-05 AC4 | Partly | BillHandler.cs:161 has no time check | No test for > 24 h |
| US-06 AC1-4 | Done | `Owner_cancels_once_within_a_day`, `Cancel_after_24_hours_is_refused` | |
| US-06 AC5 | Partly | BillHandler.cs:203 | Test reads new_json only |
| US-07 AC1-5 | Done | `Credit_note_without_a_bill_returns_stock`, `Credit_note_rules` | |
| US-08 AC1-7 | Done | ShiftAndAccessTests; OrderNumberTests (6); `Saving_without_a_shift_offers_to_start_one`; `Receipt_shows_logo_order_number_saving_and_barcode` | |
| US-09 AC1, AC3-5 | Done | `Schedule_III_slip_asks_for_no_prescription`, `Patient_data_is_stored_encrypted...` | |
| US-09 AC2 | Partly | Crypto.cs | CBC+HMAC not GCM (OQ-28) |
| US-10 AC1, AC4, AC5 | Done | `Expiry_report_uses_the_setting`, `Expired_batch_is_refused...` | |
| US-10 AC2, AC3 | Partly | ExpiryView.cs:38; ItemHandler.cs:147 | Colours and `include_expired` untested |
| US-11 AC1-5, US-12 AC1-5 | Done | `Roles_are_enforced_and_denials_audited`, `Counter_cannot_choose_the_price`, login tests | |
| US-13 AC3 | Done | `Two_counters_paying_for_the_last_unit_are_reported_once` | |
| US-13 AC1, AC4, AC5 | Partly | MainForm.cs:26,140 | Reconnect, poll and "no local queue" untested |
| US-13 AC2 | Not verifiable | | Needs LAN unplugged |
| US-14 AC1, AC3, AC4 | Done | `Backup_schedule`, `Backup_is_a_readable_copy_and_keeps_fourteen` | |
| US-14 AC2, AC5 | Partly | Backup.cs:94; MainForm.cs:244-258; `Failed_upload_is_reported` | Drive unverified (OQ-20); tray alert untested |
| US-15 AC1-4 | Done | `Import_loads_opening_data...`, `Import_rolls_back_everything_and_names_the_line` | |
| US-15 AC5 | Partly | Program.cs:78 | migration_report.json untested |
| Out-of-scope list (R2/R3) | Deferred by spec | | Not counted again |

## 3. Dashboard and lists, Reports, Medicine sales, Screen layout

| Requirement | Status | Evidence | Gap |
|---|---|---|---|
| Dashboard AC1-7 | Done | DashboardAndListTests (4); `Dashboard_items_bills_and_cart_buttons`; `Owner_manages_users_and_settings`; PerformanceTests:97-107 | |
| Reports AC1-6, AC8, AC9 | Done | ReportTests (14); `Report_charts_filters_and_export`; `Staff_table_shows_whole_figures...`; `Sales_report_is_under_1s_with_20000_bills` | |
| Reports AC7 (tooltip with exact value) | Partly | Charts.cs:23 | Tooltip untested |
| Medicine sales AC1-9 | Done | MedicineReportTests; `Medicine_sales_screen_filters_charts_and_exports`; `Medicine_report_is_under_1s...` | OQ-39 to OQ-41 open |
| Layout: Sale entry line, matches with generic/price/stock/rack/expiry; bottom bar | Done | SlipView.cs:45,91; `Counter_to_dispense_through_the_screens` | |
| Layout: added line shows time to expiry | Partly | SlipView.cs:240 | Untested |
| Layout: F2/F3/F5/F9/Esc/Del keys | Partly | SlipView.cs:135-140; CashierView.cs:334-337 | No test presses them |
| Layout: Cashier waiting slips, tiles, quick cash, bottom row, count cash | Done | CashierView.cs:142-185; `Keypad_types_into_the_chosen_payment_box`; `Counting_notes_fills_the_closing_figure` | |
| Layout: menu names (Sale, Cashier menu, Customer return...) | Partly | `Each_role_gets_its_own_tabs` shows Slip, Cashier, Returns, Items, Goods received, Expiring | Names differ from spec |

## 4. OPEN-QUESTIONS answers and TODO

| Requirement | Status | Evidence | Gap |
|---|---|---|---|
| OQ-32 staff = cashier who took payment | Done | `A_sale_counts_for_the_cashier_who_took_the_payment_not_who_made_the_slip` | |
| OQ-36 no prescription requests | Done | `Schedule_III_is_sold_without_a_prescription` | Worktree still has the old request code |
| OQ-37 no bill without a shift | Done | `A_bill_without_an_open_shift_is_refused_and_nothing_is_sold` | Per-cashier numbering unconfirmed |
| OQ-24 sell without shift | Superseded by owner | OPEN-QUESTIONS.md:124 | Still written as open; now blocked |
| OQ-07 Schedule III register | Superseded by owner | OPEN-QUESTIONS.md:166 | |
| TODO 3: edit product, stock adjustment, pause/resume, supplier payments/returns | Missing | | Counted as B-18, B-23, B-06, B-24, B-47 |

## 5. Owner's later requests (chat)

| Requirement | Status | Evidence | Gap |
|---|---|---|---|
| O-01 DeliMed look (light top bar, white menu, cards, filled inputs, teal) | Partly | Theme.cs; screenshots from `Each_role_gets_its_own_tabs` when Shots is set | Look not asserted; no owner sign-off |
| O-02 Cashier Cash/Card tiles and keypad | Done | CashierView.cs:69-149; `Keypad_types_into_the_chosen_payment_box` | |
| O-03 Settings in sections with printer choice | Done | `Settings_form_saves_changes_and_the_counter_printer` | |
| O-04 Old-system layout and F-keys | Partly | section 3 | F-keys untested, menu names |
| O-05 Dashboard without overlapping figures | Done | `Dashboard_latest_bills_show_whole_amounts`, `Dashboard_payment_bars_have_room_for_all_eight_methods` | |
| O-06 Reports with filters and several chart types | Done | `Report_charts_filters_and_export`, `Filters_by_staff_and_payment_method` | |
| O-07 Daily/monthly medicine sales with filters | Done | `Day_and_month_buckets_use_the_local_date...`, `Item_filters` | |
| O-08 Excel and PDF export, PDF header like the stock report | Partly | ReportExport.cs:75-316; `Every_report_tab_exports_to_excel_pdf_and_csv`, `Medicine_report_and_its_pivot_export_to_excel_and_pdf` | In progress, untracked, not run |
| O-09 Dosage labels for eye drops and syrups | Partly | worktree LabelUiTests (9) | Not merged |
| O-10 Logo in app, receipts, labels, PDFs | Partly | Printing.cs:53; `Receipt_shows_logo...`; ReportExport.cs:294 | Login/top bar/window icon only in worktree (Logo.cs) |
| O-11 Saving line, piece count, invoice barcode | Done | Printing.cs:91-96; `Receipt_shows_logo_order_number_saving_and_barcode` | Saving = bill discount only |
| O-12 No prescription requests | Done | `Schedule_III_slip_asks_for_no_prescription` | |
| O-13 Invoice no and order no restarting per shift | Done | OrderNumberTests | OQ-37, OQ-38 |
| O-14 Bills need a shift; warning with Start shift | Done | `Saving_without_a_shift_offers_to_start_one` | |
| O-15 Staff report counts the cashier | Done | ReportTests:135 | |
| O-16 Cashier receipt preview without address | Partly | CashierView.cs:591 | Untested |
| O-17 Sample/demo data | Done | DemoDataTests (6) | |
| O-18 Tests and performance | Partly | PerformanceTests (3) | Client targets (B-60) unmeasured |

## 6. Reference material (`Information/`)

| Requirement | Status | Evidence | Gap |
|---|---|---|---|
| I-01 Receipt header: name, social line, address, phone, email | Partly | Printing.cs:56-61 | No social-media line |
| I-02 Numbered item lines with item code | Missing | Printing.cs:80-84 prints name only | |
| I-03 "[n Item(s)]" | Superseded by owner | piece count instead | |
| I-04 Cash tendered and balance | Done | Printing.cs:89-90; UiTests:238 | |
| I-05 Fixed footer lines | Partly | Printing.cs:94 `receipt_footer` | Untested |
| I-06 Refund note: shop header, ref, reason, amount, item count | Partly | Printing.cs:100-110 | No shop lines or item count |
| I-07 Shift-close printout: cash balance, counted, excess, card counts by type | Missing | on-screen summary (CashierView.cs:429) | No print; card type not recorded |
| The two WhatsApp images | Not audited | | File names hold a special space; could not be opened |

## Missing work to do now
1. **Merge dosage labels** from the worktree: port Labels.cs, LabelView.cs, LabelEditor.cs, SettingsLabels.cs, LabelUiTests.cs and the logo on login/top bar/window icon. Keep one logo class (main `Brand.cs` vs worktree `Logo.cs`); use `shop_name`/`shop_phone` not `label_shop_*`; do NOT take the worktree's BillHandler, SlipHandler, SettingsHandler or OwnerViews (old prescription code). Files: src/Client/*, MainForm.cs, ServiceHost.cs, Db.cs, UiTests.cs.
2. **Finish Excel/PDF export**, run verify.sh, commit (O-08). Files: ReportExport.cs, ReportView.cs, MedicineSalesView.cs, UiTests.Export.cs.
3. **Edit item** (PUT /items/{id}): name, generic, several barcodes, pack size, rack, manufacturer, min/max, notice days, allowed discount, non-returnable, active; price change kept in item_prices (B-18, B-51, OQ-30). Files: ItemHandler.cs, ServiceHost.cs, Dtos.cs, ItemsView.cs, api-contract.md, tests.
4. **Stock adjustment with reason** (counted, damaged, expired, recalled), BEGIN IMMEDIATE, audited (B-23, B-26). Needs an adjustments table in schema.sql.
5. **"Chosen staff" flag per user** set by the owner in Users, gating item edit and stock adjustment (B-23, B-32). Files: UserHandler.cs, OwnerViews.cs, schema.sql.
6. **Supplier returns** from a batch with reason and printed note, using existing tables (B-24). Files: new handler, GrnView or new view, Printing.cs.
7. **Favourite keys**: owner assigns items to buttons on the Sale screen (B-50). Files: new handler, SlipView.cs, OwnerViews.cs.
8. **Choose another unexpired batch** on the Sale screen (B-20) and **same-generic alternatives sorted by price** (B-02). Files: SlipView.cs, ItemHandler.cs.
9. **Receive in packs** on GRN: packs x pack size = units, unit cost from pack cost; state the cents rounding in the spec (B-04). Files: GrnView.cs, GrnHandler.cs.
10. **Expiry alert bands** 30/60/90/185/365 as a setting, shown on Expiring and dashboard (B-22). Files: ReportHandler.cs, ExpiryView.cs, Db.cs.
11. **Backups**: also hourly and at last shift close, encrypted with the data key, Drive copy into a yyyy-MM folder, optional second-PC path; restore script with a test (B-52, B-53). Files: Backup.cs, ShiftHandler.cs, Program.cs, infra/backup/.
12. **Update script** on the main PC: back up the DB, swap builds, migrate, roll back on failure; clients copy from a share (B-57). Files: infra/installer/.
13. **Docs**: restore runbook, one-page staff guide; mark OQ-24 answered and OQ-07 replaced; align menu names with screen-layout.md or update that spec (B-61, S-9).
14. **Tests for coded but untested items**: F-keys, preview without address, expiry colours, `include_expired`, dispense > 24 h, cancel old_json, tray alert, migration_report.json, health poll and reconnect, chart tooltip, generic-name search, expiry shown on the added line.

## Needs the owner's decision
- OQ-35 old-system features: hold/resume (B-06), quotations/proforma (B-07), numbered receipt lines with item code (I-02), social line (I-01), shift-close printout with card types (I-07), refund note layout (I-06).
- Wholesale bills (OQ-11, OQ-25); automatic 3% discount and stacking (OQ-02, OQ-21); loyalty and family credit (R2).
- VAT invoice format (OQ-03); HTTPS on the LAN (OQ-22); GCM vs CBC+HMAC (OQ-28); 409 vs 422 (OQ-27); MSI (OQ-29).
- Cashier sees cost today, but the brief says owner and chosen staff only (B-32).
- Supplier dues and payment (OQ-06); return window per supplier (B-25); fridge log in R1 or later (OQ-14); category list for sales by category (B-42).
- Profit on reports (OQ-34); medicine report choices (OQ-33, OQ-39 to OQ-41); dead-stock definition.
- Order numbers per cashier or per shop, cancelled bill keeps its number (OQ-37); invoice number style and "Bill no" label (OQ-38); keep or drop the Prescriptions screen, add dose/duration (OQ-36).
- Cash drawer: how it is connected (B-62). Glenzsoft backup (OQ-16); Google account (OQ-20). All R2/R3 items.

## Not verifiable here
Windows 8.1 (32/64-bit), the thermal receipt printer and 80 mm layout, the label printer and label sizes, the barcode
scanner (Enter suffix), the cash drawer, two counters over the shop LAN, service install with auto start and restart after a
real power cut, service on loopback with the LAN down (US-13 AC2), Google Drive upload, a second backup PC, screen scaling
above 100%, client speed and memory on the weakest PC (B-60), and the two WhatsApp images.
