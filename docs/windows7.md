# Windows 7

The counter and cashier PCs run Windows 7 (owner, 2026-12-31). The main PC's Windows and every PC's 32/64-bit are not
known (OQ-13). **Nothing has been run on Windows 7.** What follows comes from reading the code and building it on a newer
Windows.

## Checked and changed

| Area | Found | Done |
|---|---|---|
| Screen scaling (DPI) | Only `SetProcessDPIAware` (Vista and later). No per-monitor calls, no `shcore.dll`, no `app.manifest`. | The call no longer stops the program if it is missing. |
| Other Windows calls | Besides `user32.dll`, only the service's `bcrypt.dll` imports in `Security/OwnerKeys.cs` (PBKDF2 for backup PINs); they are available on Windows 7. | Nothing. |
| HTTPS (TLS 1.2) | Only the service sends HTTPS from .NET (SMS through Bloomwire), and only the main PC runs it. | The service asks for TLS 1.2 at start. |
| Fonts | Segoe UI, Segoe UI Semibold, Arial and Iskoola Pota (Sinhala) come with Windows 7. Menu icons are drawn by the program. No emoji. | Nothing. Three symbols are on the list below. |
| SQLite | `x86\SQLite.Interop.dll` and `x64\SQLite.Interop.dll` are both built; the service picks by the PC. | A test checks both are there. Copy both folders. |
| Service install | `New-Service`, `sc.exe`, `icacls`, `netsh advfirewall` exist on Windows 7. | Nothing. |
| Scripts | `update.ps1` and `restore.ps1` used PowerShell 3 commands. Windows 7 has PowerShell 2.0. | Rewritten. A test looks for the common newer commands; they have **not** been run under PowerShell 2.0. WMF is not required by intent. |

`infra/demo/start-demo.ps1` is for the developer's PC only and needs PowerShell 3 or later.

## Before installing, on every PC

1. Control Panel > System. Write down: Windows edition, **Service Pack 1** (install it first if not shown), and
   **32-bit or 64-bit**.
2. Install Windows updates KB4490628 and KB4474419 (SHA-2 signing support). Without them the .NET installer may refuse
   to run.
3. Install **.NET Framework 4.8** (use the offline installer), then restart. If it complains about a certificate, the PC's
   root certificates are out of date: run Windows Update or install Microsoft's root certificate first.
4. Check the version: `reg query "HKLM\SOFTWARE\Microsoft\NET Framework Setup\NDP\v4\Full" /v Release` must show
   528040 (0x80ea8) or higher.
5. WMF 5.1 is not needed for the scripts. If a script fails with a syntax or "not recognized" error, report it.
6. If Windows will not run a script, start it from an administrator prompt with
   `powershell -ExecutionPolicy RemoteSigned -File <script>`.
7. Main PC only: check the date and time are right (backups and bills use them).

Windows 7 has had no security updates since Microsoft ended them. Keep these PCs off the internet where possible.

## Only a real Windows 7 PC can confirm

- That the client and service start at all, on 32-bit and on 64-bit (SQLite native files included).
- Service install, start after a reboot, restart on failure, the firewall rule and counters reaching the main PC.
- `update.ps1` (including changing the service path), `update-client.ps1`, `restore.ps1` under PowerShell 2.0.
- Screens at 100% and 125%, with the Basic and Classic themes as well as Aero.
- The symbols on the cashier keypad (backspace arrow), the "Shift actions" button (small triangle) and the quantity
  column on the slip screen (minus sign): a box in place of any of them means the font lacks it.
- Sinhala on screen, on labels and in PDF export.
- Receipt, label and barcode scanner drivers.
- Excel and PDF export.
- Off-site backup programs: current Google Drive and rclone releases may not support Windows 7 (not checked, OQ-263).
- SMS (Bloomwire): use "Test connection" in Settings on the main PC. Older Windows has fewer TLS cipher suites; this has not been tried against Bloomwire.
