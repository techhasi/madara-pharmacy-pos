# Delete audit (every record a user can create in the client)

Money, stock and audit history is never hard deleted. Claim bills are erased by the owner's decision; the audit row stays.

| Record | What exists | Added | OQ |
|---|---|---|---|
| Claim bill | nothing | Delete (erased), owner, reason, audited | OQ-224, answered |
| Supplier | edit only | Remove (deactivate), owner, audited | OQ-225 |
| Bank account | add only | Remove (deactivate), owner, audited | OQ-226 |
| Customer | deactivate by a tick, remove personal data (owner) | Remove customer (deactivate), owner, nothing owed, audited; added again comes back | OQ-389 |
| Staff user | deactivate by a tick (owner) | Remove user (deactivate), Del, owner, audited; added again comes back | OQ-390 |
| Item | "Active" tick in the product form; barcodes removable | Remove (deactivate), Del, owner and chosen staff, no stock or open order, audited; added again comes back | OQ-388 |
| Insurer | `active` flag (API only; no screen or claim uses it) | none | |
| Card company, label phrases | edit the list in Settings | Remove line button | |
| Favourite keys | Remove in Settings | Del key | |
| Sales target, commission rate | set to 0 | none | |
| Message | cancel while queued or failed | none | |
| Held slip | discard | none | |
| Slip waiting to be paid | service only, no button | Cancel slip on the cashier screen, Del (preparer, cashier, owner) | OQ-391 |
| Purchase order | cancel, close | none | |
| Stock count | cancel | none | |
| Cheque | cancel while pending | none | |
| Bill | cancel (owner, reason) | none | |
| Quotation | expires; holds no stock or money | Remove on the quote list (whoever may make one); marked, not deleted; audited | OQ-387 |
| GRN | confirmed stays; corrected by supplier return or stock adjustment. An unconfirmed one is on no screen and holds no stock | none | |
| Credit note, supplier return, free receipt, stock adjustment, price change | history; corrected by a new entry | none | |
| Shift | closed, never removed | none | |
| Supplier or customer payment, bank deposit, cheque | cheque cancel while pending | Reverse, owner, reason; original kept | OQ-228, answered |
| Cash drawer movement | no reversal | Reverse paid in / out (Shift actions), owner, reason, open shift only; both entries kept | OQ-386 |
| Prescription | nothing | Delete, owner, reason; personal details erased | OQ-227, answered |
| Attendance | owner corrects times | Remove, owner, reason | OQ-229, answered |

## Lines typed in before saving (no reason, no owner rule)

| List | Remove |
|---|---|
| Sale cart, purchase order lines | already had Remove and Del |
| Goods received lines | Remove line; Del added |
| Goods received line pop-up, extra batches | Remove last batch (added) |
| Customer return lines | Remove line, Del (added) |
| Supplier return quantities | Remove from return, Del (added) |
| Stock count figures and "not in the system" notes | Remove figure, Del (added) |
| Product barcodes, favourite items | Remove; Del added |
| Card companies, label phrases | Remove line (added) |
| Label printing | there is no label queue: one label is filled in and printed |

Not given a button (OQ-392): sales target and commission rate (set 0), insurers (no screen), saved SMS token (paste a new one or
untick sending), posted documents and history.
