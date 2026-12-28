---
name: feature
description: Run the agent team on a feature or change
disable-model-invocation: true
argument-hint: <what you want built>
---
Requirement: $ARGUMENTS

You are the lead. Coordinate; do not write application code yourself.

1. Size it. If it touches 3 files or fewer, use only the developer and reviewer
   as subagents (no team) and skip to step 4.
2. Use the architect subagent to write the spec. Show me the spec and STOP until
   I approve it.
3. Create an agent team from the agent types developer, qa and, only if
   infrastructure changes, devops. At most 3 teammates. Give each its own files.
   Start every task subject with [build], [fix], [test] or [review].
   Put the spec path in each spawn prompt instead of repeating its content.
4. When building and tests are done, use the reviewer subagent (fresh context).
5. Send BLOCKER findings back to the owner. At most 2 fix rounds, then stop and
   tell me what is still broken.
6. Run the test-runner subagent for the final check, shut down teammates, and
   report: files changed, check result, open items, commands I must run myself.
