---
name: infra-change
description: Checklist for changing Terraform, Helm, Kubernetes manifests, Dockerfiles or CI pipelines
---
- Terraform: fmt, validate, plan. Flag every destroy or replace in the plan.
- Helm: lint and template. Check resource requests and limits, probes,
  securityContext, image pinned to a tag or digest (not latest).
- Dockerfile: multi-stage, non-root user, no secrets in layers.
- Pipelines: least-privilege permissions, secrets from the secret store,
  third-party actions pinned, deploy step needs manual approval.
- Always state: blast radius, rollback command, and what you could not verify.
