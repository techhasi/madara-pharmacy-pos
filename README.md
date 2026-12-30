# Madara Pharmacy POS

Counter-to-dispense point of sale: slip, payment, dispensing, stock, shifts, prescriptions,
returns, expiry alerts, reports, dosage labels, encrypted backup. Release 1 acceptance criteria are in `docs/specs/release1.md`.

| Part | What it is |
|---|---|
| `src/Service` | Windows service on the main PC: HTTP/JSON on port 5100, SQLite |
| `src/Client` | WinForms program on every PC; screens depend on the signed-in role (the owner starts on a dashboard) |
| `src/Shared` | Messages, money and barcode code used by both |
| `src/Tests` | Service, screen and speed tests |
| `infra/installer`, `infra/backup` | Install, update and restore scripts (not yet run) |
| `docs/staff-guide.md`, `docs/runbooks` | Staff guide; backup/restore and update steps |

## Build and test

```
dotnet restore src/Madara.sln
bash .claude/verify.sh
```

Set `MADARA_SHOTS` to an existing folder to get a PNG of every screen from the tests.

## Try it on one PC

```
set MADARA_DATA=C:\madara-trial
src\Service\bin\Release\net48\MadaraService.exe --bootstrap owner 2468
src\Service\bin\Release\net48\MadaraService.exe
src\Client\bin\Release\net48\MadaraClient.exe
```

As owner, add the other users (Users screen), then stock (Goods received screen).
Without `MADARA_DATA`, data lives in `%ProgramData%\MadaraPOS`.

## Demo data

```
dotnet build src/Madara.sln -c Release
powershell -ExecutionPolicy Bypass -File infra\demo\start-demo.ps1
```

This fills `%USERPROFILE%\madara-demo\data2` (change with `-DataDir`) with about 250 items and 90 days of trading,
then starts the service and the client. To seed only: set `MADARA_DATA`, then `MadaraService.exe --seed-demo [--days 90]`.
It refuses a database that already has data. **Set `MADARA_DATA` first and never seed a shop PC**: the demo PINs are public.

Logins (username / PIN): owner 1111, assistant 2222, cashier 3333, pharmacist 4444, preparer 5555,
nimal 6666, kumari 7777, sanduni 8888. The six unpaid slips stay open for 12 hours after seeding.

## Install in the shop

1. Main PC: `infra\installer\Install-MadaraService.ps1 -Source <Service build folder>` as administrator.
2. Create the owner with `--bootstrap`, then import opening stock (`src/Migrations/README.md`).
3. Every PC: copy the Client build folder. At first login enter `http://<main-pc>:5100` and a station name.
4. Set the default Windows printer to the 80 mm receipt printer. Barcode scanners must send Enter.

## Backup, restore and updates

- Encrypted backups go to `%ProgramData%\MadaraPOS\backups` nightly at 01:30 (or at the next start), hourly
  during opening hours and when the last shift closes; the last 14 days are kept.
- Set the Google Drive and second-PC folders in Settings > Backup.
- **A backup opens on another PC with an owner's PIN** (as it was when the backup was made). Use a 6-digit owner
  PIN: anyone with a backup file can try to guess it. `--export-key` remains as an optional extra.
- Restore: `infra\backup\restore.ps1`, see `docs/runbooks/restore.md`.
- Update: `infra\installer\update.ps1` then `update-client.ps1`, see `docs/runbooks/update.md`.

## Not verified

Windows 8.1, 32-bit PCs, a real receipt printer and barcode scanner, installing as a Windows service,
use across a LAN, the update and restore scripts, the Google Drive upload and the second-PC copy. LAN traffic is plain HTTP (OQ-22).
