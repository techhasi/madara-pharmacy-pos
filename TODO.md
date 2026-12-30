# To do

Tick items as they are finished. Last updated 2026-12-30.

## Done
- [x] Sales and stock reports with filters and charts
- [x] Daily and monthly medicine sales report
- [x] Excel and PDF export
- [x] Dosage labels for syrups and eye/ear drops
- [x] Pharmacy logo in the app and on printouts
- [x] Invoice and order numbers; bills need an open shift
- [x] Encrypted backups (nightly, hourly, last shift close, Drive and second-PC folders) and restore command
- [x] Update script with rollback (not yet run on a PC)
- [x] Restore and update runbooks, staff guide

## 1. Waiting on the owner
- [ ] Give GitHub write access (or sign in as the repo owner) so `feature/prototype` can be pushed
- [ ] Make the repository private: `Information/` holds invoice photos and videos
- [ ] Say which old-system features are needed before switching (section 3)
- [ ] Provide a Glenzsoft data backup, or an export of items and stock
- [ ] Answer the other questions in `OPEN-QUESTIONS.md`
- [ ] Staff try the Sale and Cashier menu screens and say what is slow or confusing

## 2. Test before go-live
- [ ] Windows 8.1 shop PC (check 32-bit or 64-bit first)
- [ ] Receipt printer, slip barcode and scanner
- [ ] Install as a Windows service; restart the PC
- [ ] Two counters on the shop network
- [ ] Backup and restore on a real PC, including the Google Drive copy and the second PC
- [ ] Export the data key and store it away from the main PC (`docs/runbooks/restore.md`)
- [ ] `infra/installer/update.ps1` and its rollback on a spare PC
- [ ] Screen scaling above 100%
- [ ] Import real items and count opening stock with batch and expiry

## 3. In the old system, not in the new one
Likely needed early:
- [ ] Edit a product: name, price, barcodes, rack, minimum level
- [ ] Stock adjustment (counted quantity, damaged, reason)
- [ ] Pause and resume a sale
- [ ] Supplier payments and purchase returns

Later or if wanted:
- [ ] Purchase orders
- [ ] Customers, credit accounts and loyalty (release 2)
- [ ] Claim bill
- [ ] Cheques and banking
- [ ] Profit and loss (release 2) and the other old reports
- [ ] Bulk price update (release 2)
- [ ] Wholesale bills and the automatic discount over Rs 7,000
- [ ] SMS (release 3)

## 4. Packaging
- [ ] MSI installer (OQ-29)
