#!/usr/bin/env bash
# Blocks destructive or deploying commands. A seatbelt, not a sandbox.
command -v jq >/dev/null || { echo "guard.sh needs jq; blocking until it is installed." >&2; exit 2; }
cmd=$(jq -r '.tool_input.command // empty')
[[ "$cmd" =~ ^git\ push\ (-u\ )?origin\ (feature|fix)/[A-Za-z0-9._-]+$ ]] && exit 0
[[ "$cmd" =~ ^git\ push\ (-u\ )?origin\ (feature|fix)/[A-Za-z0-9._-]+$ ]] && exit 0
pat='terraform +([^;&|]* )?(apply|destroy|import|state +(rm|mv|push))'
pat+='|kubectl +([^;&|]* )?(apply|delete|patch|edit|replace|scale|drain|cordon|exec|rollout +(restart|undo))'
pat+='|helm +([^;&|]* )?(install|upgrade|uninstall|delete|rollback)'
pat+='|git +([^;&|]* )?(push|reset +--hard|clean +-[a-z]*f)'
pat+='|rm +-[a-zA-Z]*([rR][a-zA-Z]*f|f[a-zA-Z]*[rR])'
pat+='|migrate:(fresh|reset|rollback)|db:wipe'
pat+='|az +[^;&|]* (delete|purge)|docker +push'
if grep -Eq "$pat" <<<"$cmd"; then
  echo "Blocked by guard.sh. Write the command in your report so the human can run it." >&2
  exit 2
fi
exit 0
