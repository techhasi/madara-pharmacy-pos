# Delete audit (every record a user can create in the client)

Money, stock and audit history is never hard deleted. Claim bills are erased by the owner's decision; the audit row stays.

| Record | What exists | Added | OQ |
|---|---|---|---|
| Claim bill | nothing | Delete (erased), owner, reason, audited | OQ-224, answered |
| Supplier | edit only | Remove (deactivate), owner, audited | OQ-225 |
| Bank account | add only | Remove (deactivate), owner, audited | OQ-226 |
| Customer | deactivate, remove personal data (owner) | none | |
| Staff user | deactivate (owner) | none | |
| Item | "Active" tick in the product form; barcodes removable | none | |
| Insurer | `active` flag (API only; no screen or claim uses it) | none | |
| Card company, label phrases | edit the list in Settings | none | |
| Favourite keys | replaced in Settings | none | |
| Sales target, commission rate | set to 0 | none | |
| Message | cancel while queued or failed | none | |
| Held slip, slip | discard, cancel | none | |
| Purchase order | cancel, close | none | |
| Stock count | cancel | none | |
| Cheque | cancel while pending | none | |
| Bill | cancel (owner, reason) | none | |
| Quotation | expires; holds no stock or money | none | |
| GRN | confirmed stays; corrected by supplier return or stock adjustment. An unconfirmed one is on no screen and holds no stock | none | |
| Credit note, supplier return, free receipt, stock adjustment, price change | history; corrected by a new entry | none | |
| Shift | closed, never removed | none | |
| Supplier or customer payment, bank deposit, cheque | cheque cancel while pending | Reverse, owner, reason; original kept | OQ-228, answered |
| Cash drawer movement | no reversal | none | OQ-228 |
| Prescription | nothing | Delete, owner, reason; personal details erased | OQ-227, answered |
| Attendance | owner corrects times | Remove, owner, reason | OQ-229, answered |
