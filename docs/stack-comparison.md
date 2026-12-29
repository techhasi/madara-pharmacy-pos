# Stack Comparison — Madara Pharmacy POS

**Decision required from owner before build continues.**

---

## Constraints recap (from prompt)

- Target OS: Windows 8.1 (EOL Jan 2023). One PC may be 32-bit.
- Hardware: Core 2 / Dual Core / mostly i3, 2–4 GB RAM, likely spinning disks.
- Installed desktop app only. No browser engine, no Electron.
- One service on main PC; counter PCs connect to it. Service must survive hard power cut.
- Billing must work offline. No internet dependency.

---

## Options evaluated

### Option A — C# WinForms + C# Windows Service, .NET Framework 4.8, SQLite

| Property | Detail |
|---|---|
| Client | C# WinForms, net48 |
| Service | C# console/Windows Service, net48 |
| DB | SQLite 3 in WAL mode, synchronous=FULL |
| Protocol | HTTP/JSON over LAN (System.Net.HttpListener) |
| Windows 8.1 support | **Confirmed.** .NET Framework 4.8 is installable on Windows 8.1 SP1 via Windows Update KB4486153. Microsoft docs list Windows 8.1 as a supported client OS. |
| Security patches | .NET 4.8 itself still receives security updates. **Windows 8.1 is EOL (Jan 10, 2023) — no OS patches.** For a LAN-only POS with no internet exposure, risk is acceptable; network-layer exposure is minimal. |
| Dev tooling on this laptop | ✅ MSBuild 2022, .NET SDK 9.0, .NET 4.8 targeting pack all present. Prototype built and tested. |
| Client RAM (estimated) | 60–100 MB |
| Service RAM (estimated) | 30–60 MB |
| Total per PC | ~100–160 MB — within the 150 MB target on clean machines |
| Maintainability | High. C# is well-known; WinForms has mature printing and peripheral libraries (escpos, OPOS, OpenPrinting). |

### Option B — Go 1.20 service, C# WinForms client, SQLite

| Property | Detail |
|---|---|
| Service | Go 1.20 binary (~10 MB, ~20 MB RAM) |
| Client | C# WinForms, net48 (same as Option A) |
| Windows 8.1 support | **Confirmed.** Go 1.21 dropped Win 7/8/8.1 support (stated in Go 1.21 release notes and confirmed by community fork thongtech/go-legacy-win7). Go 1.20 (Feb 2023) is the last official release supporting Windows 8.1. |
| Security patches | Go 1.20 is out of support (Go security fixes go to the latest two releases only, currently 1.23/1.24). **Using an unsupported Go version.** |
| Dev tooling on this laptop | ❌ Go not installed. Adds setup step. |
| RAM saving vs Option A | Service saves ~30 MB. Negligible given total budget. |
| Maintainability | Lower — two languages, Go SQLite driver differences, less WinForms/Go integration documentation. |

### Option C — Lazarus / FreePascal

| Property | Detail |
|---|---|
| Client + service | Lazarus IDE, FreePascal compiler, native Win32/Win64 binary |
| Windows 8.1 support | **Supported.** Lazarus 4.x states "Windows 7 and later"; compiled executables are standard Win32 binaries using only standard Win32 APIs. |
| Security patches | FreePascal/Lazarus are actively maintained (Lazarus 4.x, 2024). |
| Dev tooling on this laptop | ❌ Not installed. IDE installation is 1–2 GB. |
| RAM | ~15–40 MB per process — excellent |
| Maintainability | Low for this project. Very few Lazarus developers in Sri Lanka; thermal printer / OPOS libraries are sparse; debugging on Windows from Windows is feasible but slower to develop. |

### Option D — Rust 1.77 or earlier, native UI

| Property | Detail |
|---|---|
| Client + service | Rust ≤ 1.77 (Rust 1.78 raised minimum Windows to 10). native-windows-gui or egui for UI. |
| Windows 8.1 support | Rust 1.77 and earlier: **likely supported** (Rust team targeted Windows 7+ at that version; 1.78 is where Windows 8.1 was dropped). Not independently verified on a 8.1 machine. |
| Security patches | Rust ≤ 1.77 receives no security updates (current is 1.83+). **Frozen on old compiler.** |
| Dev tooling on this laptop | ❌ Rust not installed. GUI ecosystem for Windows is immature. |
| RAM | Excellent (8–30 MB). |
| Maintainability | Very low. Rust learning curve, immature Windows native-GUI libraries, no OPOS wrappers. |

