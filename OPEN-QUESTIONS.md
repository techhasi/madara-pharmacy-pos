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

**OQ-03 — VAT applicability**
Sri Lanka VAT Act (as of 2024, rate 18%): pharmaceutical products and drugs with therapeutic/prophylactic effect **purchased on a physician's prescription** are VAT-exempt.
OTC items (vitamins, cosmetics, medical devices sold without prescription) may be VAT-taxable at 18%.
The existing receipts show no VAT line, which is consistent with prescription drugs being the dominant product.
Assumption: Most sales are VAT-exempt prescription drugs. A small fraction of OTC/non-medicine items may carry VAT.
*Action: confirm with the owner whether any items are VAT-applicable; check if the business is below the VAT-registration threshold or whether it currently charges VAT on OTC.*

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

**OQ-10 — LankaQR / wallet payments**
*Assumed: cashier manually enters reference number; no API integration in Release 1.*

**OQ-11 — Wholesale price level**
Seen in old system; conditions and authorized users unknown.
*Assumed: separate price column per item, applied when cashier selects "Wholesale" bill type.*

**OQ-12 — Expiry buffer for printing own barcodes**
*Assumed: items with expiry < 30 days are highlighted in orange, < 7 days in red; blocked from sale if expired.*

**OQ-13 — Minimum Windows version on counter PCs**
Confirmed Windows 8.1 (Pro, possibly not activated on one screen). 32-bit or 64-bit unknown for each PC.
*Action: check each PC before building the installer.*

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

**OQ-22 — Plain HTTP on the shop LAN**
PINs, session tokens and prescription details cross the LAN unencrypted. Acceptable on a wired,
private network, or should HTTPS with a local certificate be set up?

**OQ-23 — Cancelled bill and the cash drawer**
Cancelling gives the customer a credit note; the shift still expects the cash. A cash refund is
recorded by the cashier as `paid_out`. Both paid and dispensed bills can be cancelled within 24 h.

**OQ-24 — Selling without an open shift (answered 2026-12-30)**
A bill cannot be saved without an open shift. The Cashier menu warns and offers a **Start shift** button.

**OQ-25 — Wholesale bills**
Not built: only retail bills are accepted, although OQ-11 assumed a wholesale option.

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

**OQ-34 — Figures the reports do not show**
Gross profit is not shown: the cost of a batch can change when it is received again, and cost may be
missing. Top items are valued before the bill discount, which is not split over lines. Is profit needed?

**OQ-36 — Prescriptions (decided 2026-12-30)**
The owner said the system must not request prescriptions; the pharmacist handles them. The Schedule III rule and
its setting are removed. The Prescriptions screen stays as an optional record for pharmacist and owner. Should it
be removed altogether? (Replaces the assumption in OQ-07.)

**OQ-37 — Order numbers (no-shift case decided 2026-12-30)**
No bill can be saved without an open shift; the Cashier screen offers "Start shift". Still to confirm: the number
runs per cashier shift, so two cashiers each have their own "Order no 1", and a cancelled bill keeps its number.

**OQ-38 — Invoice number**
The invoice number is the existing bill number (BL000001), not the "INV" style of the old system's receipt.
The Cashier box labelled "Bill no" takes a slip number; should it be called "Slip no"?

**OQ-39 — What "net" means per medicine**
Medicine sales are valued like Top items: line totals, with cancelled bills left out. Bill discounts are not
split over the lines, so the medicines add up to more than net sales when discounts were given. Returns are
shown as units only and are not taken off. Should discounts and returns be deducted per medicine?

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

**OQ-43 — Label wording (pharmacist to confirm)**
The default phrases are English. The syrup template adds "Shake well before use" and "Keep out of reach of
children"; the drops template adds "Discard 4 weeks after opening" and "Keep out of reach of children".
Are these right? Sinhala wording must be supplied by the pharmacy. The owner can translate the phrase
lists in Settings > Labels, but "Patient:", "Invoice", "for N days", the dose units and the side rule
(offered when the unit is drops) are fixed in English. Should those be translatable too?

**OQ-44 — Shop details on labels**
Labels print the shop name and telephone from Settings > Receipt. The telephone is blank until the owner
enters it (the old system's invoice shows 037-2281340).

**OQ-45 - Chosen staff (built 2026-12-30)**
The owner ticks "Edits products, adjusts stock, sees cost" in Users. The brief says two people; no limit is enforced,
and any role may be chosen. Cost is now hidden from cashiers who are not chosen (and from unchosen preparers and
pharmacists, as before). Preparers may still add items and receive goods, so they type costs from supplier invoices.
Should adding items and receiving goods also be limited to chosen staff?

**OQ-46 - Stock adjustment rules (to confirm)**
Reasons are counted, damaged, expired, recalled and other (note required). Damaged, expired and recalled can only
take stock off. Units held by unpaid slips cannot be taken off. There is no approval step and no value limit.
Items that are inactive must be made active again before their stock can be adjusted.

**OQ-47 - Item fields not yet used elsewhere**
Each item's "expiry notice days" and maximum stock are saved but not used: the expiry alerts use the shop setting
and bands. Should a per-item notice period override them? Selling below cost is not blocked. Should it be?

**OQ-48 — Backup times and how long to keep them**
Hourly backups run between 07:00 and 22:00 (Settings > Backup); the real opening hours are not known.
The main PC keeps 14 days with a backup: every copy of the newest two days, the last one of older days.
Drive and second-PC folders are tidied the same way but no day is ever deleted there, so they grow by about
one file a day. Is that right?

**OQ-49 — Data key**
Backups are now wholly encrypted: without the data key (on the main PC, or its exported copy and passphrase)
none of them can be opened. Who keeps the export and the passphrase, and where?
