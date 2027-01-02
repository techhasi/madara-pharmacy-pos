# Staff guide

Log in with your own username and PIN. The menu on the left shows only what your roles may do. **Log out** is
at the top right.

**Keys.** A button that has a keyboard key shows it in a small box on its right, for example **Save slip** `F5`.
**Enter** and **Esc** answer pop-ups (OK and Cancel).

**Status bar** (bottom of the window): shop name, who is signed in and their roles, your shift (open since what time and
how many orders, or No shift), the link to the main PC, the date and time, and the program version. The shift figure
is updated when you open a screen and when this counter opens or closes a shift or saves a bill. If the link says
**Reconnecting...**, check that the main PC is on, and check whether your last action was saved before repeating it.

<div style="page-break-after: always"></div>

## Sale (make a slip)
1. Scan the barcode, or type a code or name (F3), set the quantity and press **Add** (F2).
2. To change a quantity, click - or + on the line, or type it: right after a scan press **Enter**, type the number and
   press **Enter** again (Esc cancels). On any line, type the number, press Enter or double-click it. The number is the
   whole quantity of that medicine on the sale; 0 takes it off. **Remove** (Del) takes a line off.
3. Check the coloured expiry bar under the lines, for example "Expires 2027-01-04 — 5 days". Red means under 7
   days; the other colours are the same bands as in **Expiry notices**. Expired batches cannot be sold.
4. **Save slip** (F5). Give the printed slip to the customer for the cashier. An unpaid slip expires
   (30 minutes unless the owner changed it).

**New sale** (Esc) starts again. **Return** (F9) opens Customer return. Search results show the name first, then
the pack size.

**Sale keys** (also listed at the bottom of the screen)

| Key | Does | Key | Does |
|---|---|---|---|
| F2 | Add | F7 | Held sales |
| F3 | Search box | F8 | Change batch |
| F4 | Alternatives (same generic) | F9 | Return |
| F5 | Save slip | Alt+1 to Alt+9, F10 to F12 | Favourite buttons |
| F6 | Hold the sale | + / - | One more or one fewer of the selected line |
| Del | Remove the selected line | Esc | New sale |
| Enter, or digits | Type the quantity of the selected line | | |

Dispense: **F5**. Expiry notices, Products batches, Users and Reports buttons that show **Enter** work with the
Enter key.

<div style="page-break-after: always"></div>

## Cashier menu
**Start of shift.** A bill cannot be saved without a shift. Open **Shift actions > Opening** and type the cash in
the drawer, or press **Start shift** in the warning that appears when you save.

**Take a payment**
1. Scan the slip, type its number in **Bill no** (F2) and press **Load slip**, or pick it from the waiting list.
2. Discount if any: percent or rupees, with a reason. Above the limit the owner enters a PIN.
3. Choose **Cash**, **Card** or another method. Type the amount on the keyboard or keypad; **Exact** and
   **+ Rs 500/1000/2000/5000** fill cash. For cards, pick the **Card company** (Visa, Mastercard, Amex or Other);
   if you type card digits, only the last four.
4. **Save bill** (F5). The receipt prints at once, with the order number and invoice number.

**Bill inquiry** shows a bill from its invoice number, or its order number and day. Nothing can be changed there.

**Cancel bill** (owner only; also on **Bills / reprint**) is for a bill less than 24 hours old. Type the reason and
say whether the items go back into stock. The customer gets a credit note.

**Order numbers** start at 1 in each shift and are separate from invoice numbers.

**Cash in or out** during the day: **Shift actions > Paid in / out**, with a reason. Cash given back for a return is
not typed here: refund it against the credit note (see Returns), or the drawer will count it twice.

<div style="page-break-after: always"></div>

## Dispense and labels
**Dispense** (pharmacist, owner)
1. Scan the paid bill and check each medicine, batch and expiry against what you hand over.
2. For a dosage label, select the line and press **Label**.
3. Press **Dispense** (F5) and confirm.

**Labels** (assistant, preparer, pharmacist, owner)
1. Search the medicine, or type its name in the form.
2. Choose **Syrup / liquid** or **Eye / ear drops**, fill in dose, how often and days, and any phrases.
3. Check the preview, label size and copies, then **Print label**. The patient name is not saved.