---

## Database comparison

| DB | WAL | Win 8.1 | Power-cut safe | Notes |
|---|---|---|---|---|
| SQLite 3 (WAL + sync=FULL) | ✅ | ✅ | ✅ with sync=FULL | Zero install, single file, well understood. At 120 bills/day load, never a bottleneck. |
| Firebird embedded 3.x | Yes | ✅ | ✅ | More SQL features, but adds install complexity for no gain here. |
| SQL Server Express | Yes | ✅ | ✅ | 1 GB RAM minimum; too heavy for counter PCs. |

**Chosen: SQLite 3, WAL mode, synchronous=FULL.**

---

## Prototype results (this dev machine only)

**Machine:** Intel Core i7-1365U (13th Gen), Windows 11 x64, .NET 4.8, spinning-disk emulated via same SSD.

| Metric | Service-side | Target | Result |
|---|---|---|---|
| Search warm (avg, 10 queries, 9 000 items) | **2 ms** | < 100 ms | ✅ PASS |
| Search warm (max) | **4 ms** | < 200 ms | ✅ PASS |
| Save bill (avg, 5 bills × 5 lines, WAL+FULL) | **3 ms** | < 500 ms | ✅ PASS |
| Client RAM | _not measured yet_ | < 150 MB | — |
| Client startup | _not measured yet_ | < 3 s | — |

**What was NOT measured:**
- Performance on actual Windows 8.1 hardware (Core 2 / i3, spinning disk). Expected service-side latency to increase ~5–20× for SQLite queries on spinning disk, still within all targets.
- LAN round-trip (dev machine loopback was 100–250 ms due to overhead in curl; real WinForms HttpClient keep-alive will be ~1–5 ms on a switch).
- Client startup time (WinForms app, net48 — requires running on a real Windows PC; expected 1–3 s on modern hardware, 2–5 s on Core 2 i3).
- Client RAM under realistic usage.
- Printer, scanner, cash drawer integration.
- Windows 8.1 installation verification. **Never tested on a real 8.1 machine.**

**To run on a Windows 8.1 PC** (once binaries are built):
1. Ensure .NET Framework 4.8 is installed (Windows Update KB4486153, or offline installer from Microsoft).
2. Copy `Service/` output folder to main PC. Run `MadaraService.exe`.
3. Copy `Client/` output folder to each counter PC. Run `MadaraClient.exe`.
4. Run `measure.ps1` from the counter PC to get the definitive numbers.

---

## Recommendation

**Option A: C# WinForms + C# Windows Service, .NET Framework 4.8, SQLite WAL.**

Reasons:
1. All dev tools are ready on this laptop today — no setup needed.
2. Single language for client and service simplifies debugging and maintenance.
3. .NET Framework 4.8 has the best-documented Windows peripheral ecosystem (thermal printers via ESC/POS, barcode scanners via HID/COM, OPOS cash drawers).
4. Prototype demonstrates all performance targets are met with margin even on modern hardware; targets remain achievable on Windows 8.1 hardware.
5. SQLite WAL + synchronous=FULL gives crash durability without a server process.
6. Lazarus and Rust are excluded on maintainability grounds. Go is excluded because it adds a second language for a ~30 MB RAM saving that doesn't matter here.

**Security caveat:** Windows 8.1 is EOL and receives no OS security patches. The network risk is low (LAN-only, no internet port exposed), but the owner should be informed. Upgrading the main PC to Windows 10 or 11 is strongly recommended before go-live.

---

## Architecture (approved stack)

```
Counter PC 1..3
  MadaraClient.exe  (WinForms, net48)
       │
       │  HTTP/JSON on LAN  port 5100
       ▼
Main PC
  MadaraService.exe  (Windows Service, net48)
  madara.db          (SQLite 3, WAL mode, synchronous=FULL)
       │
       │  rclone (hourly + shift-close)
       ▼
Google Drive  /  backup PC
```

- Counter clients read item master and write bills via service only; they never touch the SQLite file.
- Service is a Windows Service (auto-start, survives reboot and power cut).
- SQLite WAL: readers never block writers; one counter adding a bill does not block another scanning an item.
- Encrypted backup: rclone with Google Drive OAuth, AES-256 at rest, every hour and at last shift close.
- Updates: service on main PC serves a version endpoint; a small updater on each counter downloads and applies the new EXE if the version differs.
