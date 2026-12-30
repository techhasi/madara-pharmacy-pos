# Old system review (from shop screen recordings, 2026-12-30)

Source: `Information/frames` (v1_s001-223, v2_s001-070, v3_s001-024, vid1-3_*). Frames were sampled about every
fourth one; blurred or mid-transition frames were skipped. The old product's name, logo, vendor details and any
customer or staff names are left out on purpose. This is a reference for layout only. It sets no business rules.

## 1. Screens seen

General look. Windows 8.1 with a classic WinForms look. Each module has its own coloured title band with a large
first letter ("S tock Adjustment"). Forms are dense, with small serif and sans fonts, grey 3-D buttons and black
grid text on white rows. Every action button shows its key, e.g. "SAVE [F5]" or "CLOSE [F4]". A field that opens a
lookup has a small "[F]" or "[..]" button next to it. Dates are shown as "15 Jun 27". Money has two decimals
and thousands separators.

| # | Screen (frames) | Purpose and layout |
|---|---|---|
| 1 | Login (v1_s122) | Dark-blue split window with the product title and version. User Name, Password, OK (green tick), Cancel (red). |
| 2 | Counter PIN (v1_s130, 152, 216; v2_s029) | Shop name and address on dark grey. Left panel "Alerts and Notification" with numbered links: 1 Stock Alert, 2 Minus Stock, 3 Expiry Notification, plus Refresh. Large bright-blue PIN CODE box, OK/Cancel, cyan footer. |
| 3 | Counter home (v1_s127, 221, 223) | Four large icon tiles with blue link captions: Sale, Customer Return, Claim Bill, Cashier Menu. |
| 4 | Back-office main (v1_s001, 004, 070, 100; vid1_01) | Menu bar: File, Customer, Supplier, Stocks, Banking, Reports, User, Settings, System, About. Shop name top left. Left icon sidebar with section tabs CUSTOMER / SUPPLIER / BANKING (the active tab is cyan). Supplier group: Purchase GRN, Purchase Return Note, Supplier Payment, Supplier R Settlement, Purchase Order. Customer group: Sale, Customer Return Note, CCN Settlement, Customer Payment. The status bar shows date, time and user. A "Starting <form>" splash appears while a form opens. |
| 5 | Customer menu (v1_s070) | Earlier Sale, Earlier Sale Pattern II, Sale (Whole Sale), Customer Sales Quotation, Customer Return/Credit Note, Customer Payment, CCN Settlement, Customer Refund, Edit. |
| 6 | Settings menu (v1_s018) | Set Price, Set Price All Items, Set Stock Room, Global Settings, (de)activate Item/Customer/Supplier/Staff, Default Customer [CASH SALE], Default Doctor, Set Correct Expiry Date, **Set Items Expiry Notification Colour (at Sales)**, Item Batch Price, discount reset by category, Print Barcode, Non Returnable Items, Preparation Item, **Set Expiry Period**, Special Discount for Drugs, System Data Backup. |
| 7 | Reports menu (v1_s082; vid3_01) | Groups with blue bands. Customer, Supplier, Reference / Item Reference, Stock Movement. Product Information, Minus Stock, Total Stock Balance (value). Cheque Study (all / by supplier), Banking. Sales Inquiry, Purchase Study, Customer/Supplier Payment Inquiry, Profit N Loss Statement, Product Sale By Days, Bill-wise. Product Expiry Notification, Price Register, Open/Shop Stock, Stock Adjustment, Cancelled Customer Transactions, Day End Summary. Cashier Summary, Mark Up, Sales Gross Profit, Stock Alert Log. Some text is partly illegible. |
| 8 | Sale Invoice (v1_s132; v2_s001-017; vid2_01) | Teal/slate header "SALE : INVOICE", with user and date-time at the right. Header fields: DOCTOR [..], PATIENT [..] + name, Age, TP. Top right: Min Stock and Stock boxes. When an item is picked, a **green info bar** shows the item name, "Expiry Date: 15 Jun 27" and "N Month(s)" to expiry. Dark-blue entry row: Item, Description, Qty, Dis%, Price, Amount. Grid: Item Code(s), Description, Qty, Dis%, Unit Price, Amount, then Number of Item(s). Bottom-left buttons: My Sale, Receivable Bills, Bill Cancel, PRINT [F10], HOLD SALE [F3], PRODUCT, CANCEL BILLS, RETURN [F9], SAVE [F5], CLOSE [F4]. Totals at bottom right: Gross Total, Bill Discount % [F11], Deductions [F12], and a **large bold Net Total**. After saving it asks "DO YOU WANT TO PRINT?" (Yes/No). |
| 9 | Batch Price popup (v2_s009-011) | Opens when an item has more than one batch or price. The user picks a row; Close [Esc]. |
| 10 | Item Search (v1_s136, 140; v2_s004, 013; vid2_01) | Light-blue dialog. Radio Name / Generic / Code, each with its own text box. A "Detail Search [Home]" panel shows the picked name and code. Grid: Name, Description (generic), Scale (pack), CurSelling, Code, MainQty, BinLoc, ExpDate. The selected row is dark teal; other rows alternate light blue and white. Footer: "[Home] Key to Search letters", Refresh [F5], OK, Cancel. |
| 11 | Cashier window (v1_s154-211; v2_s033, 049, 070) | Blue swoosh header, user top right. Bill No [F2], orange **Pay Now [F5]**, Pay Later [F6], tick "Show Cash Customer's Bills Only". Waiting-bills grid: Bill No, Amount, User, Cash Tend, Date, Customer; the selected row is bright blue. Transaction row: Cashier Opening, Paid In, Paid Out, Refund, Bill Cancel, Petty Sales [F12], Cash Bank Deposit, Cashier Close. View & Inquiry row: Business Summary, Cash Flow, Sold Items + Staff, Staff Study, Bill Inquiry, Claim Bill, Supplier Payment, Customer Payment. Refresh [F3], Close [F4]. |
| 12 | Opening balance (v1_s168) | Teal header, one Amount box, Confirm [F5] / Cancel [F4], teal footer with date, time and user. |
| 13 | Counted cash (v1_s207) | Grid Note Name / Count / Value for 5000, 2000, 1000, 500, 200, 100, 50, 20, 10, 5, 2, 1, 0.50, 0.25. Help text: type a count and press Enter; Esc cancels; select a line and press Enter to change it. Calculate Total Value, Confirm [F5], Cancel [F4]. |
| 14 | Settlement type (v2_s037, 039) | Dark header: Date, Time, Bill #, User. Bill lines grid with Gross / Discount / Net. A green band of big icon buttons: Edit Customer, Cash Part Payment, Voucher/Coupon, Cash N Credit Card, Cheque, Credit Card, Cash (highlighted). |
| 15 | Card payment (v2_s041) | Navy header. Bill #, Bill Total, Receivable in a big blue box, Paying Now, Card Company list, card number in four 4-digit boxes, Save/Close. |
| 16 | Cash payment (v2_s045) | Bill #, Bill Total, Receivable in large blue cells, Tendered, Save/Close. |
| 17 | Bill Cancel (v1_s176; v2_s058, 066) | Bill/Invoice # [..], Date, Bill Type, Staff, Customer, then the bill's lines grid with Gross/Net and Number of Items. "Cancel This Bill", Close. |
| 18 | Cash refund for customer return (v1_s188) | Magenta/violet dialog. CCN # [..] View Bill, Refund Amount. Right panel: CN Date, Invoice No, Net Total, Already Refund, Balance. Refund Reason (CUSTOMER RETURN), View Refund Bill, Save [F5], Close [F4]. |
| 19 | GRN / Purchase (v1_s014-026, 038) | Green title "GRN / PURCHASE" with "Last GRN No" at the right. Date (server), Bill No/Invoice, Invoice Date, INVOICE VALUE, Supp Code [F], name, address. Buttons: Pause GRN List, Purchase Order #. "Dealer Information" panel: Grand Outstanding, Credit Limit (green cells). Entry row and grid: Code(s), Description, Expiry Date, Qty, Free, Dis%, Tax%, Unit Price, Amount. Footer: Total Discount (Line), Total Tax (Line), Number of Items, Gross Total, Bill Due Date (days + date). Buttons: PAUSE Purchase, Discount N TAX, Close. |
| 20 | Purchase Order (v1_s067, 070) | Same green style. PO List, supplier, PO ANALYZER, Dealer Information. Grid: Code(s), Description, Qty, Free Qty, Unit Price, Amount. |
| 21 | Set Price (v1_s030) | Item [F], New Cost, New Wholesale, New Selling, with a "Last Value" row underneath. Note: price set here is used for future transactions. View, New, Save, Close. |
| 22 | Products (v1_s042-058) | Numbered sections: 1 Code and Name (Code, Last Code, Name, Generic, Barcode + Add More Barcodes, Pack Size + unit). 2 Category N Type (Major/Category/Special, Preparation item, Type STOCKED, Bin Location). 3 Manufacturer/Importer. 4 Stock and 5 Discount (Control/Min/Max Qty, Allowed Discount %). 6 Expiry Notification (days) and Standard PM%. 7 Prices (New Cost, PM%, Wholesale, Selling, Current Value row, Selling Price per pack). 8 PO Price and PO Pack Size, Note. Right column: Purchased Prices, Check Barcode, View, Product List, STOCK VIEW, New, Delete, Save, Close. |
| 23 | Stock Adjustment (v1_s001-010, 100-112; vid1_01) | Yellow-green. Date (server), Stock Room, Reason. A "Stock State" panel of green cells: rows Main / Free / Damaged by columns Main Stockroom / All Company. Entry: Item, Description, Current Qty, Counted Qty, Type (ADD/...), Adjusted Qty, Cost. Grid adds Add Amount, Ded Amount, Selling. Gross Total [Added] [Deducted]. Save, Close (red power icon). |
| 24 | Report viewer (v1_s088-096; v3_s012-024) | Crystal-style page viewer on the left. Filter panel on the right with a cyan module header: User (ALL) or Supplier Based On (ALL), report-type buttons (User Based Summary / Day Summary / Month Summary comparison), Date Range preset (Today, This Month To Date) with From/To, Show, Wide Window, Close. Sales by user columns: User, Gross Total, Total Discount, Net Total, Avg Sale (Bill), Return, Net Sale, # Of Bills, with a totals row. P&L layout: Total Sales, less Sales Return, Gross Sale, Purchasing Cost, less Return Cost, Gross Profit. The purchase report was seen "Not Responding" (v3_s024). |

