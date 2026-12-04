# GO-CANDIDATE — billing-resilience v1.0.0

**Status:** GO-CANDIDATE — awaiting signatures. This is not GO.
**Date:** 2026-12-02
**Release commit:** `0d832ce9d`
**Annotated tag:** `billing-resilience-v1.0.0`
**Image:** `billing-resilience:phase5-remediated`
**Image manifest:** `sha256:7cdb157d378af119b42020ecc94f9e768b8bf771883d990179e0ee48199afef4`
**Image gate:** FAIL pending Security signature — 0 CRITICAL / 1 disputed
HIGH, acceptance UNSIGNED. It becomes CONDITIONAL only after signature.

## Candidate criteria

| Criterion | State |
|---|---|
| Nine Phase 4 HIGH findings dispositioned | PASS — 8 eliminated, 1 disputed |
| Image scan completed and recorded | PASS |
| Residual HIGH has a prepared acceptance page | PASS, unsigned |
| Functional tests (SQLite + PG) | PASS — 76 |
| musl PostgreSQL proof | PASS |
| CI fallback | PASS — 15/15 |
| Release signing | NOT MEASURED |
| Consumer contract | UNSIGNED |
| Shadow window | NOT RUN |
| Production RTO/RPO | NOT MEASURED |
| CAB packet with five blank pages | PASS |
| Provenance anchor / checksums | PASS |
| Human signatures | 0 of 5 |

## What is in the packet

- `docs/billing-resilience/go-no-go.md` — gate record and eight blocker rows.
- `docs/billing-resilience/cab-packet/signoff.md` — signature index.
- `docs/billing-resilience/cab-packet/signoff-*.md` — five blank pages.
- `docs/billing-resilience/image-remediation.md` — all nine findings.
- `docs/billing-resilience/risk-acceptance-template.md` — unsigned Security page.
- `docs/billing-resilience/signing-attestation.md` — NOT MEASURED.
- `docs/billing-resilience/ci-adoption-record.md` — alternative CI.
- `docs/billing-resilience/shadow-rollout-runbook.md` — not run.
- `docs/billing-resilience/rtto-rpo-measurement.md` — local only.
- `docs/billing-resilience/provenance-anchor.md` — hashes and verify command.

## Open items before GO

1. Security signs the image risk acceptance. Without it, image = FAIL.
2. Release owner produces and verifies a signature.
3. Consumer owner signs the contract for a named money-moving consumer.
4. Billing owner unlocks GitHub or the CAB accepts the fallback record.
5. Compliance owner signs.
6. Operations runs the seven-day / >=1,000-operation shadow window with 100%
   match.
7. Operations measures production RTO/RPO.
8. CAB signs all five pages.

No item above is satisfied by this document. A GO-CANDIDATE is an input to the
CAB, not a decision.
