# UI audit (dd430e4)

**Method.** `src/Tests/UiAuditTests.cs` opens every side-menu page of every role in the real main window with sample data
(20 days, one Sinhala medicine and customer), at client areas 1366x697 and 1024x697 (a maximised window on 1366x768 and
1024x768), at 96 DPI. It also opens the main dialogs, and the owner's pages on an empty shop. Set `MADARA_SHOTS` for the
PNGs and `audit-findings.txt`.

```
dotnet test src/Tests/Madara.Tests.csproj -c Release --filter FullyQualifiedName~UiAuditTests
```

**Not covered.** No run on Windows 8.1 or at 120 DPI. Not opened: insurer, cheque and bank account forms, shift pop-ups,
message boxes, save and print dialogs, and tabs other than the first. Dispense and Returns were not loaded with a bill.

**Passed.** No page raised an error; no controls overlap in the same parent; the dialogs checked answer Enter and Esc; the
documented keys are shown (the cashier writes some in the caption, UA-12); Sinhala renders correctly in lists, the expiry
bar, window titles and the label preview.

**Criteria cited.** SL = `docs/specs/screen-layout.md`. R23 = `docs/specs/release2-3.md:18` ("Every new button shows its key,
every list uses Make.Grid, every screen has an empty state and plain errors"). OWN = the owner's requirement: "a well
designed, UI friendly, easy to handle, errorless system".

## Major

| ID | Screen | Problem and how to see it | Criterion | Where | Suggested fix |
|---|---|---|---|---|---|
| UA-1 (fixed) | Sale (all sellers, both sizes) | The **Return** button is hidden: it wraps under Remove and New sale and is cut off by the bottom card. Open Sale. Only F9 or the side menu reach Return. | SL:9 (Return is in the bottom row) | `Views/SlipView.cs:107-108,115` | Give the action row the width of the three buttons, or make the bottom card high enough for two rows. |
| UA-2 (fixed) | Products, Reorder, Stock adjustment, Cheques, Suppliers, Targets, Dashboard at 1024; Sale description | The name column shrinks to 90 px: "Aceclofe...", "Augmen...", "Ocean Vi...". Medicines and suppliers cannot be told apart. Open Products at 1024x768. Some long supplier and medicine names are also cut at 1366. | OWN | `Theme.cs:271,314`; grids in `Views/ItemsView.cs:32`, `SuppliersView.cs:38` | Minimum of about 200 px for the name column; hide less important columns when the window is narrow; show the full text in a tooltip. |
| UA-3 (fixed) | Cashier waiting list, Suppliers, Products, Sale | Figures and numbers are cut: a slip of Rs 1,120.00 shows "1,120....", credit limit "259,000...", "Over by 36,198...", batch "B261..." on the sale lines, rack "A1...", supplier phones. Open Cashier menu with a slip over Rs 999. | OWN; money must be readable | `Views/CashierView.cs:66`, `SlipView.cs:48`, `SuppliersView.cs:38` | Size figure, batch and phone columns to their widest text (`Theme.FitColumns`). |
| UA-5 (fixed) | Claim bills at 1024 | "Saved claims" shows one row at most, Reprint wraps onto its own line and the columns need sideways scrolling. Open Claim bills at 1024x768. | R23, OWN | `Views/ClaimView.cs:51-55` | Make the saved-claims card share the height; keep the search row on one line. |
| UA-4 | Login and main window at 125% Windows scaling | **Calculated, not rendered.** The program declares no DPI awareness. If Windows scales it, 1366x768 gives 1093x614: the login window (about 620 high) and the main window's minimum height of 640 do not fit. If Windows instead passes 120 DPI through, text grows inside fixed pixel boxes. Set a PC to 125% and start the client. | OWN (8.1 PCs, maybe 120 DPI) | `MainForm.cs:120-121`, `LoginForm.cs:30`; `Client/MadaraClient.csproj` | Test on a real 8.1 PC at 125%. Lower the minimum to about 1000x560 with scrolling, and choose and test one DPI mode. **Fixed: DPI aware, screen fonts sized in pixels (`Theme.Px`), minimum 1000x560 with scrolling, shorter login. Not run at 120 DPI or on 8.1.** |
| UA-6 | Every main action button | White text on the bright teal has contrast 2.5:1 (4.5:1 is the usual minimum): Save slip, Save bill, Add, Log in, OK. Hard to read in a bright shop or on an old screen. | OWN | `Theme.cs:23,484` | Fill primary buttons with `AccentDark` (7,122,132), about 5:1. **Fixed: `Theme.Accent` is now (7,122,132), 5.1:1.** |
| UA-15 | Settings | Values are codes: "Discount without owner approval (500 = 5%)" and "(1 = yes)" boxes. An owner who types 5 for 5% allows 0.05%; no unit shows beside the box. Open Settings, Sales rules. | OWN (errorless, not computer-savvy) | `Views/OwnerViews.cs:88-89,121` | A percent box that converts to basis points, and tick boxes for yes/no. **Fixed: percent and rupee boxes (stored values unchanged), tick boxes.** |

## Minor

| ID | Screen | Problem and how to see it | Criterion | Where | Suggested fix |
|---|---|---|---|---|---|
| UA-7 (fixed except Medicine sales) | Many grids at 1024; Medicine sales at both sizes | Columns are reached only by scrolling sideways (GRN amount, Products expiry, Medicine sales 1393 px of columns). | OWN | `Ui.cs:184-196` and each `Make.Grid` | Fewer columns when narrow; details under the list. |
| UA-8 (fixed) | Bills / reprint | Column header "Order" shows as "OR...". | OWN | `Views/BillsView.cs:29` | Width 65. |
| UA-9 (fixed) | Reorder at 1024 | The sentence that explains the suggested quantity ends in "...". | OWN | `Views/ReorderView.cs:35` | Two lines. |
| UA-10 (fixed) | Side menu (owner) | "Targets and commission" is cut to "Targets and commissi". | OWN | `MainForm.cs:157,293`; `Views/TargetsView.cs:15` | Menu text "Targets". |
| UA-11 (fixed) | Dashboard at 1024 | The non-moving items sentence is too long for its label (measured; below the fold in the screenshot). | OWN | `Views/DashboardView.cs:194` | Let the label grow to two lines. |
| UA-16 (fixed) | Dispense, Customer return, Bills, Expiry notices, Labels (empty) | A blank grid with no sentence saying why or what to do. Claim bills, Purchase orders, Stock count and Messages do this well. Open each on a new shop. | R23 (empty state) | `Views/DispenseView.cs:25`, `CreditNoteView.cs:39-40`, `BillsView.cs:29`, `ExpiryView.cs:27`, `LabelView.cs:23` | One line per grid, for example "Scan a bill to load it". |
| UA-19 (partly fixed) | Across screens | Names and places differ: "Add item" (Products) / "New item" (GRN) / window "New product"; the date screens use Show, Refresh, Search, Load or Find; some dates are typed, others picked; Settings has Save at top right, others left; "Payment" on Cashier only loads a slip; "Or within days" reads oddly. | OWN | `Views/ItemsView.cs:45`, `CashierView.cs:179`, `ExpiryView.cs:35` | One verb per action, one place for Save, date pickers everywhere. |
| UA-20 (fixed) | New product, dosage label | The form opens with fields below the fold (Barcodes, "Add a phrase"); inside the label editor the last box is cut. | OWN | `Views/ProductForm.cs:40`, `LabelEditor.cs:44` | Taller window or two columns. |
| UA-12 | Cashier menu | Keys are typed into captions ("Save bill   F5", "Clear  Esc", "Refresh F3") while every other screen shows a badge. | OWN (consistency); SL:16 | `Views/CashierView.cs:180,232,236` | `Theme.KeyHint`. **Fixed: badges.** |
| UA-13 | Attendance, Claim bills, Messages, Targets | Buttons with no key: Show, Insurers..., Search, Cancel message, Try again, Print, Send to owner, Shop target, Commission rate. | R23 | `Views/AttendanceView.cs:36`, `ClaimView.cs:53`, `MessagesView.cs:39-41`, `TargetsView.cs:35` | Add keys with `Theme.KeyHint`, or narrow R23 to main actions. **Fixed: every button has an F-key badge; the main window presses it.** |
| UA-14 | Side menu captions, grey help lines, Messages warning | Small grey text has contrast 2.8:1 (menu group captions, 7.5 pt), 4.3:1 (help lines) and 3.7:1 (orange warning). The Sale key strip is also 8 pt. | OWN | `MainForm.cs:132`; `Theme.cs:22,29`; `Views/SlipView.cs:130` | Darker grey, at least 9 pt. **Fixed: darker grey and orange, menu captions 9 pt. The Sale key strip stays 8 pt.** |
| UA-17 | Status bar | A message stays after moving to another screen: "Slip SL000841 loaded." under Products. | OWN | `MainForm.cs:143,324` | Clear the message in `Open`. **Fixed: cleared on page change and after 30 s.** |
| UA-18 | Side menu (owner) | At 768 high about 13 entries, from Suppliers to Settings, are only reached by scrolling the menu. | OWN | `MainForm.cs:124,289-299` | Collapsible groups, or smaller rows. **Fixed by scrolling: mouse wheel over the menu, current entry kept in view, no sideways bar. Not all 28 entries show at once.** |

## Tests (as audited)

UA-4, UA-6, UA-12, UA-13 and UA-14 are fixed: their tests run, and their exclusions are removed from the passing checks. UA-15, UA-17 and UA-18 are covered in `UiTests.Shell.cs`. The text below is the original audit.


13 checks pass and guard everything outside the known defects. 14 tests are skipped as `UI DEFECT UA-1` to `UA-14`
(UA-5 is `Claim_list_is_usable_at_1024`); all 14 were run once without `Skip` and failed. UA-15 to UA-20 come from reading
the screenshots and have no automatic check. The exclusions in the passing checks are by screen and text, so remove each one
when its defect is fixed.

## Fix status (layouts)

- Fixed in `src/Client/Views`: UA-1, 2, 3, 5, 8, 9, 10, 11, 12, 16, 20; their tests no longer skip.
- UA-2, 3, 7: `Views/ColumnFit.cs` sizes columns to their content and, in a narrow window, hides the least important
  ones; the hidden values are in the row's tooltip.
- UA-19 partly: "New item" (Products, GRN, window title), "Load slip", "Expiring within (days)", Settings Save on the
  left. Still open: typed versus picked dates, and Show / Refresh / Search / Load / Find.
- UA-7: fixed except Medicine sales, where `UiTests` requires every figure column to keep its width; its test stays skipped.
- Open: UA-4, 6, 13, 14, 15, 17, 18.
- The audit test now stubs `ProductForm.Open`, because it presses "New item", which opens a modal form on Products.

## Round 3 (6bffdc1)

**Method.** `src/Tests/UiRound3Tests.cs` (part of `UiAuditTests`) opens every side-menu page of every role at the client
areas of a maximised window on 1024x768, 1280x720, 1366x768, 1600x900 and 1920x1080, with sample data, a very long
English and a very long Sinhala medicine name, a long supplier, shop and user name. The owner runs at all five sizes;
the other roles at 1024x768 and 1280x720. Screenshots (`r3-*.png` in
`MADARA_SHOTS`) were read for the owner's pages (1024, and samples of the other sizes); the other roles were covered
by the layout rules. 1600 and 1920 are drawn in a window larger than the test PC's screen.

**Scaling.** The client is DPI aware with fonts fixed in pixels, so 125% and 150% draw the same pixels; a test fails if a
control on a page takes a point-sized font. **Not run at real 120 or 144 DPI, on Windows 7 or on 8.1.**

**Criteria.** SL = `docs/specs/screen-layout.md`; R23 = `docs/specs/release2-3.md:18`; OWN = "a well designed, UI
friendly, easy to handle, errorless system".

Sample data for the steps below: `DemoData` (owner / 1111). "Long name" means a name of about 90 characters.

| ID | Severity | How to see it, and what was wrong | Criterion | Fix | Test (`UiAuditTests`) |
|---|---|---|---|---|---|
| UR-1 (fixed) | Major | Maximise on a 1280x720 screen and open Sale or Cashier menu: the page had both scrollbars, and on Cashier the 0 and Exact keys and Clear were cut off. | OWN; SL Cashier | `MainForm.SizeSheet`: scrolls below 520 high, and one scrollbar no longer brings the other. | `Sweep_no_page_scrolls_as_a_whole_on_these_screens`, `A_low_window_scrolls_one_way_only` |
| UR-2 (fixed) | Major | Give a medicine a long name and add it on Sale: the bar under the lines ended in "..." before "Expires" and the date. | SL:8 (time until expiry is shown) | The name is shortened; date and time left are always whole. | `Sweep_the_expiry_date_is_never_cut_off` |
| UR-3 (fixed) | Major | Long shop name and display name, 1024 wide, save a bill: the status message ("... Change Rs ...") was cut. | OWN | Long names are shortened (whole in the tooltip) and make way for a long message. | `Long_names_do_not_cut_the_message_in_the_status_bar` |
| UR-4 (fixed) | Major | Open any page and press Tab: focus went to the list or the bottom rows first and worked upwards (Purchase / GRN: invoice header after the item lines). | OWN (keyboard use) | `Tabbing.ByPosition` as Tab is pressed, and on the product window: across, then down. | `Sweep_Tab_goes_down_the_screen_as_it_is_read`, `Tab_starts_at_the_top_of_the_screen` |
| UR-5 (fixed) | Minor | Customers at 1024x768: the pay later limit read "20,000....". | OWN (money is readable) | `ColumnFit` on the customer list. | `Sweep_money_and_dates_in_lists_are_shown_in_full` |
| UR-6 (fixed) | Minor | Cashier menu at 1024x768, load a slip: "Rs" and the figure on separate lines. | OWN | `Theme.Fit` takes a smaller font before parting them. | `An_amount_is_not_parted_from_its_Rs` |
| UR-7 (fixed) | Minor | Sign in with a long display name, open Sale: the name wrapped and Remove, New sale and Return lost their lower edge. | SL Sale bottom row | One line, "..." and tooltip. | `Sweep_nothing_lies_outside_the_window` |
| UR-8 (fixed) | Minor | Reports, Sales over time, 1280x720: the table showed two rows. | R23, OWN | The chart leaves room for three. | `Sweep_grids_show_at_least_three_rows` |
| UR-9 (fixed) | Minor | Settings at 1280x720: "Favourite items" was cut at the bottom. | OWN | Section rows 2 px lower. | `Sweep_nothing_lies_outside_the_window` |
| UR-10 (fixed) | Minor | Assistant, "Assistants may make credit notes" off, Customer return, Load a bill: the pop-up said only "forbidden". | R23 (plain errors) | "You are not allowed to do this. Ask the owner." See OQ-361. | `A_refusal_is_said_in_plain_words` |
| UR-11 (**open**) | Minor | Claim bills at 1280x720: the saved claims list shows two rows. Not edited: the view is being changed elsewhere. | R23, OWN | Give the card more height. | `Sweep_the_saved_claims_list_shows_three_rows_at_1280` (skipped) |
| UR-12 (fixed) | Minor | Products > New item (also goods received line, new purchase order, non-moving list): the title bar had the generic Windows icon. | OWN | The shop icon. | `Product_windows_carry_the_shop_icon_and_show_an_item_as_active` (product window only) |
| UR-13 (fixed) | Minor | A pop-up with a drop-down of long names (Batch, Which item?, supplier): the open list cut them. | OWN | The list widens to its longest entry, up to 700 px. | `A_long_choice_is_read_whole_in_the_open_list_of_a_pop_up` |
| UR-14 (fixed) | Minor | "Shift actions" used U+25BE, which Windows 7's Segoe UI may not have (not seen on a Windows 7 PC). | OWN (Windows 7 counters) | U+25BC. | `Screen_words_use_only_symbols_Windows_7_can_draw` |
| UR-15 (**open**) | Minor | Claim bills: the Saved claims search box is a bare bordered box, unlike every other input. Not edited. | OWN (consistency) | `InputBox`, as elsewhere. | none |
| UR-16 (fixed) | Minor | Products > Edit: there was no Schedule III box (only New item had it), and the update request had no such field, so a wrong flag could not be corrected. | OWN (errorless) | The box is on Edit item, for the same people who may tick it on New item (owner, or a user allowed to manage stock). The change is in the item_update audit record. A request without the field leaves the flag as it is. | `Edit_item_can_correct_a_wrong_Schedule_III_flag_and_it_is_audited` |
| UR-17 (fixed) | Minor | Cashier > Shift actions > Paid in / out: "Type" listed the stored codes paid_in, paid_out, petty, expense, and the status line repeated them. | R23 (plain words) | Paid in, Paid out, Petty cash, Expense. The stored codes are unchanged. | `The_cash_in_out_pop_up_names_its_kinds_in_words` |
| UR-18 (fixed) | Minor | Cashier menu at 1024x768: the change read "Change Rs" on one line and "0.00" on the next. | OWN (money read whole) | A smaller size is chosen before the line may wrap `An_amount_is_not_parted_from_its_Rs` |
| UR-19 (fixed) | Minor | Bills / reprint, "Paid by" showed the stored codes (cash, credit, lankaQR); reports called pay later "Credit". | R23 (plain words), OWN | Cash, Pay later, LankaQR, as on the cashier tiles. The printed bill is unchanged. | `Bills_and_reports_name_the_ways_of_paying_as_the_cashier_tiles_do` |
| UR-20 (fixed) | Major | Reports and Medicine sales: Tab reached Refresh, two rows high, before Period and the other filters. Found by the reviewer; the Tab check only looked for upward jumps. | R23 (keyboard) | Captions no longer set where a row begins. The check now also catches a control reached before one above it or to its left in the same row. | `Tab_on_the_report_filters_reaches_Refresh_last`, `Sweep_Tab_goes_down_the_screen_as_it_is_read` |
| UR-21 (fixed) | Minor | Products > Edit: the form scrolled a few pixels and "Active" fell to its own row. | OWN | The tick boxes share one short line under the stock fields. | `The_product_form_shows_every_field_without_scrolling` |
| UR-22 (fixed) | Minor | 1280x720 at 125%: every page scrolled (508 px left, 520 asked). At 150% the last Settings section button was cut off. | OWN | Pages ask for 500 px; lower than that they scroll down only. Settings section buttons shorten to fit. Window sizes at 125% and 150% are worked out from the title bar and taskbar, not seen on a scaled PC. | `Pages_fit_or_scroll_one_way_when_title_bar_and_taskbar_are_scaled` |
| UR-23 (fixed) | Minor | The status bar was not fitted again when the shift or connection words grew. | OWN | Fitted on both changes. | `The_status_bar_is_fitted_again_when_the_connection_or_shift_words_change` |
| UR-24 (fixed) | Major (safety) | Every Yes/No question defaulted to Yes, and money pop-ups took Enter as OK, so a stray or scanner Enter could confirm. | Enter must never confirm what cannot be undone | Such questions focus No (Enter and Esc choose it); such pop-ups ignore Enter. Routine ones are unchanged. Cheques view pop-ups not changed (another developer). | `Enter_on_a_destructive_question_chooses_No_and_nothing_is_done`, `Enter_does_nothing_in_a_pop_up_whose_OK_cannot_be_undone` |

Also looked at: every page of cashier, assistant, pharmacist and preparer at 1024 and 1366; the shift pop-ups, the bill,
prescription and batch boxes, the payment tiles, card buttons and Expired filters; the message boxes. The Windows save and
print dialogs were not captured.

UA-18 stays open (28 entries cannot fit 768 high without folding groups: OQ-362). UA-19 stays open (verbs and typed versus
picked dates need the owner's choice: OQ-360).