## 2. Workflows seen
1. **Counter sale.** PIN, then Sale. The item box opens Item Search (Name/Generic/Code). Pick a row; the Batch Price
   popup appears if needed and the green expiry bar shows. Type Qty and press Enter for the next line. SAVE [F5] asks
   "Print?"; the bill then joins the cashier's waiting list.
2. **Payment.** In the Cashier window, pick the bill (or type it at F2) and press Pay Now [F5]. On Settlement type
   choose Cash / Card / Cheque / Voucher / part payment. Then the Cash (Tendered) or Card (company + number) dialog
   opens; Save. Pay Later [F6] leaves the bill owed.
3. **Shift.** Cashier Opening (amount). During the day: Paid In / Paid Out / Petty Sales / Bank Deposit. At the
   end: Counted Cash by denomination, Confirm, Cashier Close.
4. **Cancel / refund.** Bill Cancel loads the bill by number and you press "Cancel This Bill". A customer return makes a
   CCN, and the Cash Refund dialog pays it out against the CCN, showing Already Refund and Balance.
5. **Goods received.** Supplier code [F], invoice no/date/value. Lines with expiry, qty, free, dis%, tax%, price.
   The footer totals are checked against the invoice value; set the due date in days; Save. The GRN can be paused
   and resumed.
6. **Stock adjustment.** Choose the stock room and a reason, type the counted qty per item; the system works out
   ADD/DEDUCT and the value; Save.
