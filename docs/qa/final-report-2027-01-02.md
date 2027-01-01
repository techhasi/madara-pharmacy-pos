# Final QA report — 2027-01-02

Branch `feature/prototype`. This round covers the work of 2027-01-01 and 2027-01-02: Bloomwire SMS, the owner's demo
package, start screens per role, no pop-up after saving a slip, faster screens, and Remove / reverse buttons. It then
covers a test round by three testers, with a review of their fixes.

All testing ran on the development PC (Windows 11), against throwaway test databases. No real shop data, production
database, payment or SMS provider was touched (Bloomwire is replaced by `src/Tests/FakeBloomwire.cs`).

## Totals

| Run | Code | Passed | Failed | Skipped |
|---|---|---|---|---|
| Full suite (`.claude/verify.sh`) | 1cd02bc, Remove buttons merged | 971 | 0 | 3 |
| Full suite | test round fixes, before review fixes | 997 | 0 | 3 |
| Full suite | final code of this commit | 998 | 0 | 3 |

The 3 skipped tests are the guide screenshot tool (it runs only when `MADARA_GUIDE_SHOTS` is set) and two layout checks already
marked Skip with a reason. No test was weakened, skipped or deleted to pass. One test was renamed to say what it really checks
(see Review below). Two asserts in a tester's file were changed to expect the error code the merged fix uses (`item_removed`),
with the same behaviour checked.

## What was tested

- **Remove / reverse** (src/Tests/RemovalTests.cs, RemovalQaTests.cs, UiTests.Removal.cs, QaHunt4Tests.cs):
  - each role;
  - removing twice;
  - removing what is in use: a product with stock, a customer who owes, the last owner, a user with an open shift;
  - restore keeps data;
  - a double reversal balances to the cent;
  - a simulated failure mid-save.
- **Start screens** (UiTests.cs, UiTests.StartPage.cs): every role, a person with several roles, and extra rights.
- **Money, stock, security** (QaHunt4Tests.cs and the earlier QaHunt files):
  - every route as each role, with no, forged and signed-out logins;
  - extreme numbers, SQL-looking text and Sinhala text: no server error;
  - two counters racing for the last unit.
- **Screens** (UiKeysQaTests.cs, UiStatesQaTests.cs, UiServiceDownQaTests.cs, UiAudit*):
  - every tab and settings section at 1024, 1366 and 1920 wide;
  - shortcut keys, Esc and Enter;
  - with the service stopped, every button of every role's screens: no crash, a plain message, no hang.
- **Speed**:
  - test data: 8,000 added products, 60,000 bills and 3,000 customers.
  - Longest time the screen was busy: under 0.5 s.
  - Expiry notices' first open takes about 1.1 s in the background.

## Defects found and fixed this round

| # | Defect | Where | Test |
|---|---|---|---|
| 1 | A removed product still took new stock (GRN, free stock, a rise in adjustment or count), which could not be sold or seen | GrnHandler, FreeStockHandler, StockAdjustmentHandler, StockCountHandler, Removals.cs | RemovalQaTests, QaHunt4Tests |
| 2 | The same through confirming a GRN saved before the removal, and through running a batch import file again | GrnHandler.Confirm, Import.cs | QaHunt4Tests |
| 3 | Del removed a saved stock count figure or note, or a favourite item, without asking | StockCountView.cs, SettingsFavourites.cs | UiKeysQaTests |
| 4 | "Start shift" showed Enter on the action, but Enter pressed Cancel | Ui.cs ShowWarning | UiKeysQaTests |
| 5 | Everyday Yes/No questions ignored Esc | Ui.cs ShowConfirm | UiKeysQaTests |
| 6 | Reports > Purchases cut the invoice date, and a long supplier name pushed money off screen | ReportView.cs | UiStatesQaTests |
| 7 | The refusal for a removed product did not say which product | Removals.cs | QaHunt4Tests |
| 8 | Sending or cancelling held SMS (charged or not undoable) used the routine question | SettingsSms.cs | existing SMS tests |

Fixed earlier in this period, each with a test:
- a cancelled print counted as printed;
- free units costed in the medicine report;
- a bounced cheque allowed a cash refund;
- text clipped on the profit figures;
- the Cheques list put open cheques last;
- the Remove buttons' own review findings (restore wiping data, pay later switched back on, a return bringing back a product the owner had unticked);
- the PowerShell 2 check on the packaging scripts.

## Review

A reviewer read all fixes of the test round and reported no blockers and no majors. Its 8 minors were all fixed: defects 2,
7 and 8 above, and four in the new tests:
- A race test could not fail on a race. It now checks that Remove does not disturb two counters racing for the last unit,
  and is named for that.
- A timer count could make a key test fail for no reason.
- A test kept a network port open.
- A screen that hung with the service down passed silently. It now fails the test.

## Open, waiting for the owner

New questions OQ-393 to OQ-395, OQ-401, OQ-403 to OQ-405 and OQ-420 are in OPEN-QUESTIONS.md. The most important:
- **OQ-405** (patient safety): a bill paid before its batch expired can still be dispensed after the expiry date.
- **OQ-401**: supplier returns, free stock, goods received and returns against a bill can be saved twice if the answer is
  lost and Save is pressed again.
- **OQ-403 / OQ-404**: cancelling a received cheque leaves the debt paid, and a reversal can put debt on a removed customer.
- **OQ-394**: unticking "Active" on a customer or user skips the checks the Remove button makes.
- **OQ-393, OQ-420**: refusing stock for a removed product, and Del on unsaved lines not asking. Both were assumed; confirm them.

## Not tested

- **Windows 7 and Windows 8.1:** nothing has been run on either, the target systems of the shop's PCs. The packaging
  scripts pass a PowerShell 2 check only.
- **Real hardware:** real printers, the BOC card machine, Sampath LankaQR, and the Bloomwire account and sender ID.
  Bloomwire is still waiting for registration.
- **Speed limits:** measured only on this development PC. Year ranges of reports were not re-timed; earlier runs gave
  1.2 to 2 s for a year of Medicine sales when the PC is busy. Reorder holds the screen about 0.35 s.
- **SMS:** a refusal on the offers sender ID holds the whole SMS queue. This is noted under OQ-383, to fix before offers are built.
