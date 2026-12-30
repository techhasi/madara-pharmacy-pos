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
2. To change a quantity, click - or + on the line. **Remove** (Del) takes a line off.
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

Dispense: **F5**. Expiry notices, Products batches, Users and Reports buttons that show **Enter** work with the
Enter key.

<div style="page-break-after: always"></div>

## Cashier menu
**Start of shift.** A bill cannot be saved without a shift. Open **Shift actions > Opening** and type the cash in
the drawer, or press **Start shift** in the warning that appears when you save.

**Take a payment**
1. Scan the slip, type its number in **Bill no** (F2) and press **Payment**, or pick it from the waiting list.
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

To print a receipt again, use **Bills / reprint**; the copy is marked COPY.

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

<div style="page-break-after: always"></div>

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
