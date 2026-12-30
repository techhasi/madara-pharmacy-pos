# Backup and restore

Not yet tried on an installed PC or on Windows 8.1. Only the automated tests have run it.

## What is backed up, and when
- The whole database, compressed and encrypted with the shop's data key: `madara-yyyyMMdd-HHmmss-fff.mbak`.
- Nightly at 01:30 (if the PC is off then, at the next start), hourly between the times in
  Settings > Backup (default 07:00-22:00), when the last open shift closes, and on **Back up now**.
- On the main PC in `C:\ProgramData\MadaraPOS\backups`: the last 14 days that have a backup
  (Settings > Backup). Every copy of the newest two days, the last copy of each older day.
- Copies in `yyyy-MM` subfolders of the Google Drive folder and the second folder, if set. No day is
  ever deleted there; only the extra copies of older days are removed.

## Do this once, before go-live
1. Save the data key: `MadaraService.exe --export-key E:\madara-key.txt` (administrator prompt).
   Keep the USB stick and the passphrase somewhere other than the shop's main PC, and apart from each other.
   **Without the key, no backup can be opened on another PC.**
2. Set the folders in Settings > Backup. The folder must already exist.
   - The service runs as Local System. It cannot see a drive letter that only a signed-in user has
     (Google Drive's `G:`, mapped network drives). Use a real folder on disk that the Drive program keeps
     in sync ("mirror files"), and give the second PC a `\\PC2\share` path.
   - A share on another PC must allow the main PC's computer account to write. On a network without a
     domain this needs setting up on the second PC and testing.
   - Check which Google Drive program still runs on Windows 8.1 before relying on it (OQ-20).
     `rclone` (Settings > Backup, advanced) is the other route and has the same question.
3. Press **Back up now** (Reports > Daily summary), then check the file appears in each place and on drive.google.com
   from another computer. The service only knows that it put the file in the folder, not that it was uploaded.
4. Try a restore on a spare PC.

## Is it working?
A failed backup shows a warning in the tray of the main PC and on the dashboard. `GET /backup/status` lists
each target with its last success. Details are in `C:\ProgramData\MadaraPOS\service.log`.

## Restore on the same PC
Everything saved after the backup is lost, including bills. Their numbers will be used again, so keep the
printed receipts and re-enter those sales.

1. Close the program on all counters.
2. Pick the file: the newest `.mbak` from before the problem.
3. Administrator PowerShell: `.\infra\backup\restore.ps1 -BackupFile <file>` and type `RESTORE`.
4. Check the last bill number and the stock of a few items.

The script stops the service, runs `MadaraService.exe --restore <file>` and starts the service. The command
refuses while the service runs, checks the file before changing anything, and keeps the old database as
`C:\ProgramData\MadaraPOS\madara-<time>.db.before-restore` (with its `-wal` file, if any).

To undo: stop the service, delete `madara.db`, `madara.db-wal` and `madara.db-shm`, rename the
`.before-restore` file to `madara.db` (and `...before-restore-wal` to `madara.db-wal`), start the service.

## Restore on a new or reinstalled main PC
1. Install the service (`Install-MadaraService.ps1`), then `Stop-Service MadaraPOS`.
2. `MadaraService.exe --import-key <key file>` and type the passphrase.
3. `restore.ps1 -BackupFile <file>`.
4. Set the counters' service URL to the new PC's name at login.
