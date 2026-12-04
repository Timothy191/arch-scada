# Billing Resilience v1.0.0 Go/No-Go

**Release:** billing-resilience-v1.0.0
**Date:** 2026-12-02
**Change owner:** Release Engineering
**Release identity:** commit `0d832ce9d`, annotated tag
`billing-resilience-v1.0.0`
**Status:** GO-CANDIDATE — NOT GO. Five human signatures are blank.

## Decision summary

The image is **FAIL pending Security signature**, not PASS and not yet
CONDITIONAL. It contains 0 CRITICAL and 1 HIGH
(`CVE-2025-13836` against Python 3.11.18), which NVD places outside the
vulnerable range. The finding is not suppressed; a prepared unsigned Security
acceptance page exists. Until Security signs it, the image gate is not cleared.

Do not start the enforce-mode rollout. A human CAB must sign, and the
seven-day shadow window must run, before GO.

## Scope

Standalone billing_resilience v1.0.0: classifier (C1), append-only audit (C2),
skip-and-continue state machine (C3), idempotent replay (C4), PostgreSQL
adapter and immutable policy, GitHub account-lock preflight, and opt-in outbox.
Evidence is limited to this repository. No production traffic, production
database, or GitHub CI run was available.

## Evidence

| Area | Evidence | Result |
|---|---|---|
| Functional | tests/billing_resilience; 76 tests with live PG | PASS |
| SQLite regression | 70 passed / 6 skipped without PG DSNs | PASS |
| PostgreSQL | PostgreSQL 16.15; 6 adapter/integration tests | PASS |
| musl compatibility | full 76-test suite in Alpine 3.11.18, live PG | PASS |
| Static analysis | ruff, format check, mypy | PASS |
| Dependency security | pip-audit | PASS |
| Secret scan | targeted gitleaks | PASS |
| Container build | digest-pinned Alpine multi-stage | PASS |
| Container smoke | UID 10001, read-only root, no pip | PASS |
| Container scan | grype 0.87.0; 0 CRITICAL, 1 HIGH | FAIL (acceptance unsigned) |
| Wheel | final wheel build and install smoke | PASS |
| CI fallback | ci/run-all.sh; .gitlab-ci.yml | PASS 15/15 locally |
| GitHub Actions | external billing lock | NOT MEASURED |
| Acceptance source | acceptance-criteria.md | reconstructed; original text NOT MEASURED |
| Downstream contract | downstream-integration-contract.md | UNSIGNED |
| Observability | metrics tests; observability doc | PASS for no-op/metrics; production SLOs NOT MEASURED |
| DR | verify-restore.sh; test_restore.py; local drill | PASS clean/FAIL tamper; local RTO/RPO PASS |
| Rollback | rollback.md; test_feature_flags.py | PASS |
| Provisioning | provision-app-role.sql applied twice | PASS |
| Compliance | compliance-map.md | drafted, not signed |
| Release integrity | provenance anchor, checksums | prepared; signing NOT MEASURED |

## Eight blocker rows

| # | Blocker | State | Required to clear | Evidence |
|---|---|---|---|---|
| 1 | Image HIGH `CVE-2025-13836` | PREPARED, UNSIGNED | Security signs risk acceptance or image stays FAIL | `image-remediation.md`; `risk-acceptance-template.md` |
| 2 | Release signing | NOT MEASURED | Owner-controlled cosign/GPG signature verified | `signing-attestation.md`; `sign-artifacts.sh` |
| 3 | Downstream contract | UNSIGNED | Named money-moving consumer signs | `consumer-signing-kit/` |
| 4 | GitHub Actions | NOT MEASURED | Billing unlocked and green workflow run attached | `ci-adoption-record.md` |
| 5 | Compliance sign-off | UNSIGNED | Compliance owner signs `compliance-map.md` | `compliance-map.md` |
| 6 | Production SLOs / alert routes | NOT MEASURED | Production observation and on-call attestation | observability docs |
| 7 | Seven-day shadow window | NOT RUN | >=1,000 operations, 100% match, daily reports | `shadow-rollout-runbook.md`; `DRY-RUN.md` |
| 8 | Production RTO/RPO | NOT MEASURED | Operator drill against production replica | `rtto-rpo-measurement.md` (local only) |

CAB signatures are separate: five blank pages in `cab-packet/signoff.md`.

## Open risks

1. GitHub Actions cannot run because of the external account billing lock.
   `ci/run-all.sh` is alternative evidence, not a GitHub result.
2. The downstream integration contract is unsigned. At-least-once delivery is
   not safe for money-moving consumers without a persistent dedup table.
3. No signing identity is available. The wheel, SBOM, and image are
   unauthenticated.
4. The original master-prompt A1-A9 text is unavailable; acceptance criteria
   are reconstructed.
5. Production SLOs and alert routes have not been observed.
6. The musl image passed the full local suite, but production parity is not
   attested by an operator.
7. The SBOM has no third-party runtime components because default dependencies
   are empty; optional psycopg/prometheus extras are outside the component set.
8. The image scan database is dated 2026-03-09 and could not refresh. The one
   HIGH is contradicted by NVD's fixed range and is treated as a disputed
   false positive, not cleared.

## NOT MEASURED

- GitHub Actions CI result.
- Release signature (cosign/GPG).
- Production shadow window.
- Production RTO/RPO drill; local verifier drill only.
- Production SLO attainment and alert delivery.
- Original-text A1-A9 match.
- Downstream consumer signature.
- Compliance owner signature.
- Production parity of the musl base.

## Rollback

Target <= 15 minutes. Procedure: `rollback.md`. Start with `SKIP_MODE=off`,
pin the previous image digest, never truncate the audit ledger. Production
time-to-rollback was not measured.

## Rollout plan

1. Security signs the image risk acceptance, or the image remains FAIL.
2. Sign and verify the wheel, SBOM, and image with an owner-controlled key.
3. Complete consumer dedup implementation and sign the contract.
4. Deploy with `SKIP_MODE=shadow` and `OUTBOX_REQUIRED=true`.
5. Run seven days / >=1,000 operations; require 100% match and daily review.
6. Obtain Release lead, Security, Operations, Consumer owner, and CAB chair
   signatures.
7. Change to `SKIP_MODE=enforce` in a separate approved window.
8. Roll back to off on any duplicate charge or unexplained classification.

## Sign-off

| Role | Name | Decision | Date |
|---|---|---|---|
| Release lead | ____________________ | ______ | __________ |
| Security | ____________________ | ______ | __________ |
| Operations | ____________________ | ______ | __________ |
| Consumer owner | ____________________ | ______ | __________ |
| CAB chair | ____________________ | ______ | __________ |

## DECISION

**DECISION: GO-CANDIDATE — NOT GO.** The packet is assembled and evidence is
internally consistent, but signatures, production shadow, production RTO/RPO,
and a verified release signature remain open. Only a human CAB may change this
to GO.