The pharmacist is responsible for prescriptions and label wording. The system does not ask for a prescription.

<div style="page-break-after: always"></div>

## Returns
Menu **Customer return** (assistant, cashier, owner). The owner may have to allow assistants to make credit notes.
1. Type the **Invoice no** and press **Load**.
2. Select the line, **Return selected line**, give the quantity and whether it goes back into stock.
3. Without a bill: scan the code under **No bill?**, press **Add**, give quantity and refund price.
4. Enter the reason, **Issue credit note**, and give the printed note to the customer.

**Cash back** (cashier, owner; your shift must be open): type the **Credit note no** and press **Find**. The screen
shows the amount, what is already refunded and the balance. Press **Refund cash** and type what you give. Part of the
balance is allowed, more is not. The cash counts against your drawer.

To print a receipt again, use **Bills / reprint**; the copy is marked COPY. Every print again (bill, claim, label, quotation, return note, order, day summary) is
recorded and shows in the owner's exception report. A bill that comes to Rs 0 cannot be saved.

<div style="page-break-after: always"></div>

## Products and GRN
**Products** (preparer, pharmacist, owner, chosen staff): search, filter by low, out, expiring or expired, see **Batches**,
print a label. **Expiry notices** lists stock near its date.

Only the owner and chosen staff add products and receive goods (the owner ticks them in **Users**).

**Purchase / GRN** (owner, chosen staff), when goods arrive
1. Choose the supplier (or **New supplier**), type the invoice number, date, and the gross, discount and net printed on it.
   If the invoice shows VAT, type it under **VAT**: the net is gross less discount plus VAT. Tick **Cash bill** if the
   supplier marked it so (this records the mark only; it pays nothing).
2. For each invoice line: scan the item or type our code or the supplier's code (**New item** if unknown), **Add line**.
   Enter the batch (type it from the pack if the invoice has none), expiry (MM/YY or dd/mm/yyyy; a month alone means its
   last day), quantities, price, discount % and printed retail. Free goods go in **Bonus units**, not in Received.
   For the printed retail choose **per pack** or **per unit**, as the invoice shows it.
   More than one batch on the line: **Add another batch of this line**.
3. The screen shows any difference from the invoice. If you are paying now, tick **Paid now** and choose cash or
   cheque (type the cheque number); the invoice is then not shown as owed. Leave it unticked for credit.
   When it matches, **Save and add to stock**.
   A return to the supplier is recorded separately, under the supplier's **Return stock**: do not take it off here.
4. Write the GRN number shown on the invoice (**Print GRN number** if wanted).

**Credit limit.** Under the supplier, the screen shows the last GRN number, what is owed now and the credit limit. If
saving would take what is owed over the limit, a warning appears; you may still save. The owner sets the limit under
**Suppliers / dues > Edit supplier**; suppliers over it are shaded there.

Damaged, expired or recalled stock: the owner checks it, then the person who handles goods received deals with it in
**Stock adjustment**. No approval is entered on the computer.
- **Damaged:** choose the batch, **Move to damaged**, type the units. They are kept apart under **Damaged** and can no
  longer be sold.
- Damaged units leave the shop either back to the supplier (**Suppliers / dues > Return stock**, "Damaged units to
  return") or by **Write off damaged** in Stock adjustment.
- **Expired or recalled:** **Correct count** with that reason takes them off.

**Sellable** is what can be sold, **Damaged** is kept apart, **Available** is sellable less what unpaid slips hold.
**Free** is how many of the sellable units came free (bonus units and replacements); paid units are counted as sold first. Free units cost the shop nothing, so their whole price is
profit, and they add nothing to stock value or to a supplier return.

**Free replacement for expired stock** (owner, chosen staff), when a rep gives units and there is no invoice
1. In **Stock adjustment**, find the item and press **Free replacement...** (F6).
2. Choose the supplier, type the rep's name if you like, the batch and expiry from the new pack and the number of units.
3. Choose the expired batch they replace, if there is one, and press **OK**. They go into stock at no cost.
   The expired batch stays as it is: take it off with **Correct count**, reason Expired, or return it to the supplier.

## Ordering and prices (owner, chosen staff)
**Reorder** lists what is running short, from the last 30 days' sales and the minimum levels (preparers may look, without
costs). Choose a supplier (or select rows) and press **F2 Add to PO**: the items go on that supplier's draft order.

