# Staff guide

Log in with your own username and PIN. The menu on the left shows only what your roles may do. **Log out** is
at the top right. If the bottom bar says SERVICE OFFLINE, check that the main PC is on, and check whether your
last action was saved before repeating it.

<div style="page-break-after: always"></div>

## Sale (make a slip)
1. Scan the barcode, or type a code or name (F3), set the quantity and press **Add** (F2).
2. To change a quantity, click - or + on the line. **Remove** (Del) takes a line off.
3. Check the expiry shown under the lines.
4. **Save slip** (F5). Give the printed slip to the customer for the cashier. An unpaid slip expires
   (30 minutes unless the owner changed it).

**New sale** (Esc) starts again. **Return** (F9) opens Customer return.

<div style="page-break-after: always"></div>

## Cashier menu
**Start of shift.** A bill cannot be saved without a shift. Open **Shift actions > Opening** and type the cash in
the drawer, or press **Start shift** in the warning that appears when you save.

**Take a payment**
1. Scan the slip, type its number in **Bill no** (F2) and press **Payment**, or pick it from the waiting list.
2. Discount if any: percent or rupees, with a reason. Above the limit the owner enters a PIN.
3. Choose **Cash**, **Card** or another method. Type the amount on the keyboard or keypad; **Exact** and
   **+ Rs 500/1000/2000/5000** fill cash. For cards, only the last four digits.
4. **Save bill** (F5). The receipt prints with the order number and invoice number.

**Order numbers** start at 1 in each shift and are separate from invoice numbers.

**Cash in or out** during the day: **Shift actions > Paid in / out**, with a reason. Record cash refunds as
`paid_out`.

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

If you give cash back, the cashier records it as `paid_out`. To print a receipt again, use
**Bills / reprint**; the copy is marked COPY.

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

Damaged, expired or recalled stock: the owner checks it, then the person who handles goods received takes it off in
**Stock adjustment**. No approval is entered on the computer.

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

A backup is opened with the owner's sign-in PIN, so keep it to yourself and remember it. Keep backup copies (Google
Drive, the second PC) private: anyone with a copy who guesses the PIN can open it.

<div style="page-break-after: always"></div>

## End of day
**Cashier**
1. **Shift actions > Count cash** (notes and coins), check the figure, close the shift. Note any variance.
2. **Summary** before closing shows bills, net sales, cash and card.

**Last person**
1. Check no one else has a shift open. Closing the last shift starts a backup.
2. Look at the main PC for a "Backup failed" warning; tell the owner if there is one.
3. Wait about a minute after the last shift is closed, close the program, then shut down. If the PC is
   switched off before the backup ends, one is made when it next starts.
