# Madara Pharmacy POS — project rules

## Stack
- **Client:** C# WinForms, .NET Framework 4.8 (`net48`)
- **Service:** C# Windows Service, .NET Framework 4.8 (`net48`), HTTP/JSON via `System.Net.HttpListener`, port 5100
- **Database:** SQLite 3 (System.Data.SQLite), WAL mode, `synchronous=FULL`
- **Build:** `dotnet build` (SDK 9.0.321) with VS 2022 BuildTools MSBuild for net48
- **NuGet source must be present:** `dotnet nuget add source https://api.nuget.org/v3/index.json --name nuget.org`
- Target deployment OS: main PC (service and data) Windows 8.1; counter and cashier PCs Windows 7 (owner, 2027-01-01). .NET 4.8 needs Windows 7 SP1. 32-bit or 64-bit unknown: check each PC before shipping the installer. Never claim it works on Windows 7 without testing there.

## Repository layout
```
src/
  Service/        Windows Service (backend)
  Client/         WinForms counter client
  Shared/         DTOs and constants shared between service and client
  Tests/          xUnit tests (money, stock, expiry, permissions, reservations)
  proto/          Prototype (reference only — not production code)
docs/
  schema.sql      Authoritative SQLite DDL (all 3 releases)
  api-contract.md HTTP endpoint contract
  stack-comparison.md
OPEN-QUESTIONS.md
```

## Definition of done
- Behaviour matches the acceptance criteria in `docs/specs/<feature>.md`
- `bash .claude/verify.sh` passes (builds solution + runs tests)
- Reviewer reports no blocker

## Rules
- **Commits and pushes:** only the lead (Claude) commits and pushes.
  Teammates write code to their folders; lead commits when a feature is done.
  Push only to `feature/...` or `fix/...` branches. Never push to `main`.
- Never read or print secrets (.env, kubeconfig, tfstate, keys, PIN hashes).
- Never weaken or delete a test to make it pass.
- Money uses `long` integer cents (LKR × 100). Never `float` or `double` for money.
- Stock changes are transactional. Two counters cannot sell the same last unit.
  Use SQLite transactions with `BEGIN IMMEDIATE` for any stock-touching write.
- Encrypted patient data at rest (System.Security.Cryptography AES-256-GCM).
- Hashed PINs (bcrypt or PBKDF2 — not plain SHA).
- Do not invent business rules. Keep `OPEN-QUESTIONS.md` up to date.

## Token discipline
- Search first (Grep/Glob), then read only the lines you need.
- Report in 15 lines or fewer: what changed, file paths, what is still open.
- Do not paste whole files or full logs into messages.