**Purchase orders**
1. **F2 New order**: supplier, then item and quantity in units, **Enter** for each; **F5 Save**. A draft can be edited (**F4**).
2. **F9 Print** or **F10 Save PDF**, then answer **Yes** to mark it sent. The prices printed are estimates.
3. When the goods arrive: select the order, **F6 Receive**. Goods received opens with the supplier and a list of what is
   still to come. Pick an item, **F2 Enter line**, type batch, expiry and cost, then save as usual.
4. An order closes by itself when everything has arrived. If the rest will not come, **F8 Close order**.

**Price update** changes many prices at once. Choose the items (supplier, manufacturer, category, name, or **All items**),
give the percentage (**+5**, **-2.5**, or margin over cost), **F5 Preview**, check the red (below cost) and orange (not the
printed retail) rows, then **F9 Apply**. Saved bills and slips keep their old prices. The **Price comparison** tab shows
what each supplier last charged and marks the cheapest.

<div style="page-break-after: always"></div>

## Stock count

Who: preparer, pharmacist, owner and chosen staff count. Only the owner and chosen staff post.

1. Stock > Stock count > **New count** (Ctrl+N). Give it a name and choose everything, one rack or one supplier.
2. Scan or type a code and press **Enter**, choose the batch, type **Counted qty**, press **Enter**. The list moves to the
   next batch. Count only stock that can be sold; leave the damaged stock you already set aside. Counting again replaces the figure.
3. Something on the shelf that is not listed: **Not in the system** (F7). It is only noted; enter it later through goods
   received or stock adjustment.
4. Owner or chosen staff: **Review differences** (F6), check, then **Post differences** (F9). Batches you did not count stay
   as they are. A batch held by an unpaid slip is not posted: wait for the slip to be paid or cancelled, count that batch
   again and post again.

### Counting with a phone

The owner turns this on in Settings > Phone (1 = on). It is off at first. The phone must be on the shop Wi-Fi. Open
`http://MAINPC:5100/m/` (the main PC's name), log in with your own username and PIN, then count as above. The owner also
sees today's figures there. The connection is not encrypted (OQ-119): use it only on the shop's own, password protected
Wi-Fi, log out after use, and turn it off if you do not need it.

## Users (owner)

**New user** adds a person; **Edit / reset PIN** changes one. Tick every role the person has. Someone with two
roles sees the screens of both. At least one role must be ticked. Only the owner can give or take away the
**owner** role, and the last active owner keeps it. After a change to roles or PIN that person signs in again.

## Reports and exports (owner)
**Reports**: choose the period, grouping, staff and payment method. Views: sales over time, payment method,
staff, top items, stock, purchases (goods received by invoice date, with the VAT total), daily summary. **Export** saves the view as Excel, PDF or CSV.

**Medicine sales**: units and value per medicine by day, week or month, with filters. **Export** saves the list,
**Export by day/week/month** the units per period.

**Daily summary** also has **Back up now** and **Cancel bill** (within 24 hours; gives the customer a credit note).

The **By payment** view also shows Card by card company. The owner keeps the list of companies in
**Settings > Sales rules**.

A backup is opened with the owner's sign-in PIN, so keep it to yourself and remember it. Keep backup copies (Google
Drive, the second PC) private: anyone with a copy who guesses the PIN can open it.

**Reports > P & L**: profit and loss for the chosen dates: sales, returns, cost of sales, gross profit, the drawer's expense
and petty cash entries by reason, and net profit. Only the dates apply.

**Reports > Exceptions**: what to check: cancelled bills, discounts you approved, sales below cost, prices off the printed
retail, price changes, stock adjustments, returns without a bill, cash refunds, voided sales, refused actions, login
lock-outs and cash differences. Choose dates, staff and type. **Export** works as on the other views.

