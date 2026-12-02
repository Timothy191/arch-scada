# Billing Resilience Downstream Integration Contract

**Status: UNSIGNED.** No money-moving consumer has signed this contract.
Release gating must treat the contract as unsigned until the block below is
completed.

## Guarantee

billing_resilience provides:

- at-most-once invocation of a step action within one process lifetime after a
  COMPLETED checkpoint;
- at-least-once delivery of an external effect across crash recovery and outbox
  drain;
- a stable idempotency key: operation_id:step_id:vN.

It does **not** provide distributed exactly-once delivery.

## Crash window

If the process dies after the downstream API commits an effect but before the
local outbox row is marked APPLIED, the effect is retried with the same key.
The consumer must treat that retry as a duplicate, not as a second charge.

## Mandatory consumer requirements

1. Maintain a persistent dedup table keyed by operation_id:step_id:vN.
2. Check the dedup table **before** any side effect.
3. Insert the dedup record and apply the side effect atomically where the
   downstream store supports it; otherwise use an idempotent state transition
   that is safe to repeat.
4. Enforce monotonic state: an applied key cannot move backward to pending,
   and a terminal key cannot be applied again.
5. Return the original result for a duplicate key so the caller can mark the
   outbox row APPLIED.
6. Do not use a random request ID, timestamp, or retry counter as the dedup
   key.

Reference implementation:

    def apply_effect(payload: dict, key: str) -> None:
        with db.transaction():
            if db.exists("dedup", key):
                return db.result_for("dedup", key)
            result = provider.charge(payload, idempotency_key=key)
            db.insert("dedup", key=key, result=result)
            return result

## Enforcement

Set OUTBOX_REQUIRED=true in production to make WorkflowRunner refuse to
start without a configured outbox. The default is permissive for compatibility.
Tests: tests/billing_resilience/test_outbox_guard.py.

## Consumer sign-off

| Field | Value |
|---|---|
| Consumer owner | ____________________ |
| Service / system | ____________________ |
| Date (UTC) | ____________________ |
| Dedup mechanism | ____________________ |
| Failure/retry runbook link | ____________________ |
| Signature | ____________________ |

Signing this block attests that the consumer implements all six mandatory
requirements and accepts the at-least-once boundary.