7. **Reports.** Open the report, choose filters and a preset period on the right, press Show, read it in the page
   viewer.

## 3. What staff rely on to recognise screens
- **Colour per module**: green for purchasing (GRN, PO, Products), yellow-green for Stock Adjustment, teal/slate for
  Sale, blue for Cashier and payments, magenta for refunds, a cyan header on report filters.
- **The key printed on every button** ("SAVE [F5]", "CLOSE [F4]", "PRINT [F10]") and the same keys on every
  form: F5 = save/confirm/pay, F4 = close/cancel, Esc = close popup, F2 = bill number box.
- **Fixed regions**: header fields top, entry row above the grid, buttons bottom left, totals bottom right with
  the big Net Total.
- **Captions**: Sale, Customer Return, Cashier Menu, Purchase GRN, Stock Adjustment, Expiry Notification.
- **Alert counts at sign-in** (stock / minus stock / expiry) seen every time the counter is unlocked.
- **The green expiry bar** with "N Month(s)" when an item is picked.

## 4. Gap table (old vs ours)
Ours = `src/Client/Views`, `docs/staff-guide.md`, `docs/requirements-audit.md`. Status: M = missing, D = different,
B = ours already better.

| Area | Old | Ours | St | Recommendation |
|---|---|---|---|---|
| Column sorting | Not seen | No list sorts on header click (`Make.Grid` in Ui.cs builds a ListView with no ColumnClick handler). Medicine sales has only a "Sort by" combo | M | Owner request: click once for ascending, twice for descending, a third time to reset. Show an arrow in the header. Compare numbers, money and dates as values, not text. Build it once in `Make.Grid` so every list gets it |
| Medicine sales tab | n/a | The owner reports a crash on opening | M | Reproduce, fix and add a UI test that opens the tab with demo data and with an empty database |
| Key on every button | "SAVE [F5]" everywhere | Keys exist (SlipView.cs:148-156, CashierView.cs:334-336) but not all are shown on buttons | D | Print the key in each caption, in the old style |
| F-key map | Sale: F3 hold, F4 close, F9 return, F10 print, F11 bill discount, F12 deductions. Cashier: F5 pay, F6 pay later, F2 bill, F3 refresh | Sale: F2 add, F3 search, F4 alternatives, F6 hold, F7 held, F8 batch, F9 return, F10-F12 favourites | D | Owner to decide whether to move to the old keys (question 1). F5, F9, F2 and F3 (cashier) already match |
| Module colours | One colour band per module | One teal theme for all | D | Add a thin coloured title band per module (green GRN/Products, yellow-green adjustment, blue cashier, magenta returns); keep the rest of the theme |
| Alerts at sign-in | Stock / Minus / Expiry counts on the PIN screen | Counts are on the owner's Dashboard only | M | Show the three counts, as links, on the login or home screen for every role |
| Expiry bar at sale | Green bar: expiry date and months left when an item is picked | Expiry column in matches and cart, coloured by Ui.cs:217 | D | Add a one-line bar under the entry row: "Expiry 15 Jun 27 - 5 months", coloured like the list |
| Item search columns | Name, Generic, Scale, Price, Code, Qty, BinLoc, ExpDate; Name/Generic/Code modes | Code, Name, Generic, Price, Stock, Rack, Expiry (SlipView.cs:46), one box searches all | D | Put Name first and add Pack ("Scale"). Keep the single search box (better than three) |
| Print prompt | "Do you want to print?" after save | The slip prints on save | D | Keep ours unless the owner wants the prompt (question 2) |
| Discount at sale | Bill Discount and Deductions on the sale screen | Discount at the cashier, with an owner PIN above the limit | D | Keep ours (a rule already decided) |
| Settlement and payment | Settlement-type screen, then a dialog per method | Method tiles, keypad, quick cash (CashierView.cs) | B | Keep. Optionally reuse the old tile order: Cash, Card, Cash+Card, Cheque, Voucher, Part |
| Card details | Card company + full 16-digit number | Last four digits only | B | Keep (privacy). Card company is not recorded, which the shift printout needs (I-07, question 3) |
| Pay Later / credit bills | Pay Later [F6], Receivable Bills | Credit deferred to R2 | M | Owner to confirm R2 timing (question 4) |
| Counted cash | Grid with 0.50 and 0.25 coins | Count cash exists | B | Check the denomination list matches; ask about cent coins (question 5) |
| Refund against credit note | Cash Refund dialog with Already Refund / Balance | Cash back is a manual `paid_out` | M | Add "Refund credit note" in Cashier menu, tied to the note, with the balance (question 6) |
| Bill cancel | In the Cashier window and on the sale screen | Daily summary (owner), within 24 h | D | Also put a "Bill cancel" button in Cashier menu for allowed roles (question 7) |
| Cashier inquiries | Business Summary, Cash Flow, Sold Items + Staff, Bill Inquiry | Summary only | M | Add Bill inquiry (find a bill by number or date) to Cashier menu |
| GRN header | Last GRN No; supplier outstanding and credit limit; due date in days | GRN no after save; dues in Suppliers | D | Show the supplier's outstanding on the GRN screen. Credit limit: question 8 |
| Purchase order | PO + PO Analyzer | None (R2 suggestions) | M | Leave for R2 |
| Products form | 8 numbered sections, PM%, control qty, PO price/pack | ProductForm has the main fields, no PM% or PO fields | D | Group our fields into the same numbered sections, in the same order |
| Set price with last value | Separate dialog showing last cost/selling | Price edit in ProductForm | D | Show the previous price beside the new one |
| Stock state buckets | Main / Free / Damaged per stock room | One stock figure with reasons | D | Keep ours unless the owner uses Free/Damaged stock (question 9) |
| Report presets | Today / This Month To Date, Wide Window | Period filter, charts, Excel/PDF/CSV | B | Add a "This month to date" preset if it is missing |
| Reports list | P&L, Cancelled transactions, Price register, Stock alert log, Mark up | Sales, payment, staff, items, stock, purchases, daily | M | Add Cancelled transactions and Price register first. P&L is R2 |
| Counter home | Four big tiles | Side menu always shown (screen-layout.md "Not copied") | D | Keep the side menu with the same captions; Claim Bill is unknown (question 10) |
| Doctor / patient on sale | Header fields | No prescription request (OQ-36) | D | Keep (owner decision) |
| Status bar | Date, time, user always shown | User and roles at the top right | D | Add the date and time next to the user |
| Logo | n/a | The owner reports no side padding | M | Add left and right padding to the logo in the top bar and on the login screen |