## Cheques and banking (owner; a preparer can mark Not paid)
**Cheques** lists those you gave suppliers and those you received. Cheques from supplier payments and bills appear by
themselves; press **F2** to enter another one you received. **Only due in the next** 7 days shows what needs attention.
Choose a cheque, then **Deposited (F6)**, **Cleared (F7)**, **Not paid (F8)** or **Cancel cheque (F9)**. To bank received
cheques, choose them (Ctrl+click for several) and press **Deposit to bank (F4)**; F6 on one received cheque asks for the
bank account the same way. A cheque from a cancelled bill cannot be deposited.

**Not paid** (the bank returned it) asks for a reason and cannot be undone. The amount goes back onto what the customer
owes, or onto what you owe the supplier, and the statement shows it. It is taken out of the deposit total. If the bill
had no customer, collect the money by hand. **If you cancel a cheque you gave a supplier, the supplier dues still show
it as paid: use Reverse entry instead.**

**Bank accounts** (F2 adds one) and **Deposits** (F2 records a cash deposit). Cash taken from the drawer for the bank is
still entered by the cashier as a paid-out.

<div style="page-break-after: always"></div>

## End of day
**Cashier**
1. **Shift actions > Count cash** (notes and coins), check the figure, close the shift. Note any variance.
   A shift close slip prints: cash, refunds, expected, counted, and card totals for each card company.
2. **Summary** before closing shows bills, net sales, cash, card by company and refunds paid.

**Last person**
1. Check no one else has a shift open. Closing the last shift starts a backup.
2. Look at the main PC for a "Backup failed" warning; tell the owner if there is one.
3. Wait about a minute after the last shift is closed, close the program, then shut down. If the PC is
   switched off before the backup ends, one is made when it next starts.

<div style="page-break-after: always"></div>

## Attendance
Your first log in at a counter each day clocks you in. Before you go home open **Attendance** and press **Clock out** (F5).
Logging in on a phone does not clock you in. You see your own records and hours per day and month.

A record still open after midnight is shown in orange. The owner picks it, presses **Correct record** (Enter), types the
right times and a reason.

## Claim bills (insurance)
1. Open **Claim bills**, type the invoice number from the receipt and press **Enter**.
2. Type the patient's name, the patient's age in years and the doctor's name. All three are needed.
3. Press **Make claim and print** (F5) and choose the A4 printer. The patient signs, you sign and stamp.

A bill can have only one claim, so check the details before you press the button. To print it again, pick it under
**Saved claims** and press **Reprint**; the page says COPY.

## Targets and commission (owner)
**Targets** on the menu shows each person's sales for the month (less returns), their target and commission. Use **Shop
target**, **Staff target** and **Commission rate**. A target stays until you change it. Commission is only a report.

## Dashboard: non-moving items and target
**Non-moving items** lists what is in stock and has not sold for 90 days (Settings, Stock), dearest first; **Show the full
list** opens all of them. **Sales target** shows this month and today against the shop target.

## Messages (owner)
No SMS or WhatsApp company is connected yet, so the screen says **Provider not set** and messages only wait in the list.
**New message** (F2) adds one; promotions and refill reminders only go to customers who agreed to them.

Put your mobile number in **Settings**, then each time the last shift closes the day's summary is added to the list. On the
right you can **Show** or **Print** the summary of any date.


## Customers and pay later

- **Add a customer** (Customers, F2): ask first, and tick only what they agree to. Without "keep my purchase history" they cannot be put on a bill.
- **On a sale or at the cashier** press Ctrl+U, type the telephone number or part of the name and press Enter. Clear the box to take the customer off.
- A **Preferred** customer shows "usual discount 5%". Nothing comes off by itself; enter the discount as usual.
- **Points** (when the owner has switched them on): choose Discount "points" and enter how many to use.
- **Pay later** (F7 at the cashier) works only for customers the owner has allowed, up to their limit.
- **Pay later accounts**: pick the account to see the statement. F5 takes a payment (cash goes into your shift), F6 prints, F7 saves as Excel, PDF or CSV.
- **A return on a pay later bill**: find the credit note on Customer return and press "Apply to account" (F8). No cash is given.
- **Card terminal or LankaQR**: if the terminal declines or does not answer, nothing is saved. Take it by hand and enter the approval code.
- **Owner:** Owner settings (F6) allows pay later, sets the limit and tier; "Remove data" erases a customer's personal details once nothing is owed.
