# Performance QA, round 3 (2027-01-01)

## Test data and method

Generated database, about 335 MB: 3 years, 219,000 bills (200 a day), 657,000 bill lines, 15,000 items, 40,000
batches, 3,000 customers, 4,400 returns, 11,000 GRNs, supplier and customer payments, shifts and audit rows. Temporary
folder, `MADARA_DATA` set. The real service exe was started and called over HTTP; screens were opened with the real
client views in a message loop. Figures are medians. The PC is a 12-core Windows 11 development PC shared with other QA
runs (same figure can vary 3 to 4 times), **not** the shop's Windows 8.1 or Windows 7 PCs: nothing here was measured
on them, and they will be slower.

## Defects fixed

| ID | Defect | Criterion | Before | After |
|----|--------|-----------|--------|-------|
| QP-1 | The service ran with SQLite's 2 MB page cache; the `cache_size` in `schema.sql` was never applied (the migration skips PRAGMAs). Reports re-read the same pages | reports.md AC 9 | see QP-2, QP-3 | 32 MB per connection |
| QP-2 | No covering index for per-item sales: Medicine sales, for today or for a year | reports.md AC 9 | 15.2 to 16.2 s | 1.3 s (today), 3.0 s (year) |
| QP-3 | No planner statistics: "sold in the last 90 days" read all bill lines (non-moving report and the dashboard card) | dashboard-and-lists.md AC 7 | report 16.0 s, dashboard 35.0 s | 0.12 s, 0.26 s |
| QP-4 | Released stock reservations are kept for ever and were read when stock was shown | release1.md search 200 ms | search 60 to 126 ms | 40 to 57 ms |
| QP-5 | Dashboard, daily summary and bills list worked out the local date of every bill ever made | dashboard-and-lists.md AC 7 | daily summary 748 ms; bills of one day 154 ms | 24 ms; 26 ms |
| QP-6 | Waiting slips (reloaded after every sale) and slip number lookup read every slip ever made | release1.md (no stated limit) | 86 ms; number lookup 216 ms in SQL | 23 ms; index used |
| QP-7 | Expiry screen added 8,122 rows one repaint at a time | no stated limit (OQ-382) | 8.5 to 11 s | 1.5 to 1.8 s (4 s first time) |
| QP-8 | With statistics, the pay later "no account" total chose the wider index (found and fixed in this round) | no stated limit | 338 ms in SQL | 109 ms in SQL |
| QP-9 | Medicine sales added up every bill line of the range one by one, and read every bill line ever for "last sold" | reports.md AC 9; `Medicine_report_is_under_1s` | year range, first request in the test: median 755 ms; warm 436 ms; 3.0 s on the large database | about 540 ms; warm 330 ms |
| QP-14 | Backup built and encrypted the whole compressed database in memory; restore did the same | 32-bit main PC (OQ-380) | peak working set 300 to 383 MB | 70 MB (the service uses 30 MB at rest); same time, about 21 s when quiet |

**Severity of QP-1 to QP-3.** The client gives up on a request after 10 s (`Api.Send`), so on this data the Dashboard,
Medicine sales and Non-moving screens showed "Cannot reach the service." Steps: load three years of sales, sign in as
owner, open the Dashboard.

Fixes: `Database/Upgrade18.cs` (3 indexes, also in `schema.sql`; statistics refreshed at every start), `Database/Db.cs` (cache size),
date bounds in `DashboardHandler`, `ReportHandler`, `BillHandler`; `SlipHandler.List`; `CustomerHandler.Search`;
`ExpiryView`, `MedicineReportHandler`, `Backup.cs`, `Security/Crypto.cs`. Tests: `PerformanceUpgradeTests.cs`,
`PerformanceOracleTests.cs`, `MedicineReportEqualityTests.cs`, `BackupStreamingTests.cs`, `UiTests.Performance.cs`. `LatestSchema` is 18.

**Schema version.** Upgrade18 sets `user_version` 18. Another developer's Upgrade17 must be called **before** it in
`Db.Migrate`; if Upgrade17 only runs when the version is below 17, a database that already reached 18 would skip it.

## Open findings (not changed)

| ID | Finding | Why open |
|----|---------|----------|
| QP-11 | Reorder screen 5 to 6 s (8,862 rows) | reorder (do not edit) |
| QP-12 | Cheques screen 1.5 s; 7,334 rows and 1.3 MB sent with no paging | cheques (do not edit) |
| QP-13 | Sales report over a year 2.9 s on the large database (4.1 s before) | profit figures |
| QP-15 | Customer and account lists run several queries per row shown (about 200 rows): 140 to 300 ms here. Expiry and exception reports are not paged (360 to 830 KB) | within the stated limits |
| QP-10 | `Medicine_report_is_under_1s` still times the first request after start (JIT included) and failed at 1.4 to 2.7 s while other QA runs loaded the PC. The sales report test does the same. Limits not changed | first-request cost is not in the query |

## Measurements with no defect

| What | Result |
|------|--------|
| Service start | 0.6 to 2.5 s. First start after the upgrade (builds the indexes): 4.0 s, once 8.3 s on a busy PC |
| Sign-in | 0.46 s (PIN hashing) |
| Item search, 15,000 items | 40 to 57 ms |
| Customer name search, 3,000 encrypted names | 140 to 210 ms (release2-3.md asks under 300 ms at 5,000; 5,000 not measured) |
| Slip save / bill save (3 runs of 100 sales) | 51 / 55 ms, no slower than before (68 / 71 ms) |
| 1,000 sales, service | memory 31 to 36 MB, handles 377 to 374, 34 ms CPU a sale, no leak |
| All screens opened 12 times, client | GDI 502, USER about 1,162, memory 124 MB, all flat after the first round |
| Stock count batches | 146 ms (764 ms before) |
| Other screens after the fix | under 1 s, except Accounts (0.7 to 2.3 s), Medicine sales (1.6 to 2.8 s) and those above |

Not measured: the client's memory over 1,000 sales typed at the Sale and Cashier screens (only the service's over
1,000 sales and the client's over repeated screen opening), printing, and anything on Windows 8.1 or 7.

## Notes on QP-9 and QP-14

- QP-9: only bills without a discount are added up in SQL, because their net is the line total; discounted bills are
  still read line by line. The large generated database has a discount on every bill, so the gain there is from "last
  sold" only. Figures were compared with the previous build (36 requests identical) and with a line-by-line
  calculation (`MedicineReportEqualityTests`).
- QP-14: the file format and encryption are unchanged. Tests check that the earlier whole-file decryption reads a new
  backup, that MBAK1 and MBAK2 files written the old way restore, and that backup and restore of a 150 MB
  incompressible database raise private memory by less than 60 MB.
