# Supplier invoices: what they print and what goods received still lacks

Analysis of `Information/Supplier invoices.pdf` (11 scanned invoices, December 2026). Gaps 1-7, 10, 11, 13, 15 and 17
are built (section 5); the sections before it describe goods received as it was.
Compared with goods received as of the supplier dues work (`docs/specs/suppliers.md`).

## 1. Formats seen

"Code" is the supplier's own product code. All show invoice number, date, price, quantity and line value.

| Page | Supplier (principal) | Code | Batch | Expiry | Free | Discount | Printed retail | Terms / payee | Footer |
|---|---|---|---|---|---|---|---|---|---|
| 1 | Dinsu Lanka Distributors | yes | no | no | Free column | line %, footer | Retail | "cash" by hand; cheque payee printed | gross, discount, net |
| 2 | Darshana Distributor (Ceyoka) | yes | no | no | Bonus column | header | none | none | gross, header discount, value |
| 3 | National Pharmaceuticals (Hemas) | no | yes | mm/dd/yyyy | FOC, packs/units | line %, footer | R/Price | 30 days (stamp) | total, discount, net |
| 4 | New Pharmacy & Co-SSF (Hemas) | no | yes, several per line | mm/dd/yyyy | FOC, packs/units | line %, footer | R/Price | 30 days (stamp) | total, discount, net |
| 5 | Central Pharmacy (Hemas) | no | yes | mm/dd/yyyy | FOC, packs/units | line %, footer | R/Price | "cash" by hand | total, discount, net |
| 6 | A L Distributors | no | yes | yyyy-mm-dd | column | line %, assorted %, overall % | MRP | bank account stamp | total, discounts, return value, net, outstanding |
| 7 | JB Pharmaceuticals (Emerchemie NB) | no | yes | yyyy-mm-dd | FOC | line %, assorted %, overall % | MRP | none printed | as page 6, plus open invoices and return credit notes |
| 8 | Wayamba Distributors (CIC) | no | yes | dd/mm/yy | FOC, on its own zero-value line | line, footer | Retail | maximum 30 days | subtotal, discount, total, ageing of dues |
| 9 | The New Pharmacy Holdings | yes | no | month only (Jul-28) | none | line %, footer % | Retail | cheque payee, crossed A/C payee | grand total, discount, net, outstanding |
| 10 | Healthguard Pharmacy | no | inside description | inside description | Bonus | line %, total | Retail | 30 days; cheque payee | gross, discount, VAT, net |
| 11 | Asiri Pharmacy (A. Baur) | no | yes | yyyy-mm-dd | marked "free items" | line %, line and overall totals | Retailer price | 14 days | gross, discounts, sub total, net |

Other things on the paper:
- Quantity and price are **per supplier pack** (for example 3 x 10s, 100 ml, 1 vial). FOC "P/U" allows loose units.
- Staff write beside many lines what appears to be our item code and a per-unit selling price (for example
  `1802-73.47` against 30 tablets with retail 2,204.10). The price is retail / units, **cut off, not rounded up**
  (1,643.00 / 30 is written 54.76). Darshana lines carry the number only.
- One line was struck through and the net corrected by hand by exactly that line's value (page 4).
- A supplier return form is clipped to page 6 and its value is taken off the amount paid by hand.
- Staff write our GRN number on every invoice (22230 to 22390) and tick the lines.
- Unexplained handwriting: `01/20`, `01/06`, `A8397`, `15422`, `12119`.
- Return terms: Healthguard allows return of goods supplied with under 6 months' life before expiry, and VAT-liable
  goods within 5 months of the invoice. The New Pharmacy marks non-returnable items "NR".
- Wayamba prints line totals without cents while its subtotal keeps them.

## 2. What we have

Supplier, invoice number and date, invoice value, due date (or supplier credit days). Per line: item by our code or
barcode, batch (required), expiry yyyy-mm-dd (required), ordered, received, free, units or packs with pack cost,
selling and wholesale price per unit. Packs use the item's pack size; unit cost is rounded half-up.

## 3. Gaps

**Clear** = the invoices settle what is needed. **Owner** = a decision is needed first.

