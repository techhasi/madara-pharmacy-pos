# Project rules (every agent loads this, so keep it short)

## Stack (edit for this repo)
- Frontend: Angular micro frontends. Backend: Laravel (PHP).
- Infra: Docker, Helm, Terraform, Kubernetes. CI/CD per repo.

## Definition of done
- Behaviour matches the acceptance criteria in docs/specs/<feature>.md
- `bash .claude/verify.sh` passes
- Reviewer reports no blocker

## Rules
- Never commit, push, deploy or apply. The human does that.
- Never read or print secrets (.env, kubeconfig, tfstate, keys).
- Never weaken or delete a test to make it pass.

## Token discipline
- Search first (Grep/Glob), then read only the lines you need.
- Report in 15 lines or fewer: what changed, file paths, what is still open.
- Do not paste whole files or full logs into messages.
