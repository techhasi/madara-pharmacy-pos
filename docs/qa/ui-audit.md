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
