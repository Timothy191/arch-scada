# billing-resilience

A framework-agnostic Python 3.11+ module for handling billing failures in
multi-step workflows without losing work or corrupting state.

* Runtime dependencies: none (standard library only).
* Test dependency: `pytest`.
* Reference persistence: SQLite with WAL and `synchronous=FULL`.
* Production SQL: `deploy/migrations/001_init.sql` and
  `deploy/policy/audit_immutable.sql` (PostgreSQL 14+).

## What it does

| Capability | API |
| --- | --- |
| Classify a failure | `classify_error(...)`, `classify_exception(exc)` |
| Append-only audit | `AuditStore`, `AuditEvent` |
| Crash-safe checkpoints | `WorkflowStore` |
| Skip billing, continue | `WorkflowRunner.run(operation_id, steps)` |

Unknown failures are **NON_BILLING** (fail closed). They halt the workflow
instead of silently skipping work. Only an explicit billing signal produces a
terminal skip.

## Quick start

```python
from billing_resilience import (
    AuditStore,
    Step,
    WorkflowRunner,
    WorkflowStore,
)

store = WorkflowStore("var/billing.db")
runner = WorkflowRunner(store)

def charge_invoice(ctx):
    # Call your billing provider here. Raise its normal exception on failure.
    ...

def send_receipt(ctx):
    ...

result = runner.run(
    operation_id="invoice-2026-0001",
    steps=[
        Step("charge", charge_invoice),
        Step("receipt", send_receipt),
    ],
)
print(result.completed, result.skipped, result.executed)
store.close()
```

If `charge_invoice` raises a billing error (HTTP 402, a known billing code, or
a known billing message), the runner writes a `SKIPPED_BILLING` checkpoint and
continues with `send_receipt`. A `429/500/502/503/504` raises
`TransientStepError` and leaves the step `PENDING` for a later retry. Any other
exception is recorded as `FAILED` and re-raised unchanged.

## Classification rules

Precedence, highest first:

1. **BILLING_TERMINAL** — HTTP 402, one of the billing error codes
   (`billing_hard_limit_reached`, `insufficient_quota`,
   `credit_balance_exhausted`, `account_locked_billing`, `payment_required`,
   `spending_limit_exceeded`), or a billing message fragment
   (`account is locked due to a billing issue`,
   `recent account payments have failed`,
   `spending limit needs to be increased`).
2. **TRANSIENT** — HTTP 429, 500, 502, 503 or 504. Retryable, never skipped.
3. **NON_BILLING** — everything else, including unknown codes and malformed
   status values. Not retryable by this package.

`Classification` is a frozen dataclass. When routing conflicts, billing wins
over transient so a terminal account problem is never retried.

## Audit ledger

Each row contains:

* `id` — UUID v4;
* `occurred_at` — UTC ISO-8601 with microseconds and `Z`;
* `operation_id`, `step_index`, `event_type`;
* `error_class`, `error_code`, `http_status`;
* `sanitized_context` — canonically serialized JSON;
* `checksum` — SHA-256 over canonical sorted JSON of every other field.

Context keys whose names contain `token`, `secret`, `password`, `email`, `card`
or `ssn` (case-insensitive) are replaced with `[REDACTED]`. Nested maps and
lists are traversed. Non-JSON values are converted to strings.

SQLite triggers reject `UPDATE` and `DELETE` on `audit_events`; tests prove
rejection over a second connection. The PostgreSQL policy additionally revokes
those privileges from the application role and rejects `TRUNCATE`.

Checksums are verified with `store.verify_checksums()`. A mismatch is an
integrity incident: halt the workflow and preserve the database.

## State machine

| From | Event | To | Cursor |
| --- | --- | --- | --- |
| new | checkpoint before action | `RUNNING` | unchanged |
| `RUNNING` | action succeeds | `COMPLETED` | `index + 1` |
| `RUNNING` | billing terminal | `SKIPPED_BILLING` | `index + 1` |
| `RUNNING` | transient | `PENDING` | unchanged |
| `RUNNING` | non-billing | `FAILED` | unchanged |
| terminal | replay observed | unchanged | `index + 1` |

State changes, audit appends and cursor movement are one SQLite transaction.
A crash after `RUNNING` but before the action leaves a durable checkpoint; the
next `run()` resumes at that step. A crash after an external side effect but
before `COMPLETED` can re-invoke the action, so **actions must be idempotent
with respect to their own external effects**. Supply the operation key to the
downstream system where possible.