## 5. Expiry and stock lists: colours and sorting
- There is a setting "Set Items Expiry Notification Colour (at Sales)", so the colour shown at the sale screen can be
  set. Only the green bar was seen. No red or amber state was captured.
- A per-product "Expiry Notification" in days (Products, section 6) and a global "Set Expiry Period" exist.
  Thresholds are probably set per item with a shop default. This is not confirmed.
- The PIN screen lists Expiry Notification, Stock Alert and Minus Stock as counts with links. Reports include
  Product Expiry Notification, Minus Stock and Stock Alert Log. Their contents were not captured.
- Item Search shows ExpDate and MainQty but no row colour by expiry. The selected row is dark teal and other rows
  alternate.
- No grid in any recording sorted on a header click, and no sort arrows were seen.
- Ours today: Ui.cs:217 shows red under 7 days and orange under 30. Expiry notices colours rows by band
  (ExpiryView.cs:17,66). Products shows Expired in red and Low/Expiring in orange (ItemsView.cs:107-108).

## Questions for the owner
1. Should the Sale keys move to the old ones (F3 hold, F4 close, F10 print), even though our F3, F4 and F10-F12
   are already used for search, alternatives and favourites?
2. Should the Sale screen ask "Print?" after saving, as before, or always print?
3. Should the card company be recorded for each card payment (for the shift printout)?
4. Is "Pay later" (customer credit) needed now, or in Release 2 as planned?
5. Do 50-cent and 25-cent coins still need a line in Count cash?
6. When cash is given back for a return, should it be recorded against the credit note, showing what is already
   refunded and the balance?
7. Who may cancel a bill from the Cashier menu: owner only, or cashiers as well?
8. Do suppliers have credit limits that the GRN screen should warn about?
9. Do you use separate "Free" and "Damaged" stock, or is one stock figure with reasons enough?
10. What was "Claim Bill" used for?
11. Expiry colours at the sale screen: which colours, and at how many days? Is that per medicine or for the whole
    shop? Should Expiry notices use the same days?
12. What counted as "Minus Stock" in the old system: stock sold below zero, or stock below the minimum level?
