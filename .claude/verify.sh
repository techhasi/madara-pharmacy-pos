#!/usr/bin/env bash
# The single definition of "it works". Edit this to match the repo and your CI.
set -uo pipefail
ran=0; failed=0
run() { ran=1; echo "== $*"; "$@" 2>&1 | tail -n 30; [ "${PIPESTATUS[0]}" -eq 0 ] || failed=1; }

if [ -f package.json ]; then
  for s in lint test build; do
    jq -e --arg s "$s" '.scripts[$s]' package.json >/dev/null 2>&1 || continue
    if [ "$s" = test ] && [ -f angular.json ]; then run npm run test -- --watch=false
    else run npm run "$s"; fi
  done
fi
if [ -f artisan ]; then
  [ -x vendor/bin/pint ] && run vendor/bin/pint --test
  run php artisan test
fi
if compgen -G "*.tf" >/dev/null; then
  run terraform fmt -check
  run terraform validate
fi
[ -f Chart.yaml ] && run helm lint .

if [ "$ran" -eq 0 ]; then echo "No checks found. Add your commands to .claude/verify.sh"; exit 1; fi
exit "$failed"
