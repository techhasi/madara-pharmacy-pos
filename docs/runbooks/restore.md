# Backup and restore

Not yet tried on an installed PC or on Windows 8.1. Only the automated tests have run it.

## What is backed up, and when
- The whole database, compressed and encrypted with the shop's data key: `madara-yyyyMMdd-HHmmss-fff.mbak`.
- Once a day, an hour after the service starts (just after midnight if it stays on). Also nightly at 01:30 (if the PC is off then, at the next start), hourly between the times in
  Settings > Backup (default 07:00-22:00), when the last open shift closes, and on **Back up now**.
- On the main PC in `C:\ProgramData\MadaraPOS\backups`: the last 30 days that have a backup
  (Settings > Backup). Every copy of the newest two days, the last copy of each older day.
- Copies in `yyyy-MM` subfolders of the Google Drive folder and the second folder, if set. No day is
  ever deleted there; only the extra copies of older days are removed.

## Opening a backup: the owner's PIN
- Each backup carries the data key locked under the PIN of every active owner. A backup file and one owner's PIN
  open it on any PC. No key file or passphrase has to be kept.
- **A 4-digit owner PIN is very weak here.** Anyone who gets a backup file (the Drive account, the second PC, a
  USB stick) can try PINs on their own computer, with no lock-out. With one consumer graphics card all 10,000
  4-digit PINs take seconds, and all 6-digit PINs a few minutes. The PIN found is also the owner's sign-in PIN.
- The owner chose (2026-12-30) to keep the 4-digit sign-in PIN for backups and accepts this risk. Do not rely on the
  PIN: keep backup files as private as the shop's records. A longer backup secret needs a program change (OQ-66).
- A backup keeps the PINs of the day it was made. After a PIN change, older backups still open with the old PIN only.
- **The data key never changes.** Someone who was an owner (or learned an owner's PIN) and has any old backup can
  get the key out of it, and that key opens newer backups too, even after they are removed or demoted and PINs are
  changed. If that is a concern: remove their access to the Drive account, the second PC and any USB copies, and
  change the other owners' PINs (their sign-ins and the PIN entries in later backups). Neither takes back a key
  already recovered. Changing the key itself (rotation) is not built yet (OQ-66).
- If a backup carries no owner PIN, **Back up now** and the daily summary show a warning: sign in as an owner and
  back up again.
- A PIN is added when an owner signs in, or when it is set in the program. After installing this version, **every
  owner must sign in once**, then press **Back up now**.
- **If every owner forgets the PIN:** on the main PC nothing is lost (it has its own key). On another PC a backup
  opens only with an owner's PIN as it was when the backup was made; if nobody remembers it, only an exported key
  (below) can open the file.
- Optional extra: `MadaraService.exe --export-key E:\madara-key.txt` (administrator prompt) saves the key under a
  passphrase. Keep it apart from the main PC and from the backups.

## Do this once, before go-live
1. Have each owner sign in once, so their PIN can open backups.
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
4. Try a restore on a spare PC, typing an owner's PIN.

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

The same PC does not ask for a PIN. To undo: stop the service, delete `madara.db`, `madara.db-wal` and `madara.db-shm`, rename the
`.before-restore` file to `madara.db` (and `...before-restore-wal` to `madara.db-wal`), start the service.

## Restore on a new or reinstalled main PC
1. Install the service (`Install-MadaraService.ps1`), then `Stop-Service MadaraPOS`.
2. `restore.ps1 -BackupFile <file>`. At `Owner PIN:` type the PIN an owner had when the backup was made. Five
   wrong tries end the command with nothing changed; run it again to retry. The recovered key becomes this PC's
   `data.key`; the one it replaces is kept as `data.key.<time>.before-restore` (needed to undo).
3. Without an owner PIN but with an exported key: `MadaraService.exe --import-key <key file>` first, then step 2.
4. Set the counters' service URL to the new PC's name at login.
