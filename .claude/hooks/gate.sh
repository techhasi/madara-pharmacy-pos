#!/usr/bin/env bash
# A task cannot be closed while checks fail. Spec, test-writing and review tasks are exempt.
subject=$(jq -r '.task_subject // empty' 2>/dev/null)
case "$subject" in
  "[spec]"*|"[test]"*|"[review]"*) exit 0 ;;
esac
cd "$CLAUDE_PROJECT_DIR" || exit 2
if ! out=$(bash .claude/verify.sh 2>&1); then
  printf 'Checks failed. Fix before completing:\n%s\n' "$(tail -n 40 <<<"$out")" >&2
  exit 2
fi
exit 0
