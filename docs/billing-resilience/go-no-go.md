# Billing Resilience v1.0.0 Go/No-Go

**Release:** billing-resilience-v1.0.0
**Date:** 2026-12-02
**Change owner:** Release Engineering
**Status:** NO-GO pending signing and downstream sign-off

## Scope

Standalone billing_resilience v1.0.0: classifier (C1), append-only audit (C2),
skip-and-continue state machine (C3), idempotent replay (C4), PostgreSQL
adapter and immutable policy, GitHub account-lock preflight, and opt-in outbox.
Release evidence is limited to the paths in this repository; no production
traffic, production database, or GitHub CI run was available.

## Evidence

| Area | Evidence | Result |
|---|---|---|
| Functional | tests/billing_resilience; 76 tests with live PG | PASS |
| SQLite regression | 70 passed / 6 skipped without PG DSNs | PASS |
| PostgreSQL | PostgreSQL 16.15; 6 adapter/integration tests | PASS |
| Static analysis | ruff, format check, mypy | PASS |
| Dependency security | pip-audit | PASS |
| Secret scan | targeted gitleaks | PASS |
| Container | deploy/Dockerfile; UID 10001; read-only smoke | PASS |
| Wheel | final wheel build and install smoke | PASS |
| CI fallback | ci/run-all.sh; .gitlab-ci.yml | PASS locally; GitHub NOT MEASURED |
| Acceptance source | docs/billing-resilience/acceptance-criteria.md | reconstructed; original wording NOT MEASURED |
| Downstream contract | docs/billing-resilience/downstream-integration-contract.md | UNSIGNED |
| Observability | observability/metrics.py; metrics tests; observability doc | PASS for no-op/metrics; production SLOs NOT MEASURED |
| DR | scripts/verify-restore.sh; test_restore.py | PASS clean, FAIL tamper as expected |
| Rollback | docs/billing-resilience/rollback.md; test_feature_flags.py | PASS |
| Provisioning | deploy/scripts/provision-app-role.sql applied twice | PASS |
| Compliance | docs/billing-resilience/compliance-map.md | drafted, not signed by compliance owner |
| Release integrity | commit, tag, SBOM, checksums | commit/tag prepared; signing NOT MEASURED |

## Open risks

1. GitHub Actions cannot run because of the external account billing lock.
   ci/run-all.sh is the alternative evidence path, not a GitHub CI result.
2. The downstream integration contract is unsigned. At-least-once delivery is
   not safe for money-moving consumers without a persistent dedup table.
3. No signing key material is available. Any produced wheel/image is
   unauthenticated.
4. The original master-prompt A1-A9 text is unavailable; acceptance criteria
   are explicitly reconstructed.
5. Production SLOs and alert routes have not been observed in production.
6. The app role CONNECT grant is documented and tested locally, but production
   role provisioning is not attested by an operator.
7. SBOM has no third-party runtime components because default dependencies are
   empty. The optional psycopg and prometheus extras are outside the default
   SBOM component set.

## NOT MEASURED

- GitHub Actions CI result.
- Release signature (cosign/GPG).
- Container vulnerability scan with trivy (binary unavailable).
- Production RTO/RPO drill; local verifier drill only.
- Production SLO attainment and alert delivery.
- Original-text A1-A9 match.
- Downstream consumer signature.
- Compliance owner signature.

## Rollback time

Target: <= 15 minutes. Procedure: docs/billing-resilience/rollback.md.
Rollback starts with SKIP_MODE=off, pins the previous image digest, and never
truncates the audit ledger. Time-to-rollback was not measured in production.

## Rollout plan

1. Fix the external GitHub account lock or record the alternative-runner
   evidence path as the release CI record.
2. Complete consumer dedup implementation and sign the downstream contract.
3. Generate and verify a release signature with an owner-controlled key.
4. Deploy with SKIP_MODE=shadow and OUTBOX_REQUIRED=true.
5. Run 7 days / >=1,000 operations side-by-side with manual review; require
   100% match.
6. Obtain Release lead, Security, Ops, and Consumer owner sign-off.
7. Change to SKIP_MODE=enforce in a separate approved window.
8. Roll back to off on any duplicate charge or unexplained classification.

## Sign-off

| Role | Name | Decision | Date |
|---|---|---|---|
| Release lead | ____________________ | ______ | __________ |
| Security | ____________________ | ______ | __________ |
| Operations | ____________________ | ______ | __________ |
| Consumer owner | ____________________ | ______ | __________ |

## DECISION

**DECISION: NO-GO** — signing NOT MEASURED and downstream contract unsigned;
GitHub CI remains externally blocked, although the alternative runner passed
locally. Re-run this document after those items close.
