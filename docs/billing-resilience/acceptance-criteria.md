# Billing Resilience Acceptance Criteria v1.0.0

**Provenance:** This is the canonical source of truth for this release. It is
reconstructed from Phase 1 scope because the original master prompt was not
retained verbatim. It is not a transcription of the original prompt.

The module version is 1.0.0. Evidence must be produced on Python 3.11+; the
release evidence was produced with Python 3.11.16 and PostgreSQL 16.15.

## A1–A9

| ID | Criterion | Evidence artifact | Verification command | Status |
|---|---|---|---|---|
| A1 | Classify failures into exactly BILLING_TERMINAL, TRANSIENT, and NON_BILLING; unknown input fails closed to NON_BILLING. | billing_resilience/classifier.py; tests/billing_resilience/test_classifier.py | pytest tests/billing_resilience/test_classifier.py -q | PASS (reconstructed) |
| A2 | Persist an append-only audit event with operation, step, event type, classification, UTC timestamp, redacted context, and SHA-256 checksum. | billing_resilience/audit.py; tests/billing_resilience/test_audit.py | pytest tests/billing_resilience/test_audit.py -q | PASS (reconstructed) |
| A3 | Redact sensitive context recursively before persistence; never store raw credentials or card data. | billing_resilience/_canonical.py; test_pii_is_redacted_in_audit_context | pytest tests/billing_resilience/test_runner.py -q | PASS (reconstructed) |
| A4 | Reject audit UPDATE, DELETE, and TRUNCATE at the database layer, independent of application code. | deploy/policy/audit_immutable.sql; tests/billing_resilience/test_pg_integration.py; SQLite triggers in audit.py | BILLING_RESILIENCE_PG_DSN=... BILLING_RESILIENCE_PG_ADMIN_DSN=... pytest tests/billing_resilience/test_pg_integration.py -q | PASS (reconstructed) |
| A5 | A BILLING_TERMINAL step is recorded as skipped and later independent steps continue. | billing_resilience/store.py; tests/billing_resilience/test_runner.py | pytest tests/billing_resilience/test_runner.py -q | PASS (reconstructed) |
| A6 | TRANSIENT failures retry with a bounded classification; NON_BILLING failures halt and are not retried automatically. | billing_resilience/runner.py; tests/billing_resilience/test_runner.py | pytest tests/billing_resilience/test_runner.py -q | PASS (reconstructed) |
| A7 | Crash recovery resumes a RUNNING step with an incremented attempt and never silently loses a checkpoint. | billing_resilience/runner.py; test_crash_leaves_running_checkpoint_and_resumes | pytest tests/billing_resilience/test_runner.py -q | PASS (reconstructed) |
| A8 | A terminal idempotency key is never executed again; external effects use the documented key, with at-least-once delivery bounded by a downstream dedup contract. | billing_resilience/outbox.py; tests/billing_resilience/test_outbox.py; docs/billing-resilience/downstream-integration-contract.md | pytest tests/billing_resilience/test_outbox.py -q | PASS with contract dependency (reconstructed) |
| A9 | Ship tests, benchmarks, container, PostgreSQL adapter/policy, runbook, and no unrelated changes. | ci/run-all.sh; benchmarks/; deploy/Dockerfile; runbooks/billing-resilience.md; release tag | bash ci/run-all.sh | PASS (reconstructed) |

## Canonical-status note

The statements above are authoritative for release gating in this repository.
The inability to recover the original prompt wording is recorded as an open
risk in docs/billing-resilience/go-no-go.md; it is not represented as an
original-text match.