| # | Gap | Kind |
|---|---|---|
| 1 | No running lines total against the paper's net; a wrong invoice value saves silently. Show gross, discounts, net and warn before confirming. | Clear |
| 2 | No line discount %. Cost and the lines total come out too high when it is not zero. | Clear |
| 3 | No invoice-level discount (overall, assorted, header). | Field: clear. Whether it lowers each unit cost: owner |
| 4 | Printed retail price is not captured. Enter it per pack, offer selling price = retail / units cut to the cent, warn when selling is above it. | Capture: clear. Always sell at that figure: owner |
| 5 | Pack size comes only from the item. Show and allow changing units per pack on the line. | Clear |
| 6 | No supplier product code or name remembered against our item. Learn it on first entry (pages 1, 2, 9 print codes; others need the description). | Clear |
| 7 | Expiry must be typed yyyy-mm-dd. Accept dd/mm/yyyy and mm/yy. The invoices print other orders, so show the month in words to catch swaps. | Clear |
| 8 | Month-only expiry: last day of that month? | Owner |
| 9 | Dinsu, Darshana print no batch or expiry, The New Pharmacy no batch. Read from the box, or allow "no batch"? | Owner |
| 10 | One priced line with several batches needs one entry per batch, repeating price; free goods on a separate line also need their own entry (works today with received 0). Offer "add another batch". | Clear |
| 11 | Loose free or paid units beside packs (P/U) cannot be entered in packs mode, although the service accepts loose free units. | Clear |
| 12 | Credit terms: covered by credit days and due date. "Cash" invoices still show as owed until a payment is recorded; offer "paid now" (the owner only records payments, a preparer enters goods). | Owner |
| 13 | Cheque payee not stored. Keep it per supplier and show it when paying. | Clear |
| 14 | A return taken off an invoice: enter the invoice value **before** that deduction and record the return separately, or it is counted twice. No place for the supplier's credit note number or value (OQ-61). | Owner |
| 15 | GRN number is only in the status line. Show it large on saving, to write on the invoice; optionally print a slip. | Clear |
| 16 | GRN numbers would restart at 1; the paper series is near 22,400. | Owner |
| 17 | No warning when the same supplier and invoice number are entered twice. | Clear |
| 18 | VAT: no invoice seen charges it; Healthguard has a VAT row. Is VAT ever charged, and is it part of cost? | Owner |
| 19 | Two numbers on Dinsu invoices (printed form number and "Invoice #"); which one is the invoice number? | Owner |
| 20 | Healthguard shows two codes beside the expiry; which is the batch? | Owner |
| 21 | Short delivery: enter what arrived and the corrected value. Works today. | None |
| 22 | Supplier return windows differ (see section 1) and could answer OQ-60 per supplier. | Owner |
| 23 | What the handwritten `01/20`-style and other numbers are (cheque date? our reference?). | Owner |

## 4. Suggested order

1. Items 1, 2, 3, 5 (entries that are right and match the paper).
2. Items 4, 6, 7, 10, 11 (speed).
3. Items 13, 15, 17.
4. The rest after the owner answers.

## 5. Built (2026-12-30) and its rules

- Owner and chosen staff only add products and create or confirm goods received.
- The screen needs the invoice's gross, discount (blank = 0) and net, and will not save unless all equal the lines to the
  cent. There is no override: correct the lines (OQ-76). Gross is before any discount; discount is line discounts plus
  "discount not on lines"; net is what is owed.
- Line discount % is taken off the line amount, rounded half-up to the cent. Unit cost = discounted line amount / units
  paid for, half-up. Free units do not divide it. The discount on no line does not change unit costs (OQ-70).
- Batches of one priced line are rounded once, together, and share one unit cost.
- Packs: units per pack is editable per line; loose paid units are charged pro rata of the pack price, half-up.
- Selling price offered = printed retail per pack / units per pack, cut down to the cent; editable (OQ-71).
- Expiry: MM/YY, MM/YYYY, dd/mm/yyyy (or yyyy-mm-dd); a month alone is its last day (OQ-72). Batch stays required.
- Printed retail is per pack or per unit, chosen on the line and remembered per item (OQ-71).
- Free goods are "Bonus units": stock at no charge.
- VAT on the invoice is added: net = gross - discount + VAT; it is not part of unit cost (OQ-79, OQ-80).
- "Paid now" (cash or cheque) records a payment of the net with the confirm, by whoever confirms (OQ-81). "Cash bill" is a
  mark only; nothing is decided from the amount.
- The supplier's code and name are learnt per supplier on confirming. Our own code or barcode is matched first.
- Cheque payee per supplier; GRN number shown large and printable; a repeated invoice number asks before saving.
