# Supplier dues, payments, returns and receiving in packs

Owner decision, 2026-12-30: supplier dues and payments are in (OQ-06). Covers B-04, B-24, B-47.

## Roles
Owner and preparer: supplier list, add/edit supplier, statement, returns. Goods received: owner and chosen staff, who may
also list and add suppliers. Payments: owner only.

## Receiving in packs (B-04)
- A goods received line may be entered in packs: units = packs x the item's pack size; free packs become free units.
- Unit cost = pack cost / pack size, **rounded half-up to the cent** (1000 / 3 = 333, 1001 / 2 = 501).
- The supplier is owed packs x pack cost exactly. The remainder (pack value less units x unit cost, possibly negative)
  is returned as `rounding_cents`, shown on saving, and can be worked out again from `grn_lines.packs` and `pack_cost_cents`.

## Dues
- Invoice value: entered from the supplier's invoice; blank = the sum of the lines (free units cost nothing).
- Due date: entered; blank = invoice date + the supplier's credit days; 0 credit days = no due date (never overdue).
- Outstanding = confirmed invoice values - return credits - payments. A negative figure is credit with the supplier.
- A payment may be set against invoices, never for more than is open on each. For "overdue" and "due in 7 days",
  payments and credits not set against an invoice are taken off the oldest due first.

## Returns (B-24)
- Units of batches received from that supplier, never more than remaining less reserved; one reason per note
  (expired, damaged, recalled, wrong item, other). Stock leaves and the balance is credited at batch cost, at once.
- A return note (logo, shop details) prints, and can be reprinted from the statement.
- No return window is enforced (B-25 open).
