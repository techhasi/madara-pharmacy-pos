# Updating the shop

The scripts have been syntax-checked only. They have not run on any installed PC or on Windows 8.1.
Try them on a spare PC first.

## Before
- Pick a time when nobody is selling. Sales made while a failing update is being rolled back are lost.
- Know an owner's PIN: it opens the backups (see `restore.md`).
- Press **Back up now** (Reports > Daily summary) and check it says saved.
- On the build PC: `dotnet build src\Madara.sln -c Release`. Copy `src\Service\bin\Release\net48` to the
  main PC, and `src\Client\bin\Release\net48` to a shared folder such as `\\MAINPC\MadaraClient`
  (read-only for everyone else).

## Main PC
Administrator PowerShell:

    .\infra\installer\update.ps1 -Source C:\MadaraBuild\Service

It stops the service, copies the database to `C:\ProgramData\MadaraPOS\pre-update\<time>`, puts the build in
`C:\Program Files\MadaraPOS\versions\<time>`, upgrades the database (`--migrate`), points the service there
and checks `http://localhost:5100/healthz`. If a step after the stop fails, it restores the old database and
program and starts them.

The health check shows that the service answers, not that every screen works: log in on one counter and
open Sale and Cashier menu before opening the shop.

## Each client PC
Close Madara POS, then:

    .\update-client.ps1 -Source \\MAINPC\MadaraClient -InstallDir C:\MadaraPOS\Client

Use the folder the program is really in. Update the service first; all clients should follow the same day.
Update every counter before giving anyone a second role: an older counter knows only one role per person.

## If the script says ROLLBACK FAILED
The message names the previous program path and the database copy.
1. `Stop-Service MadaraPOS`
2. Delete `madara.db`, `madara.db-wal`, `madara.db-shm` in `C:\ProgramData\MadaraPOS`, then copy the files
   from the `pre-update\<time>` folder back.
3. `sc.exe qc MadaraPOS` shows the current program path. To set the old one:
   `Get-CimInstance Win32_Service -Filter "Name='MadaraPOS'" | Invoke-CimMethod -MethodName Change -Arguments @{ PathName = '<previous program path>' }`
4. `Start-Service MadaraPOS`, then check `/healthz`.

## Going back after a successful update
Do the four steps above with the printed "Previous program" and "Database as it was before". Sales made
since the update are lost.

## Tidying up
Old folders under `versions` and `pre-update` are not deleted by the script. The `pre-update` copies are
unencrypted database files (only administrators can read the folder); delete old ones once the new version
has run for a few days. Do not delete the folder the service is running from.
