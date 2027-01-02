# Open Questions

Each item has a default assumption used for development. Confirm with the owner before go-live.

---

## Business rules

**OQ-01 — Daily bill count**
Assumed: ~120 bills/day.
Evidence: LKR ~180,000 sales/day (from December P&L visible in video) ÷ average ~LKR 1,500/bill.
The prompt says ~200. Invoice numbers 723228 and 723231 were issued 49 seconds apart, suggesting ~180–220/hour during peak, but that is not the daily average.
*Action: ask the owner for end-of-day "Total Bills" from any recent shift summary.*

**OQ-02 — Discount rules**
Assumed: 5% for best customers (confirmed: Invoice #723231 shows exactly 5% on LKR 3,204).
Assumed: 3% for bills over LKR 7,000 (from prompt). Both rules are configurable.
*Action: confirm thresholds and whether discounts stack.*
**Closed 2026-12-30:** no automatic 3% discount on bills over LKR 7,000. Discounts stay manual.

**OQ-03 — VAT applicability**
Sri Lanka VAT Act (as of 2024, rate 18%): pharmaceutical products and drugs with therapeutic/prophylactic effect **purchased on a physician's prescription** are VAT-exempt.
OTC items (vitamins, cosmetics, medical devices sold without prescription) may be VAT-taxable at 18%.
The existing receipts show no VAT line, which is consistent with prescription drugs being the dominant product.
Assumption: Most sales are VAT-exempt prescription drugs. A small fraction of OTC/non-medicine items may carry VAT.
*Action: confirm with the owner whether any items are VAT-applicable; check if the business is below the VAT-registration threshold or whether it currently charges VAT on OTC.*
**Answered (owner, 2027-01-01):** do not charge VAT on any sale. Bills have no VAT line. VAT on supplier invoices is still recorded at goods received.

**OQ-04 — Gross margin per item**
Prompt: default 15%, recent actual ~20%.
*Assumed: configurable per item/group, default 20% for display on profitability reports.*

**OQ-05 — Loyalty: best-customer threshold**
Prompt: 5% for best customers. Exact eligibility criteria unknown.
*Assumed: owner marks customers as "preferred" in the customer profile; discount applied automatically.*

**OQ-06 — Supplier payment method**
Not confirmed. Some pharmacies use cheque + bank transfer per batch.
*Assumed: record payment method per bill as free text; full AP (accounts payable) reconciliation in Release 2.*

**OQ-07 — Prescription register: Schedule III scope (replaced by OQ-36, 2026-12-30)**
The system no longer asks for prescriptions, so no list of Schedule III drugs is needed for selling.

**OQ-08 — Pharmacist counter access**
Prompt: "ask whether the pharmacist sees purchase history at the counter".
*Assumed: pharmacist cannot see cost/purchase history; can see stock and expiry.*

**OQ-09 — Card terminal integration**
Type of terminal and protocol unknown (Banktech, VeriFone, Ingenico etc).
*Assumed: manual entry of card approval code; terminal is not integrated in Release 1.*
**Answered (owner, 2027-01-01):** the card terminal is from BOC (Bank of Ceylon). See OQ-125.

**OQ-10 — LankaQR / wallet payments**
*Assumed: cashier manually enters reference number; no API integration in Release 1.*
**Answered (owner, 2027-01-01):** LankaQR payments are taken, through Sampath Bank. See OQ-126.

**OQ-11 — Wholesale price level**
Seen in old system; conditions and authorized users unknown.
*Assumed: separate price column per item, applied when cashier selects "Wholesale" bill type.*

**OQ-12 — Expiry buffer for printing own barcodes**
*Assumed: items with expiry < 30 days are highlighted in orange, < 7 days in red; blocked from sale if expired.*

**OQ-13 — Minimum Windows version on counter PCs**
Corrected by the owner (2026-12-31): the counter and cashier PCs run **Windows 7**, not 8.1. 32-bit or 64-bit is
unknown for each, and so is the main PC's Windows. Nothing has run on Windows 7 yet.
*Action: go through the checklist in `docs/windows7.md` on every PC.*

**OQ-14 — Fridge / cold-chain items**
Fridge log mentioned. What sensors or records are needed?
*Assumed: manual entry of temperature and humidity readings twice per shift; stored in log table.*

**OQ-15 — Staff commission and targets**
Deferred to Release 3 in the prompt.
*No assumption needed yet; left as TODO.*

---

**OQ-35 — Features of the old system**
The videos show screens we have not built (see TODO.md, section 3). Which does the shop use every
day and need before switching? The old system buttons alone do not tell us their rules.

## Data migration

**OQ-16 — Glenzsoft backup format**
Need to read a Glenzsoft System Data Backup to verify import feasibility.
*Action: owner to provide a backup file; check if it is a SQL Server / Access / proprietary format.*

**OQ-17 — Opening stock count**
Prompt: "All opening stock is counted with batch and expiry before go-live."
*Assumed: a bulk-import tool accepts a CSV with item code, batch, expiry, qty.*

---

## Technical

**OQ-18 — Main PC hardware upgrade**
Owner may upgrade to i3 8th gen, 8 GB, SSD. Current unknown.
*System must run on current hardware; upgrade is optional.*

**OQ-19 — Network topology**
LAN layout (switch, IP range) unknown.
*Assumed: single switch, all PCs on 192.168.1.x/24. Service address is configurable via client config file.*

**OQ-20 — Google Drive backup**
Whose Google account? Which program syncs it on the main PC?
Built: the encrypted backup is copied into a folder that the owner sets (a `yyyy-MM` subfolder each month);
the Google Drive program must sync that folder. rclone stays as an optional route. No account is set up and
nothing has been uploaded. **Risk to check first:** current Google Drive for desktop, and current rclone builds,
may no longer support Windows 8.1. The service runs as Local System, so it cannot use a `G:` or mapped drive.

---

---

## Assumptions made while building Release 1

Each is how the software behaves today. Confirm or change before go-live.

**OQ-21 — Which discount needs the owner's PIN?**
The limit is the lowest of the slip items' own `allowed_discount_pct`; items without one use the
setting `max_discount_pct_bps` (default 5%). The automatic "3% over LKR 7,000" rule in OQ-02 is **not built**.
**Closed 2026-12-30:** the owner does not want the automatic 3% rule.

**OQ-22 — Plain HTTP on the shop LAN**
PINs, session tokens and prescription details cross the LAN unencrypted. Acceptable on a wired,
private network, or should HTTPS with a local certificate be set up?

**OQ-23 — Cancelled bill and the cash drawer**
Cancelling gives the customer a credit note; the shift still expects the cash. A cash refund is
recorded by the cashier as `paid_out`. Both paid and dispensed bills can be cancelled within 24 h.

**OQ-24 — Selling without an open shift (answered 2026-12-30)**
A bill cannot be saved without an open shift. The Cashier menu warns and offers a **Start shift** button.

**OQ-25 — Wholesale bills**
**Decided 2026-12-30:** wholesale bills are built. The owner, or staff the owner chooses, marks a sale
Wholesale: each line takes the item's wholesale price, the buyer's business name is asked and printed, and the bill is
printed as "WHOLESALE INVOICE". Also replaces the "cashier selects" assumption of OQ-11.

**OQ-26 — Return without the original bill**
The person issuing it enters the refund price. Is owner approval or a limit needed?

**OQ-27 — Status code for not enough stock**
US-01 says 422 and US-02 says 409. The service returns 409.

**OQ-28 — Encryption algorithm**
US-09 names AES-256-GCM, which .NET Framework 4.8 does not provide. The service uses
AES-256-CBC with an HMAC-SHA256 tag (encrypted and tamper-checked). Is that acceptable?

**OQ-29 — Installer**
PowerShell scripts instead of an MSI, and updates are copied by hand. Is an MSI required?

**OQ-30 — What counts as low or out of stock**
Out = no unexpired units. Low = the item has a minimum level and unexpired units are at or below it.
Items with no minimum level are never "low", so the levels must be imported or entered. Is this right?
The owner and chosen staff change an item's minimum level in Products > Edit.

**OQ-31 — Dashboard figures and reprints**
"Sales today" matches the daily report (cancelled bills included, returns shown separately); top sellers
leave cancelled bills out and do not subtract returns. Cashiers can reprint any bill, marked COPY.
Is that acceptable?

**OQ-32 — Who a sale belongs to in the staff report (answered 2026-12-30)**
"Staff" is the cashier who took the payment, not whoever prepared the slip. A return counts for the
cashier of the original bill (the issuer if there is no bill).
*Owner: a sale counts for the cashier who took the payment. Built that way.*

**OQ-33 — Payment method filter with split payments**
Choosing a method shows whole bills paid wholly or partly that way; only the payment method view shows
just the amount taken by that method. Is this right?

**OQ-34 — Figures the reports do not show (closed 2026-12-30)**
The owner wants profit (owner only). Rules are in `docs/specs/reports.md`, "Profit": sold batch's cost, bill
discount shared over the lines, returns in their own period, cancelled bills left out.

**OQ-36 — Prescriptions (decided 2026-12-30)**
The owner said the system must not request prescriptions; the pharmacist handles them. The Schedule III rule and
its setting are removed. The Prescriptions screen stays as an optional record for pharmacist and owner. Should it
be removed altogether? (Replaces the assumption in OQ-07.)

**OQ-37 — Order numbers (decided 2026-12-30)**
No bill can be saved without an open shift. The order number is one sequence for the whole shop per local day: all
counters and cashiers share it and it restarts at 1 the next day. Still to confirm: a cancelled bill keeps its number.

**OQ-38 — Invoice number**
The invoice number is the existing bill number (BL000001), not the "INV" style of the old system's receipt.
The Cashier box labelled "Bill no" takes a slip number; should it be called "Slip no"?

**OQ-39 — What "net" means per medicine**
Closed 2026-12-30: each line's share of the bill discount and the refunds of the period are taken off, for
medicines and top items. Cancelled bills stay out. Returned units are still shown apart from units sold.

**OQ-40 — Which medicines belong to a supplier**
The supplier filter keeps every medicine ever received from that supplier (confirmed GRNs and imported
opening stock), with all its sales, even units that came from another supplier. Is that what is wanted?

**OQ-41 — Slow movers**
"Not selling" is any active item with nothing sold in the chosen dates (and by the chosen staff or method),
including items with no stock and items added during the period. Every item counts as a medicine, baby and
cosmetic products too. Average per day divides by all days in the range, days the shop was closed included.

**OQ-42 — Label stock and printer**
Sizes offered are 50x25, 50x30 (default), 60x40, 70x40 mm and the 80 mm receipt roll. Which stock and
printer model will each counter use? Real printing has not been tried on a label printer.
Owner answer (2026-12-30), size: keep it as it is; there is no label printer yet.
Answered by the owner (2026-12-31): the printer and size must be changeable in Settings. Built, per counter PC (each has its own
printer): any installed printer, the sizes above or a custom width x height in mm (30-110 by 20-150); 50 x 30 mm if nothing is set.

**OQ-43 — Label wording (pharmacist to confirm)**
The default phrases are English. The syrup template adds "Shake well before use" and "Keep out of reach of
children"; the drops template adds "Discard 4 weeks after opening" and "Keep out of reach of children".
Are these right? Sinhala wording must be supplied by the pharmacy. The owner can translate the phrase
lists in Settings > Labels, but "Patient:", "Invoice", "for N days", the dose units and the side rule
(offered when the unit is drops) are fixed in English. Should those be translatable too?
Owner answer (2026-12-30), language: labels are in English. The wording is still for the pharmacist to confirm.

**OQ-44 — Shop details on labels**
Labels print the shop name and telephone from Settings > Receipt. The telephone is blank until the owner
enters it (the old system's invoice shows 037-2281340).
Answered by the owner (2026-12-31) with OQ-42. Assumed, as the answer did not mention it: labels keep the shop name and telephone
without the address.

**OQ-45 - answered (owner, 2026-12-30)** Only chosen staff (the owner, or "Chosen staff" ticked in Users) add products
and enter purchase costs, i.e. create and confirm goods received. They also adjust stock, see cost and sell wholesale.
The brief says two people; no limit is enforced, and any role may be chosen.

**OQ-46 - answered (owner, 2026-12-30)** Damaged, expired and recalled removals need no approval in the system: the
owner checks the goods by hand, then the person who handles goods received takes them off. Stock adjustment stays as
built: reasons counted, damaged, expired, recalled and other (note required); damaged, expired and recalled only take
stock off; units held by unpaid slips cannot be taken off; no value limit; an inactive item is made active first.

**OQ-47 - Item fields not yet used elsewhere**
Each item's "expiry notice days" and maximum stock are saved but not used: the expiry alerts use the shop setting
and bands. Should a per-item notice period override them? Selling below cost is not blocked. Should it be?

**OQ-48 — Backup times and how long to keep them (answered 2026-12-31)**
Owner: "run the previous day backup after 1 hour of starting system on each day". Built: a daily backup one hour after
the service starts, once per calendar day. How long to keep them was not answered (OQ-260); see also OQ-261.
The text below is the earlier position.
Hourly backups run between 07:00 and 22:00 (Settings > Backup); the real opening hours are not known.
The main PC keeps 14 days with a backup: every copy of the newest two days, the last one of older days.
Drive and second-PC folders are tidied the same way but no day is ever deleted there, so they grow by about
one file a day. Is that right?

**OQ-49 — Data key (answered 2026-12-30)**
Owner: "Let's make the backup be opened with the owner's PIN." Built: every backup carries the data key locked under
each active owner's PIN; the exported key file is optional. The owner was warned that a short PIN can be guessed by
anyone holding a backup file, and 6 digits were recommended (see `docs/runbooks/restore.md`).

**OQ-50 — Held sales (built 2026-12-30)**
A held sale keeps its stock for the same time as a printed slip (setting `slip_expiry_minutes`, default 30) and is then
dropped. Any counter may resume or discard any held sale. Resuming keeps the stock reserved and starts the time limit
again; saving the sale swaps the reservation in one step, and New sale/Esc discards it and frees the stock. Is the
restarted time limit right, and should a held sale be kept longer?

**OQ-51 — Quotations**
Valid 7 days by default (setting `quote_valid_days`). No discount is shown. Converting an old or expired quotation uses
today's prices and tells the seller what changed. Should a quoted price be honoured until the date printed?

**OQ-52 — Wholesale rules**
Discounts on a wholesale bill follow the retail rules (item limit, else the setting; above it needs the owner's PIN). Is
that right? The owner now also has the Sale screen, which the owner did not have before.

**OQ-53 — Alternatives**
"Same generic" means the generic name is the same text (spaces and capitals ignored), sorted by unit selling price. The
strength must therefore be part of the generic name, and pack sizes are not compared.

**OQ-54 — Favourite items**
One set of up to 12 buttons for all counters, chosen by the owner in Settings. Keys Alt+1 to Alt+9, then F10 to F12.
Is one set enough, or does each counter need its own?

## Supplier dues and returns

**OQ-06 - answered (owner, 2026-12-30)** Supplier dues and payments are in this release: cash, cheque or
transfer, optionally set against invoices. This replaces the "Release 2" assumption above.

**OQ-60 - Return window per supplier (B-25)** How long before or after expiry does each supplier accept returns?
Not enforced and not listed until known.

**OQ-61 - Value of a return** Credited at batch cost. Free (bonus) units are credited at the same cost although they
were not paid for, and a batch topped up later keeps its first cost and supplier. Is the supplier's own credit note
value needed instead?

**OQ-62 - Money not set against an invoice** For overdue figures it is taken off the oldest due invoice first. Right?

**OQ-63 - Cheques and mistakes** A cheque reduces the balance when recorded, even if post-dated. There is no way yet to
cancel a mistaken payment, a bounced cheque or a return. Who may do it?

**OQ-64 - Cash paid to a supplier from the drawer** A supplier payment does not change the shift's expected cash; the
cashier still records a paid-out. Should the two be linked?
Answered (owner, 2027-01-02): "some types of bills given by suppliers will be paid from cash on cashier". Built: goods
received can be marked "Pay at cashier"; Cashier menu > Supplier bills (F9) records the cash payment against that bill and
takes it off the shift's expected cash, so no paid-out is recorded for it. "Paid now" and payments on the Suppliers screen
still leave the drawer alone. See OQ-440 to OQ-444.

**OQ-65 - Opening balances** What is owed on the day of go-live is not imported. Goods received before invoice values
were recorded count at the value of their lines, with no due date.

**OQ-55 — When is a margin low?**
Profit rows with a margin under 10% are marked amber (losses red). The 10% is our assumption; what should it be?

**OQ-56 — Cost of a returned item that is not restocked**
The refund always comes off sales, but the cost comes back only when the item is put back into stock; a unit
refunded and thrown away is a loss. Is that right? The same applies to nothing else: cancelled bills are left out
of profit altogether, even when their items were not put back.

**OQ-57 — Cost accuracy**
Profit uses the cost stored on the batch. Receiving the same batch number and expiry again keeps the first cost,
free units are costed like paid ones, and a batch entered with cost 0 shows as pure profit. Is that acceptable?

**OQ-66 - Backup secret strength and data key rotation**
A 4-6 digit owner PIN can be guessed in seconds to minutes by anyone holding a backup file, and the data key never
changes, so a former owner with an old backup and their old PIN can open newer backups too. Is that acceptable, or
should there be a longer backup passphrase for owners and a way to change the data key (re-encrypting patient data)?
Owner answer (2026-12-30): the backup PIN is the same as the owner's 4-digit login PIN, kept at 4 digits; the owner
accepts the offline-guessing risk. Data key rotation is still open.

## Supplier invoices on goods received

**OQ-70 - Discounts and unit cost** We store the line amount after its discount and divide by the units paid for. A
discount on the whole invoice lowers what is owed but no unit cost. Bonus units get the same unit cost. Right? Should an
invoice discount, or bonus units, lower the unit cost?
Owner answer (2026-12-30), partly: some invoices give a discount on the whole invoice, others bonus units per line. Both
are recorded. Whether either lowers the unit cost is still open; the rule above stays.

**OQ-71 - Printed retail (answered, owner 2026-12-30: staff may set a price other than the printed retail; the warning stays)** Should an item always be sold at the price worked out from the printed retail, or may it
differ (it can be changed, with a warning)? Still open.
Owner answer (2026-12-30), how it is printed: some medicines carry the retail price per unit and some per pack. Each line
says which; the item remembers it. Per pack: retail / units in the pack, cut down to the cent. Per unit: as printed.

**OQ-72 - answered (owner, 2026-12-30)** A month-only expiry is the last day of that month. The owner wrote the example
as "27/6"; the screen takes month first (06/27 or 06/2027), not year first.

**OQ-73 - Invoice figures** We read "gross" as before any discount and "discount" as all discounts together. Does any
supplier print a total that is already after line discounts, or take returns off within the net (OQ-61, gap 14 of
docs/specs/supplier-invoices.md)?
Owner answer (2026-12-30), returns: they are recorded separately, not taken off on the goods received. VAT: see OQ-79.

**OQ-74 - Cheque payee** The preparer may edit suppliers, the payee included (changes are in the audit log). Should only
the owner change who cheques are made out to?

**OQ-76 - Rounding against the paper** Totals must match to the cent, with no tolerance and no override. We round each
line's discount half-up, so two lines of Rs 0.05 at 50% give a discount of Rs 0.06 where a paper that rounds once on
the total prints Rs 0.05, and the invoice cannot be saved. Is a tolerance of 1 cent per line wanted, or an override by
the owner (with a reason), or neither?

**OQ-75 - Still open from the invoices** Which of two numbers is the invoice number (Dinsu), which code is the batch
(Healthguard), and the handwritten numbers.
Owner answers (2026-12-30):
- GRN numbers start fresh; the paper series near 22,400 is not continued.
- Where no batch is printed, staff type it from the pack. It stays required.
- Bills under Rs 10,000 are marked "cash bills" by suppliers. They are sometimes paid on arrival and sometimes later, so
  "Paid now" is chosen by hand on each goods received, and "Cash bill" is only recorded. Nothing is decided from the amount.

**OQ-79 - VAT: inside the net or on top?** The owner wants VAT shown. We take net = gross - discount + VAT, so the paper
check stays exact where VAT has its own row. If a supplier's prices already include VAT, the VAT box cannot be used on
that invoice as it stands. Is that ever so?

**OQ-80 - VAT and cost** VAT is not added to the unit cost, so profit is worked out on the cost without it. Is the VAT
claimed back, or should it count as part of what each unit cost?

**OQ-81 - Who may record "Paid now"** Supplier payments are otherwise for the owner only. "Paid now" is allowed to whoever
confirms the goods received (owner or chosen staff), because goods are sometimes paid for on arrival. Should only the
owner record it? Like other supplier payments it does not change the drawer's expected cash (OQ-64), and there is no way
yet to undo one (OQ-63).

## Several roles for one person

**OQ-77 - answered (owner, 2026-12-30)** One person can hold several roles and sees the screens of all of them.
The owner is also the pharmacist; the owner role already covers that.

**OQ-78 - Separating duties** With several roles (as the owner already can) one person may make a slip and take the
payment for it, or make and dispense their own sale. Assumed: allowed, nothing blocks it. Should any combination be
refused?

## From the review of the old system's screens (docs/specs/old-system-review.md)

**OQ-82 - Sale keys** Move the Sale keys to the old ones (F3 hold, F4 close, F10 print)? Ours use F3, F4 and F10-F12
for search, alternatives and favourites. Assumed: keep ours, and print the key on each button.

**OQ-83 - answered (owner, 2026-12-30): Print prompt** Always print after a sale, with no "Print?" prompt. This is how it already works.

**OQ-84 - answered (owner, 2026-12-30): Card company** Yes: Visa, Mastercard, Amex and Other, a list the owner can change in
Settings. It is picked on every card payment and shows on the receipt, the shift close printout and the payment report.
Card payments saved before this show as "Not recorded". Card numbers are still never stored in full.

**OQ-85 - answered (owner, 2026-12-30): Pay later** Customer credit ("pay later") stays in Release 2. Nothing built.

**OQ-86 - answered (owner, 2026-12-31): Small coins** Do 50-cent and 25-cent coins need a line in Count cash? Owner: "no".
Built: Count cash has no 50-cent or 25-cent line.

**OQ-87 - answered (owner, 2026-12-30): Refund against the credit note** Yes. A credit note has an amount, what is already refunded and a balance.
Part refunds are allowed, never more than the balance. The cash is a paid-out of the shift of whoever gives it.

**OQ-88 - answered (owner, 2026-12-30): Bill cancel from the Cashier menu** The owner only. Cancel bill is on the Cashier menu, Bills and the
Daily summary; the 24-hour limit and the credit note are unchanged. Cashiers can look a bill up (Bill inquiry).

**OQ-89 - answered (owner, 2026-12-30)** Goods received warns when a supplier's credit limit is passed. The limit is
optional per supplier and only the owner edits it. Built as a warning, not a block: staff may still save. With "Paid now"
the goods add nothing to what is owed, so the warning shows only if the supplier is already over.

**OQ-90 - answered (owner, 2026-12-30)** Separate "Free" and "Damaged" stock figures. Damaged is built: a figure per
batch, never sold; returned to the supplier or written off. "Free" was built on 2026-12-31 (OQ-94).

**OQ-94 - answered (owner, 2026-12-31): Free stock** Owner: "Bonus ..some reps gives free also for our exp products". Free stock is
bonus units on an invoice and units a rep gives to replace expired products. Both are shown apart from paid units; see OQ-220
to OQ-222.

**OQ-95 - Mistakes and returns into damaged** There is no "move back from damaged"; a unit moved by mistake is written
off and added again with a count correction. A returned customer item put back into stock goes to sellable. Is either
a problem?

**OQ-91 - answered (owner, 2026-12-30): Claim Bill** It is used for printing insurance claim bills. Not built yet: see OQ-96.

**OQ-92 - Expiry colours** Which colours and how many days at the sale screen; per medicine or shop-wide; the same
days as the expiry bands? Assumed: the shop-wide expiry bands (Settings) and their colours.

**OQ-93 - answered (owner, 2026-12-31): Minus stock** Owner: "I think it is a issue in our old system". No "Minus Stock" list is
built. Slips (retail and wholesale), bills and stock count posting refuse to take stock below zero.

## From building the owner decisions of 2026-12-30

**OQ-96 - answered (owner, 2026-12-31): Insurance claim bills** Owner: "No only patient name docter name and patients age". The
claim asks for and prints those three, all required, all stored encrypted. Claims made earlier keep their insurer and member
number in the database; they are no longer shown or printed.

**OQ-97 - Credit note as payment** A credit note cannot be used as payment on a new bill: the program never had this.
Should it be possible, reducing the same balance that cash refunds reduce? Assumed: not yet. Do not also give cash for a
note that was exchanged for goods by hand.

**OQ-98 - Returns on a discounted bill** A return against a bill is credited at the line price before the bill discount,
so the cash given back can be more than the customer paid. Should the discount be taken off the credit? Unchanged for now.

**OQ-99 - Cash refunds on non-cash bills** ANSWERED (owner, 2026-12-31): no cash refund on a bill paid by card or pay later. Built: card and pay later money is never given back in cash (a part-cash bill gives back at most its cash part). Was: a cash refund is capped at the money the bill actually took: every payment
method except "credit" (pay later) counts, so a bill paid by transfer, LankaQR, wallet, cheque or voucher can get cash
back up to that amount. Should refunds instead go back the way the bill was paid (e.g. no cash for a voucher)?

## Releases 2 and 3 (docs/specs/release2-3.md, 2026-12-31)
Each line is how it will be built until the owner answers. New questions found while building use the ranges in the spec
(WP-A 131-139, WP-B 140-149, WP-C 150-159, WP-D 160-169, WP-E 170-179).

**OQ-100 - Customer fields** Assumed: name (required), phone, date of birth, address, all encrypted. NIC, e-mail, allergies
and doctor are not kept. Is anything else needed?

**OQ-101 - Consent and who sees what** Assumed: staff tick each consent (purchase history, refill reminders, promotions) after
asking; date and staff are saved; no signed form. A customer is put on a bill only with history consent. Assistant and preparer
can look up and add customers but not see history; cashier, pharmacist and owner see history. Withdrawing history consent stops
new links; past bills stay linked for the accounts. The owner can anonymise a customer whose credit balance is 0. Right?

**OQ-102 - Preferred customers** Assumed: "preferred" only shows the cashier a hint "usual discount 5%"; the cashier applies it by
hand (OQ-02: discounts stay manual). Tiers silver and gold are not offered. Right?

**OQ-103 - Earning loyalty points** Assumed: off until the owner sets "cents per point". Points are whole, rounded down, earned on
the part of a retail bill not paid by pay later; wholesale earns none; cancels and returns take them back. What rate is wanted?

**OQ-104 - Spending loyalty points** Assumed: points x "value per point" come off as a discount, never more than the bill, and count
towards the discount limit (owner PIN above it). No minimum and no expiry of points. Right?

**OQ-105 - Who may pay later** Assumed: only the owner turns on "Pay later allowed" for a customer (family members) and sets a limit
above 0. Going over the limit is refused; there is no override, the owner raises the limit. Right?

**OQ-106 - Pay later settlements and the drawer** Assumed: cash paid to settle an account at the Cashier counts in that shift's
expected cash; card, cheque and transfer do not. Overpaying the balance is refused. Right?

**OQ-107 - Cancels and returns on pay later bills** Assumed: cancelling takes the pay later part off the account. A credit note on
such a bill can be "applied to the account" instead of paid out in cash. Right?

**OQ-108 - Statements** Assumed: any period, opening balance, bills, payments, closing balance; 80 mm print and PDF/Excel. No due
date, interest or overdue reminders. Right?

**OQ-109 - Profit and loss** Assumed: the old layout down to gross profit (rules of reports.md "Profit"), then expenses = paid-outs
of type expense and petty, then net profit. Supplier payments, salaries and rent are not expenses unless paid out of the drawer
as expenses. Is that the statement the owner wants?

**OQ-110 - Bulk price update** Assumed: by +/- % or a margin over the latest cost, selling price (wholesale optional), optional round
up to Rs 1, 5 or 10, preview first, no undo (a second update reverses it). Owner and chosen staff. Right?

**OQ-111 - Price comparison** Assumed: compares the cost from each supplier over the last 12 months, not other shops' prices. Right?

**OQ-112 - Purchase suggestions** Assumed: sales over the last 30 days, 14 days of cover, at least the minimum level, at most the
maximum level, less stock and open orders, in whole order packs. Which numbers does the shop use?

**OQ-113 - Purchase orders** Assumed: one supplier per order, printed or PDF (not e-mailed), priced at the last cost, no effect on
stock or dues; a part-received order stays open until closed by hand. Right?

**OQ-114 - Cheque register** Assumed: owner only; statuses pending, deposited, cleared, bounced, cancelled. Changed by OQ-151: "bounced"
is now "Not paid", a preparer may set it too, and it puts the amount back onto the account.

**OQ-115 - Banking** Assumed: a list of the shop's bank accounts and deposits (cash or cheques) per account; a cash deposit from the
drawer is still a paid-out by the cashier. No bank statement reconciliation. Is more needed?

**OQ-116 - Exception report** Assumed contents: cancelled bills, discounts that needed the owner PIN, sales below cost, prices off
the printed retail, stock adjustments and write-offs, returns without a bill, cash refunds, reprints, denied actions, lock-outs,
shift cash differences. What else did the old report show?

**OQ-117 - Non-moving items on the dashboard** Assumed: active, in stock, nothing sold in 90 days (setting); top 10 by stock value
at cost. How many days? (Compare OQ-41 for the report.)

**OQ-118 - Stock count** Assumed: counts per batch, expected hidden while counting, uncounted batches left alone, batches held by
unpaid slips refused at posting, unknown batches noted but not posted. Only chosen staff post. Right?

**OQ-119 - Phone access** Phone pages use plain HTTP on the shop network (see OQ-22), so PINs cross Wi-Fi unencrypted; they are off
until the owner turns them on. Is there shop Wi-Fi, and is that acceptable? Camera scanning is not possible without HTTPS.

**OQ-120 - Messages** Which SMS or WhatsApp provider (bulk SMS from Dialog, Mobitel, Hutch, Notify.lk, WhatsApp Business), sender
name, who pays, and does the main PC have internet? Assumed: English only; nothing is sent until a provider is set.
**Partly answered (owner, 2027-01-01):** Bloomwire (SMS only; WhatsApp messages are marked failed). Built against the Unecast SMS
REST API; the owner enters the sender ID and API token in Settings. Sender ID registration is still pending. The format of a
successful send reply is not documented, so any 2xx without `"status":"error"` counts as sent. A request that times out may
already have been accepted: chosen to retry it (3 tries in all), so a message can arrive (and be charged) twice rather than
be lost. Offers use only the promotional sender ID, at bulk priority: with none set, offers are refused and any already queued
wait. An account refusal (401, 402, 403, 404) stops all sending until the SMS settings are saved or a test connection
succeeds. Messages queued before SMS was first switched on, or before a restore, are held until the owner chooses "Send them"
or "Don't send". A send cut off by a power cut or stop is marked failed, not resent.
Still open: message language (English or Sinhala, which costs more per message), which messages besides the daily closing
SMS, and whether a longer internet outage than the 15 minutes of retries should keep messages waiting instead of failing them.

**OQ-121 - What messages are sent** Assumed: the closing message to the owner's phone, plus messages the owner writes. Promotions
need promotion consent, refill reminders need refill consent. Are pay later balance reminders or automatic refill reminders wanted?
What should the closing message contain?

**OQ-122 - Attendance** Assumed: the first counter login of the day clocks in (phones do not); clock out is a button; open records
at midnight are flagged for the owner, who corrects with a reason. No breaks or rounding. Right?

**OQ-123 - Commission** Assumed: a rate per staff on their net sales (cashier who took payment, less returns, OQ-32), wholesale
included, report only (no payroll). What is the real rule?

**OQ-124 - Targets** Assumed: monthly amounts for the shop and per staff; today's target = monthly / days in the month. Do staff see
their own progress, or the owner only (assumed owner only)?

**OQ-125 - Card terminal** Which terminal and bank, how it connects (USB, serial, network) and does the bank give an ECR protocol or
SDK? Until then card payments are entered by hand as today.
**Partly answered (owner, 2027-01-01):** BOC terminal. Still open: the terminal model, how it connects and whether BOC offers an ECR link. Card payments stay entered by hand until then.

**OQ-126 - LankaQR** Which bank, static or dynamic QR, and is there an API or callback that confirms payment? Until then the cashier
types the reference as today.
**Partly answered (owner, 2027-01-01):** LankaQR through Sampath Bank. Still open: a fixed QR sticker or a QR per bill, and whether Sampath can confirm payment to the system. The cashier types the reference until then.

**OQ-127 - Insurance claim bill format** Assumed: A4, no diagnosis, one claim per bill, reprints marked COPY. The fields are
settled by OQ-96 (patient name, age, doctor; no insurer or member number).

**OQ-128 - Other integrations** Which, if any, are needed: accountant software export (B-48), NMRA or drug database, supplier price
lists, e-mailing orders, insurer portals, Google Drive (OQ-20), online orders? None is built.

**OQ-129 - Customer name on the receipt** Assumed: not printed unless the owner turns it on (privacy). Right?

**OQ-130 - Number of customers** How many customers are expected? Name search decrypts every record and is planned for up to
about 20,000.

**OQ-140 - Bonus units and purchase orders** Assumed: only the units charged for count towards an order; free (bonus) units
do not. Items delivered that were not on the order are received as usual and leave the order unchanged.

**OQ-141 - Reorder details** Assumed: units sold are those on bills not cancelled (later returns are not taken off); draft
orders count as "on order"; the order pack is the product's order pack size when above 1, else its units per pack; the
supplier suggested is the one of the latest goods received in the past 12 months.

**OQ-142 - "Margin % over cost"** Assumed: new price = latest cost plus that percentage of the cost (cost Rs 100 and 25 gives
Rs 125), not a margin on the selling price. Wholesale changes only when its own percentage is typed.

**OQ-143 - Prices on a purchase order** Assumed: the printed order shows our last cost, marked as an estimate. Should the
supplier see prices at all?

**OQ-144 - Marking an order sent** Assumed: printing or saving a PDF asks "mark as sent?"; goods can be received only against
a sent order. A sent order can be cancelled while nothing has been received.

**OQ-150 - Cheques taken on a bill** A bill payment records only the cheque number (reference): no bank and no cheque date, so the
register shows the date as "not given" and counts it as due now; neither can be added later. A bill that is cancelled keeps its
cheque in the register, marked "(cancelled)". Should the Cashier ask for bank and date?

**OQ-151 - Bounced cheques** Answered by the owner (2026-12-31): the owner or a preparer marks the cheque "Not paid", and the amount
goes back onto what the customer owes (or what we owe the supplier). Built as a reversal record with a reason; nothing is deleted.
Cheques marked bounced earlier are treated the same at the next start.

**OQ-232 - Not paid: cases left to the owner** Assumed: (a) a bill cheque on a bill with no customer changes no account and the
screen says to collect by hand; (b) if the bill was already cancelled, no account changes, although its credit note includes the
cheque amount; (c) the bill stays "paid" and its loyalty points stay; (d) a preparer sees the whole cheque list, amounts included.
Are these right?

**OQ-152 - Cheque mistakes** Assumed: cleared, bounced and cancelled are final, a cheque is cleared only after it is marked
deposited, and a deposit cannot be undone. Is an owner correction needed?

**OQ-153 - Exception report additions** Also listed: price changes and voided (cancelled or discarded) sales. "Below cost" is judged
after the line's share of the bill discount; "off printed retail" covers goods received lines, bulk price updates and product form edits (against the retail of
the last delivery before the change). Reprints are bill reprints and claim copies (see OQ-213). Right?

**OQ-145 - Delivery above the order** Assumed: more than ordered is accepted and added to stock; goods received shows
"More than ordered" as a note. Should it warn or be refused?

**OQ-170 - Clock in and out (WP-E)** Built as: every counter login clocks a person in when they have no open record that day, so
logging in again after clocking out starts a second record. The Clock out button closes only today's record; work that runs
past midnight stays open and the owner corrects it. Is there night work?

**OQ-171 - Target months (WP-E)** A target set for a month stays in force in later months until another one is set. Right?

**OQ-172 - Closing message (WP-E)** It goes by SMS to the owner's mobile when the last open shift closes, for the day that shift
was opened. A second close the same day updates a message still waiting. It holds sales, bills, amounts by payment method,
returns, cancelled bills and the drawer expected, counted and difference. Is that what is wanted?

**OQ-173 - Claim on a bill with returns (WP-E)** The claim shows the bill as sold and adds a line "Returned on this invoice" with
the returned value. Should such a claim instead be refused, or show the lines less the returns?

**OQ-174 - Mistyped claim** A claim cannot be edited or removed, and a bill has only one. Should the owner be able to correct the
patient's name, age or doctor?

**OQ-175 - Non-moving items** An item received only recently and never sold is listed too, as is everything just after the old
system's stock is imported. Should items first received within the period be left out?

**OQ-176 - Commission detail (WP-E)** The rate in force now is applied to whatever period is shown (no history of rates). When
returns are more than sales the commission shows as a minus figure. Right?

**OQ-177 - Claim printer** The claim is A4, so the program asks which printer each time (the receipt printer is 80 mm).
Which printer in the shop takes A4?

**OQ-160 - Stock count and sales during a count** Assumed: posting applies the difference between the figure counted and the
system quantity at the moment of entry, so units sold afterwards are not put back. A batch is refused (count it again) if it
was adjusted after it was counted, if a slip held units of it when it was counted or holds them now, or if it would go below
zero. Accepted batches are posted and the count stays open for the refused ones. Should one refusal stop the whole posting?
The system quantity is read when the figure is saved, so a figure is refused (count it again) if the batch was sold,
returned, received or adjusted after it was shown in the counting list. This cannot catch stock counted on paper before the
list was opened; review marks batches sold between the start of the count and the save as "Sold during count". Posting is
refused if any figure changed after the review. A count with something already posted closes as posted, never as cancelled.

**OQ-161 - What is counted** Assumed: sellable units only; units already set aside as damaged are not counted. Expired units
still on the shelf are counted. A rack count goes by the product's rack, a supplier count by the batch's supplier.

**OQ-162 - Who starts and cancels a count** Assumed: everyone who may count may start one; only the owner and chosen staff
post or cancel. Phones enter figures but do not post.

**OQ-163 - Sign-in limit** Assumed: 20 refused sign-ins from one PC or phone within 10 minutes block sign-in from it for the
rest of that time, on top of the 5-failure lock per user. It is forgotten when the service restarts. Are these numbers right?

**OQ-180 - Dispensing after a part return** A bill returned in full can no longer be dispensed. After a part return it still can,
and the dispense screen shows the original quantities. It also still counts as waiting to be dispensed on the dashboard after a
full return. Should the returned units be shown, and a fully returned bill leave the waiting list?

**OQ-181 - What a preparer who is not chosen sees of supplier returns** The statement now hides return values, the balance from
the first return onward and the unallocated figure. The amount owed to the supplier (accounts list and statement) still includes
returns at cost, so the value can be worked out by comparing it before and after a return. Should that be hidden too?

**OQ-190 - Return to a second supplier of a shared batch** One batch number and expiry from two suppliers is one stock
row. Assumed: the later supplier can be sent back no more than it delivered, at its latest price; the first supplier can
still be sent back any of the batch, at the first price. Right?

**OQ-191 - Pharmacist and shifts** Assumed: a pharmacist who may open a shift may also close their own. Paid in / out
stays with cashier and owner. Should a pharmacist handle a shift at all (the screens give them no Cashier tab)?

**OQ-192 - Limits and number typing** Assumed: a product price is at most Rs 10,000,000.00 a unit (as goods received), a
stock count cannot raise a batch above 10,000,000 units (as import), and commas are accepted only as thousands
("125,000"), not lakhs ("1,25,000").

**OQ-193 - Item codes that already differ only in letter case** New ones are refused; existing pairs are left as they are.
Should they be renamed?


## Customers and pay later (WP-A, OQ-131 to OQ-139)

**OQ-131 - Who sees money on a customer** Assumed: assistants and preparers see names and phones but no balance, limit or points;
assistants may add and edit customers, preparers only look them up.

**OQ-132 - Withdrawn history consent** Assumed: the history screen is refused and the customer can no longer be put on a bill; the
pay later statement stays (it is the shop's account).

**OQ-133 - Cancel or return after the account was settled** Assumed: the account never goes below zero. What was already paid stays
as value on the credit note; it can be applied to a later pay later debt but is not refunded in cash (OQ-99). Should the owner be
able to pay it out?

**OQ-134 - Pay later with change** Assumed: the pay later part can never exceed what is still due, so no change is given on credit.

**OQ-135 - Points and discounts** Assumed: points are the bill's one discount (not combined with a percent or rupee discount) and are
not used on wholesale bills. Returned points follow the value of the units returned.

**OQ-136 - Owner-only tier** Assumed: only the owner sets the tier (preferred), the pay later flag and limit, and deactivates.

**OQ-137 - Card settlements and the shift close** Card money taken against an account is recorded but is not in the shift close card
totals (those count bills only). Should it be listed there?

**OQ-138 - Terminal at settlement** Assumed: settlements by card are entered by hand; the terminal is used for bills only.

**OQ-139 - Consent date per choice** Assumed: the date of each consent choice and who last recorded one are kept (not a full history;
the audit log records each change).

**OQ-200 - Returns on a bill discounted by points** Assumed: the points used come back as points in proportion to the value
returned, and the money credited for those units is their share of what was paid (net / gross), never the full price. Ordinary
discounts are unchanged (OQ-98). Should the customer instead get the full price back and lose the points?

**OQ-210 - Returned units and "sold" (answered 2026-12-31)** Returned units do not count as sold: sold 10 and returned 3 is 7.
Purchase suggestions and non-moving items net off returns of sales made in the period; a return of an older sale changes
nothing.

**OQ-211 - Claim on a fully returned bill** Answered by the owner (2026-12-31): refused. The service answers 409 and the Claim bills
screen says so.

**OQ-212 - Bill that comes to Rs 0 (answered 2026-12-31)** Such bills do not happen in the shop; the service refuses to save
one ("This bill comes to Rs 0 and cannot be saved").

**OQ-213 - Other reprints (answered 2026-12-31, lead's decision)** Every reprint is listed with who, when and what: bill,
claim copy, dosage label, GRN number, quotation, supplier return note, purchase order and day summary. A label for a bill
line counts as printed again when that line's label was printed before; one from the product list when the same product's
was printed that day; a label typed without choosing a product is recorded but cannot be told to be a reprint. Reprints
made before this logging existed cannot be recovered.

**OQ-214 - Damaged stock shown twice** The exception report gives an amount when units are set aside as damaged and again
when they are written off. Should only one of the two carry the amount?

## Free stock (2026-12-31)

**OQ-220 - Which units of a batch are sold first** A batch can hold paid and free units. Assumed: the paid ones are sold (or
taken off) first, so the free figure of a batch is never more than what is left. Replaced expired batches are not changed
automatically: staff write them off or return them.

**OQ-221 - Cost of free units (answered 2026-12-31)** Free units cost nothing, in mixed batches too: profit, stock value,
damaged and written-off value and supplier credit count paid units only. Lines saved before keep the cost already shown, and
units set aside as damaged before this change are all taken as paid.

**OQ-250 - Which units a customer returns** A bill line may hold paid and free units that look the same. Assumed: the free
ones, sold last, come back first (no cost reversed for them). Right?

**OQ-222 - Free replacement details** Assumed: the supplier is required and the rep's name optional; the replaced batch is
optional, of the same item and expired; units already past their expiry are refused; no value is put on the expired goods and nothing changes in what the shop owes. A mistaken
entry is corrected in Stock adjustment.

**OQ-223 - Bonus units already in stock at the upgrade** Worked out by going back through each batch's receipts, sales, returns,
adjustments and supplier returns, paid units gone first. A batch whose records do not add up to its stock is given no free
units, so the figure may be low there but is never more than the records prove.

**OQ-240 - Saving on the bill (owner: "you saved")** Assumed: the saving is the bill discount (points spent included) plus,
line by line, the printed retail (MRP) of one unit less the selling price, times quantity, only where the price is below it.
The MRP is the one on the latest confirmed delivery of the same item, batch and expiry, per unit as the off printed retail
report works it out; a batch with no MRP recorded counts nothing, even if another batch of the item has one. Wholesale
invoices show the saving too, measured against the retail MRP. The line reads "You saved Rs X" and is left out when zero.
Confirm, especially for wholesale and points.

**OQ-241 - Cash refunds, what OQ-99 did not cover** (a) A bill paid partly by card or pay later and partly in cash: assumed the
cash part (and no more) can still be refunded in cash. (b) Transfer, LankaQR, wallet, cheque and voucher bills are unchanged
and can still be refunded in cash up to what they paid. Confirm both.

**OQ-242 - Returns with no bill refunded in cash** ANSWERED (owner, 2027-01-01): no. A credit note made without the original
bill is still issued but is never refunded in cash, by anyone, the owner included.

## Daily backup and Windows 7 (2026-12-31)

**OQ-260 - How many daily backups to keep** Not answered. Assumed: the last 30 days that have a backup on the main PC
(Settings > Backup, the owner may change it). A shop that still had the old default of 14 is moved to 30. The Drive and
second-PC folders still never lose a day. Is 30 right?

**OQ-261 - Other automatic backups** The daily backup was added; the earlier ones stay: 01:30 (or at the next start),
hourly in opening hours and at the last shift close. So a backup can still start as soon as the PC does. Should any of
these stop, leaving only the daily one?

**OQ-262 - A main PC that is never switched off** Assumed: the next day's backup then runs just after midnight.

**OQ-263 - Windows 7 and the programs around the system** Windows 7 gets no security updates. Which Windows does the
main PC run? Current Google Drive and rclone builds may not run on Windows 7 (not checked), so if the main PC is on 7,
which off-site copy should be used?

**OQ-340 - Two customers with one telephone number** Both are saved and both are found by the number (families share a
phone). Should the screen warn before saving a number that is already used?

**OQ-341 - Saving a supplier payment or cash movement twice** FIXED (QD-2 in docs/qa/defects.md). Was: Customer settlements and credit note refunds carry a
request id, so a repeat records nothing. Supplier payments and cash in/out do not: if the answer is lost, the screen
says to check before trying again. Should they carry a request id too?

## QA hunt 3, security (2027-01-01)

**OQ-320 - Other money entries sent twice** Supplier payments and cash in/out are covered by QD-2 (`request_id`, OQ-341).
Bank deposits, cheques, stock adjustments and a credit note with no bill still have none. Should they?

**OQ-321 - Sign-out at shift close** A sign-in lasts until 12 hours without use; closing a shift does not end it. Should it?

**OQ-324 - Locking an account after wrong PINs (answered by the owner, 2027-01-01)** Keep 5 wrong PINs, then a 15-minute lock. After the 3rd wrong PIN warn that 2 tries are left, after the 4th that 1 is left, and at the 5th say it is locked for 15 minutes. The same for a name that does not exist. A lock can be ended at the main PC (docs/runbooks/owner-locked-out.md).

## QA hunt 3, flows (2027-01-01)

**OQ-300 - Status of a bill returned in full** Not answered. Such a bill is left out of dispensing (OQ-180) but its
status still reads "paid" in Bills, the record pop-up and the dashboard's latest bills. Should it read differently?


**OQ-360 - One word and one kind of date box (UA-19)** Screens use Show, Refresh, Search, Load and Find for much the
same thing, and some dates are typed while others are picked. Which word and which kind of box should every screen use?
Assumed: left as they are.

**OQ-361 - Customer return for assistants** When "Assistants may make credit notes" is off, assistants still see the
Customer return screen and are refused when they use it. Hide it for them? Assumed: kept; the refusal is now in plain words.

**OQ-362 - The owner's side menu (UA-18)** 28 entries cannot all show at 768 high; the menu scrolls. May groups be
folded away, or is scrolling accepted? Assumed: scrolling.

**OQ-224 - Deleting a claim bill** Answered by the owner (2026-12-31): owner only, and really deleted. The claim and its encrypted
patient details are erased; the audit log keeps the claim id, bill id, who, when and the reason (the screen asks for no patient
details in it). The bill may then be claimed again under a new number; numbers are not reused. Older backups still hold the claim
until they are replaced.

**OQ-225 - Removing a supplier** Assumed: owner only; refused while the account is not at zero (either way) or a purchase order is
draft, sent or part received, or goods received wait to be confirmed (no screen can clear one left behind). Nothing is erased;
adding the same name again (owner) brings it back, blank boxes keeping what was there. Should stock still held
from a removed supplier stay returnable to them? Today they must be added again first.

**OQ-226 - Removing a bank account** Assumed: owner only, allowed even with deposits or with cheques not yet cleared, since all
history is kept and only new deposits are stopped.

**OQ-227 - Deleting prescriptions** Answered by the owner (2026-12-31): owner only. Built: the patient, doctor, notes and medicines
are erased; the bare row stays so that sales still open and show "Prescription deleted".

**OQ-228 - Reversing money entered by mistake** Answered by the owner (2026-12-31): owner only. Built as a reversal record; the
original is never erased. Assumed: a payment whose cheque is already banked, and a deposit with a cleared or "Not paid" cheque,
cannot be reversed; cash goes out of the drawer figure only if the shift that took it is still open. Cash drawer movements
(paid in, paid out, petty, expense) have no reversal yet, and a wrong "deposited" or "cleared" mark cannot be undone. Are those
needed?

**OQ-229 - Removing an attendance record** Answered by the owner (2026-12-31): owner only. Built, with the old times kept in the
audit log.

**OQ-230 - Label pages from a PDF printer** "Microsoft Print to PDF" ignores the label's paper size, so the saved page is Letter
with the label at true size in the top left corner. A real label printer uses the label size. Is a PDF page cut to the label
wanted? It would need the app to write the PDF itself.

**OQ-231 - Claim made before the goods came back** Assumed: one already printed can still be reprinted (marked COPY) after the
whole bill is returned; one never printed cannot be printed at all. Should the reprint be refused too?

**OQ-233 - Messages of a removed customer** Assumed: removing a customer empties the number and text of their messages, also of
messages typed by hand to the same number (even if a relative shares it), and cancels those not sent. The rows stay. Right?

## Performance QA round 3 (2027-01-01, docs/qa/performance.md)

**OQ-380 - Main PC memory and 32-bit** How much RAM does the main PC have, and is its Windows 32-bit? Each busy request
may use up to 32 MB of page cache. Assumed: at least 4 GB. (Backup memory no longer depends on this: it is streamed.)

**OQ-381 - How long sales history is kept** At 200 bills a day the database grows by about 120 MB a year, and reports
and backups grow with it. Is everything kept for ever, or may old years be archived?

**OQ-382 - Response time the shop expects** Only item search has a stated limit (200 ms, US-01). What is acceptable for
owner reports over a year and for the longest lists (expiry, reorder, cheques)?

## Customer SMS (owner asked 2027-01-01; not built)

**OQ-383 - Consent for offers** How does a customer agree to offers (spoken and ticked by staff, signed form, by SMS), and how do
they stop them (tell the counter, call the shop, reply to the SMS)? Bloomwire replies are not read by the system. Assumed until
answered: the consent tick on the customer is the only record; it is checked when a promotion is queued and again before it is sent.
Known limit (review, 2027-01-01): an offer refused by Bloomwire as a sender-ID problem (403) holds the whole queue, closing SMS
included, until the owner cancels that offer. No screen sends offers yet; fix before offers are built (hold only offers).

**OQ-384 - Reminder rules** What triggers a medicine buying reminder: a purchase, or a date the staff enter? How many days after
purchase? Set per medicine, per customer, or both, and who sets it? What if they have already bought again?

**OQ-385 - Medicine names in reminders** May a reminder name the medicine? An SMS can be read by others and can reveal an illness.
Assumed until answered: it does not.

## Remove and reverse buttons (owner asked 2027-01-01; assumptions of the developer)

**OQ-386 - Reversing a paid in / out** Assumed: owner only, and only an entry typed on the Paid in / out form of a shift still
open. Cash refunds, pay later money and reversed payments are undone at their own record. Both entries are kept, count in the
expected cash and are left out of the paid in / out, petty and expense figures. A closed shift is never changed: how should a
mistake found after closing be recorded?

**OQ-387 - Removing a quotation** Assumed: anyone who may make quotations may remove any of them, without a reason. It is marked,
never deleted (its printed number must not be given out again), and cannot be brought back.

**OQ-388 - Removing a product** Assumed: owner and chosen staff; refused while it has sellable or damaged stock, is on an open
purchase order or on goods received not yet confirmed. Added again with the same code AND name it comes back with its earlier
details; the same code under another name is refused. A customer return or bill cancel that puts units back into stock
also brings a product removed with the Remove button back (audited, and the screen says so). A product only unticked "Active" stays off; the screen says its units cannot be sold. The Active tick in the product form still switches a product off with
stock, as before: should it refuse too?

**OQ-389 - Removing a customer** Assumed: owner only; refused while anything is owed or a slip is waiting. Points are kept. Removal switches pay later off (limit kept), so neither way of bringing them back turns it on.
Adding the same name and telephone brings them back (owner only; other staff are told to ask): boxes left blank keep what was
stored, and pay later comes back switched OFF until the owner turns it on. Without a telephone a new record is made.

**OQ-390 - Removing a user** Assumed: owner only; not yourself, not with an open shift, never the last owner. The same username
and full name brings the person back with the new PIN and roles; the username under another name is refused.

**OQ-391 - Cancelling a slip at the cashier** Assumed: preparer, cashier and owner, as the service already allowed; a confirm,
no reason asked. Should only some of them do it?

**OQ-392 - Records with no remove button** Sales targets and commission (0 means none), insurers (no screen), the saved SMS
token (replaced, or sending turned off). Does the owner want a button for any of these?


**OQ-393 - Stock for a removed product** Assumed: goods received, free stock and any rise in a stock adjustment or count are
refused until the product is added again under the same code and name (a customer return or bill cancel still brings it back,
OQ-388). Should these bring it back by themselves instead?

**OQ-394 - The older "Active" tick** Unticking a customer or user does not check what Remove checks (money owed, slip
waiting, shift open). Should the tick refuse the same things?

**OQ-395 - Messages and cheques of a removed customer** A removed customer can still be queued for, and sent, a promotion or
reminder they agreed to; and one whose pay later was settled by a cheque not yet cleared can be removed. Should either be
stopped?

**OQ-401 - Repeat saves without a request id** Supplier returns, free stock, goods received and returns against a bill carry no
request id (beyond OQ-320): if the answer is lost and the person presses Save again, it can be recorded twice. Add one?

**OQ-403 - Cancelling a received cheque** "Cancel cheque" on a cheque we received leaves the pay later debt marked paid, and a
bill cheque still counts as money that can be refunded in cash. Is that intended, or should cancel act like "Not paid"?

**OQ-404 - Debt on a removed customer** Reversing a payment or marking a cheque "Not paid" can put debt back on a removed or
anonymised customer (suppliers are refused). Should it be refused for customers too?

**OQ-405 - Dispensing after expiry** A bill paid before its batch expired can still be dispensed after the expiry date. Block it?

**OQ-420 - Del on lines not yet saved** "Del never removes without a confirm" was applied to what is already saved (stock count figures and notes, favourite items).
Assumed: Del and Remove still take a line off at once where nothing is saved yet: sale cart, goods received lines, purchase order lines, customer return lines,
supplier return quantities and product barcodes in the open form (a question on each would slow the counter). Should these ask too, with No as the default?

## Supplier bills paid at the cashier (2027-01-02)

**OQ-440 - Part payment** Assumed: the cashier may pay part of a bill; the rest stays on the list. Should it be the whole
bill only?

**OQ-441 - Returns and money paid without naming the invoice** Assumed, so nothing is paid twice in cash: both lower what
the cashier is offered. A return comes off the bill its goods came on first (a bill wholly returned is not offered; VAT or
rounding above the return value stays due). Then each comes off the bills already received at that time, those marked
"Pay at cashier" before pay later ones, oldest first; what is left over comes off later bills. So money meant for an old
pay later bill lowers the marked bill instead, and the old one stays owed. The Suppliers screen is not changed. Right?

**OQ-442 - Reversing after the shift is closed** Assumed, as for paid in / out: a bill paid at the cashier can be reversed
only while that shift is open. After closing, a wrong entry cannot be undone. Should the owner be able to, leaving the
counted shift as it was?

**OQ-443 - Marking a bill** Assumed: "Pay at cashier" is ticked when the goods are received, by whoever may confirm them.
A bill saved as pay later cannot be marked afterwards, nor a marked one unmarked (the owner can still pay it on the
Suppliers screen). Is a way to change it needed?

**OQ-444 - Who pays, and what they see** Assumed: cashier or owner, each from their own open shift. The cashier sees the
amount due of marked bills (no item costs). The drawer is not checked for enough cash, and no receipt is printed for the
supplier. Is a printed voucher to be signed wanted?

**OQ-430 - Typing a quantity on a sale line - answered (owner, 2027-01-02: yes, as built)** Built (owner asked on 2027-01-02 to type the quantity of an added medicine): the number typed is how many
of the medicine are on the sale, over all its batch lines. More takes the earliest-expiry batch first; fewer comes off the last line first; 0 takes the
medicine off without asking (as OQ-420). After a scan the cursor stays in Search: Enter on the empty box opens the quantity of that line. Is that right?

**OQ-431 - Barcode scanned into the quantity entry - answered (owner, 2027-01-02: this is ok)** Built: 6 or more characters typed there are a scanned barcode and go to Search, so no quantity
above 99999 can be typed. Are any product barcodes in the shop shorter than 6 characters? Those would be read as a quantity (refused if not in stock).