## Idempotency key

`f"{operation_id}:{step_id}:v{step_version}"`

Changing `step_id` or `version` creates a new identity. A `COMPLETED` or
`SKIPPED_BILLING` key is never executed again, even if the cursor is rewound
for a replay; a `STEP_REPLAYED` audit row is written instead. A `FAILED` key is
halted, not retried automatically. `RUNNING` and `PENDING` keys may be retried.

## Exactly-once external effects

The runner guarantees **at-most-once execution of a step within a single
process lifetime after a COMPLETED checkpoint**, and **at-least-once across
crash recovery**. It does not provide distributed exactly-once delivery: if
the process dies after the external side effect succeeds but before the
COMPLETED checkpoint commits, the action is invoked again on resume.

The caller must make every external effect idempotent using the documented
key `operation_id:step_id:vN`. Send that key to the downstream API and require
the downstream system to de-duplicate it.

For a transactional hand-off, use the opt-in outbox:

```python
from billing_resilience import Step, WorkflowRunner
from billing_resilience.outbox import Outbox, OutboxIntent

outbox = Outbox(store)
runner = WorkflowRunner(store, outbox=outbox)

def charge(ctx):
    return OutboxIntent({"invoice": "INV-1", "amount": 125})

runner.run("invoice-1", [Step("charge", charge)])
outbox.drain(lambda payload, key: provider.charge(payload, idempotency_key=key))
```

The checkpoint and the outbox row commit in one SQLite transaction. `drain()`
marks a row `APPLIED` only after the external call returns. A crash between
the call and that mark leaves the row `PENDING`; the next drain retries with
the same key, so the downstream API must de-duplicate. The outbox is opt-in
and does not change the default runner behaviour.

## PostgreSQL adapter

Install the optional driver and use the shipped schema and policy:

```bash
pip install 'billing-resilience[postgres]'
psql "$ADMIN_DSN" -v ON_ERROR_STOP=1 -f deploy/migrations/001_init.sql
psql "$ADMIN_DSN" -v ON_ERROR_STOP=1 -f deploy/policy/audit_immutable.sql
```

```python
from billing_resilience.pg_store import PgWorkflowStore

store = PgWorkflowStore("postgresql://billing_resilience_app:...@db/app")
```

`PgWorkflowStore` is the non-owner application-role adapter. It preserves the
SQLite semantics: append-only audit, canonical checksum, redaction,
atomic checkpoint + audit + cursor transaction, and the same idempotency key
format. The adapter does not create schema and requires the migration and
mutation-rejection policy to be applied first.

## Testing

CI on GitHub is currently blocked by an account billing lock (external).
`ci/run-all.sh` is the canonical gate; any runner that calls it produces
equivalent evidence.

```bash
bash ci/run-all.sh
python benchmarks/benchmark_billing_resilience.py
```

Release acceptance criteria are canonicalized in
`docs/billing-resilience/acceptance-criteria.md`. Money-moving consumers must
sign `docs/billing-resilience/downstream-integration-contract.md` before
`SKIP_MODE=enforce` is used in production.

The PostgreSQL suite skips cleanly unless both DSNs are set:

```bash
BILLING_RESILIENCE_PG_DSN='postgresql://billing_resilience_app:...@db/app' \
BILLING_RESILIENCE_PG_ADMIN_DSN='postgresql://owner:...@db/app' \
  python -m pytest tests/billing_resilience/test_pg_integration.py -q
```

The suite applies the migration and policy, grants mutation rights in the
disposable test database solely to prove the triggers fire, and checks that
the adapter rejects an owner/superuser connection.

## Deployment

See `runbooks/billing-resilience.md`. The reference container is
`deploy/Dockerfile`; run it with `--read-only` and a writable volume mounted
at `/var/lib/billing-resilience`.

## Boundaries

This package does not know how to call a billing vendor and does not schedule
retries. It classifies errors, persists decisions and enforces sequencing.
`WorkflowStore` is the default SQLite reference implementation;
`PgWorkflowStore` is the optional PostgreSQL adapter and requires the shipped
migration and policy. Neither store can make a non-idempotent downstream API
exactly-once; use the idempotency key or the transactional outbox.
