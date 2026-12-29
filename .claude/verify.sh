#!/usr/bin/env bash
# Single definition of "it works". Edit when the stack changes.
set -uo pipefail
ran=0; failed=0
run() { ran=1; echo "== $*"; "$@" 2>&1 | tail -n 30; [ "${PIPESTATUS[0]}" -eq 0 ] || failed=1; }

# ── Prototype: build both projects ───────────────────────────────────────────
if [ -f src/proto/MadaraProto.sln ]; then
  run dotnet build src/proto/MadaraProto.sln -c Release --no-restore -nologo
fi

# ── Full system (future): build once solution file exists ────────────────────
if [ -f src/Madara.sln ]; then
  run dotnet build src/Madara.sln -c Release --no-restore -nologo
fi

# ── Tests (future) ───────────────────────────────────────────────────────────
if [ -f src/Madara.sln ]; then
  run dotnet test src/Madara.sln --no-build -c Release --logger "console;verbosity=minimal"
fi

if [ "$ran" -eq 0 ]; then echo "No checks found. Add commands to .claude/verify.sh"; exit 1; fi
exit "$failed"
