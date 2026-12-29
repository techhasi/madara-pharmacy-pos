# Opening-data import

```
MadaraService.exe --import --suppliers suppliers.csv --items items.csv --batches batches.csv
```

- Run on the main PC, from an administrator prompt, before go-live.
- Any of the three files may be left out. All files given are loaded in one transaction:
  one bad row anywhere and nothing is saved.
- `migration_report.json` lists what was inserted and every error with its file and line number.
- Files are CSV, UTF-8, with a header row. Amounts are rupees with at most 2 decimals (`1250.50`).
  Flags are `1`/`0` (or `yes`/`no`).

| File | Required columns | Optional columns |
|---|---|---|
| suppliers | `name` | `phone`, `address` |
| items | `code`, `name`, `selling_price` | `generic_name`, `manufacturer`, `rack_location`, `unit_name`, `pack_size`, `min_stock`, `is_schedule3`, `is_non_returnable`, `wholesale_price`, `cost_price`, `allowed_discount_pct` (percent), `barcode` |
| batches | `item_code`, `batch_no`, `expiry_date` (yyyy-MM-dd), `qty`, `cost_price` | `supplier_name` |

`qty` is counted in the item's `unit_name`. Check the report's `stock_qty` and
`stock_value_cost_cents` (cents) against the totals in your spreadsheet.

A native Glenzsoft reader is not written: its export format is unknown (OQ-16).
