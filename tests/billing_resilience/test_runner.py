"""C3/C4 acceptance tests: skip, halt, retry and crash-safe replay."""

from __future__ import annotations

from typing import Any

import pytest

from billing_resilience import (
    AuditEventType,
    AuditWriteError,
    ErrorClass,
    StateCorruptionError,
    Step,
    StepState,
    TransientStepError,
    WorkflowHaltedError,
    WorkflowRunner,
    WorkflowStore,
    WorkflowValidationError,
    classify_error,
)


class BillingError(Exception):
    """Test double carrying the attributes real SDK errors expose."""

    def __init__(
        self,
        message: str = "billing failure",
        *,
        status_code: int | None = None,
        error_code: str | None = None,
    ) -> None:
        super().__init__(message)
        self.status_code = status_code
        self.error_code = error_code


class SimulatedCrash(BaseException):
    """Represents process death between checkpoint and side effect."""


def _types(store: WorkflowStore, operation_id: str) -> list[str]:
    return [event.event_type for event in store.iter_events(operation_id)]


def _event(store: WorkflowStore, operation_id: str, event_type: str):
    matches = [e for e in store.iter_events(operation_id) if e.event_type == event_type]
    assert matches, f"missing {event_type} in {_types(store, operation_id)}"
    return matches[-1]


def _rewind(store: WorkflowStore, operation_id: str) -> None:
    """Test-only cursor rewind, emulating a replay requested from the top."""
    with store._lock:
        store._conn.execute(
            "UPDATE workflow_cursors SET next_step_index = 0 WHERE operation_id = ?",
            (operation_id,),
        )


def test_http_402_is_skipped_and_next_step_runs(store: WorkflowStore) -> None:
    calls: list[str] = []

    def charge(ctx: Any) -> None:
        calls.append("charge")
        raise BillingError(status_code=402)

    def notify(ctx: Any) -> None:
        calls.append("notify")

    result = WorkflowRunner(store).run(
        "op-402",
        [Step("charge", charge), Step("notify", notify)],
    )
    assert calls == ["charge", "notify"]
    assert result.skipped == ("charge",)
    assert result.completed == ("notify",)
    assert result.executed == ("notify",)
    run = store.get_step_run("op-402", "charge", 1)
    assert run is not None and run.state is StepState.SKIPPED_BILLING
    assert run.attempts == 1
    event = _event(store, "op-402", AuditEventType.STEP_SKIPPED_BILLING.value)
    assert event.error_class == ErrorClass.BILLING_TERMINAL.value
    assert event.http_status == 402
    assert event.occurred_at.endswith("Z")


def test_insufficient_quota_is_skipped(store: WorkflowStore) -> None:
    def charge(ctx: Any) -> None:
        raise BillingError(error_code="insufficient_quota")

    def audit(ctx: Any) -> None:
        return None

    result = WorkflowRunner(store).run(
        "op-quota", [Step("charge", charge), Step("audit", audit)]
    )
    assert result.skipped == ("charge",)
    assert result.completed == ("audit",)
    event = _event(store, "op-quota", AuditEventType.STEP_SKIPPED_BILLING.value)
    assert event.error_code == "insufficient_quota"
    assert event.error_class == "BILLING_TERMINAL"


def test_billing_hard_limit_is_skipped(store: WorkflowStore) -> None:
    def charge(ctx: Any) -> None:
        raise BillingError(error_code="billing_hard_limit_reached")

    result = WorkflowRunner(store).run("op-hard", [Step("charge", charge)])
    assert result.skipped == ("charge",)
    assert store.get_step_run("op-hard", "charge", 1).state is StepState.SKIPPED_BILLING


def test_billing_message_is_skipped(store: WorkflowStore) -> None:
    def charge(ctx: Any) -> None:
        raise BillingError("The account is locked due to a billing issue.")

    result = WorkflowRunner(store).run("op-msg", [Step("charge", charge)])
    assert result.skipped == ("charge",)
    event = _event(store, "op-msg", AuditEventType.STEP_SKIPPED_BILLING.value)
    assert event.error_class == "BILLING_TERMINAL"


def test_unknown_code_is_non_billing_and_halts(store: WorkflowStore) -> None:
    calls: list[str] = []

    def first(ctx: Any) -> None:
        calls.append("first")
        raise BillingError(
            "vendor returned an unknown reason", error_code="mystery_code"
        )

    def second(ctx: Any) -> None:
        calls.append("second")

    with pytest.raises(BillingError):
        WorkflowRunner(store).run(
            "op-unknown", [Step("first", first), Step("second", second)]
        )
    assert calls == ["first"]
    run = store.get_step_run("op-unknown", "first", 1)
    assert run is not None and run.state is StepState.FAILED
    assert store.get_cursor("op-unknown") == 0
    event = _event(store, "op-unknown", AuditEventType.STEP_FAILED.value)
    assert event.error_class == "NON_BILLING"
    assert event.error_code == "mystery_code"


def test_http_429_is_retryable_and_not_skipped(store: WorkflowStore) -> None:
    attempts: list[int] = []
    should_fail = True

    def charge(ctx: Any) -> None:
        nonlocal should_fail
        attempts.append(ctx.attempt)
        if should_fail:
            raise BillingError(status_code=429)

    step = Step("charge", charge)
    with pytest.raises(TransientStepError) as caught:
        WorkflowRunner(store).run("op-429", [step])
    assert caught.value.retryable is True
    assert caught.value.classification.error_class is ErrorClass.TRANSIENT
    run = store.get_step_run("op-429", "charge", 1)
    assert run is not None and run.state is StepState.PENDING
    assert store.get_cursor("op-429") == 0

    should_fail = False
    result = WorkflowRunner(store).run("op-429", [step])
    assert result.completed == ("charge",)
    assert attempts == [1, 2]
    run = store.get_step_run("op-429", "charge", 1)
    assert run is not None and run.state is StepState.COMPLETED
    assert run.attempts == 2


def test_http_503_is_transient(store: WorkflowStore) -> None:
    def fetch(ctx: Any) -> None:
        raise BillingError(status_code=503)

    with pytest.raises(TransientStepError):
        WorkflowRunner(store).run("op-503", [Step("fetch", fetch)])
    assert store.get_step_run("op-503", "fetch", 1).state is StepState.PENDING


def test_non_billing_failure_halts_and_is_not_retried(store: WorkflowStore) -> None:
    calls: list[str] = []

    def first(ctx: Any) -> None:
        calls.append("first")
        raise ValueError("bad payload")

    def second(ctx: Any) -> None:
        calls.append("second")

    runner = WorkflowRunner(store)
    with pytest.raises(ValueError, match="bad payload"):
        runner.run("op-halt", [Step("first", first), Step("second", second)])
    assert calls == ["first"]
    assert store.get_step_run("op-halt", "first", 1).state is StepState.FAILED
    with pytest.raises(WorkflowHaltedError):
        runner.run("op-halt", [Step("first", first), Step("second", second)])
    assert calls == ["first"]


def test_completed_key_is_never_replayed(store: WorkflowStore) -> None:
    calls: list[str] = []
    steps = [
        Step("one", lambda ctx: calls.append("one")),
        Step("two", lambda ctx: calls.append("two")),
    ]
    runner = WorkflowRunner(store)
    runner.run("op-replay", steps)
    assert calls == ["one", "two"]
    _rewind(store, "op-replay")
    result = runner.run("op-replay", steps)
    assert calls == ["one", "two"]
    assert result.executed == ()
    assert result.replayed == ("one", "two")
    replay_events = [
        e
        for e in store.iter_events("op-replay")
        if e.event_type == AuditEventType.STEP_REPLAYED.value
    ]
    assert len(replay_events) == 2
    assert store.verify_checksums().valid is True


def test_skipped_key_is_never_replayed(store: WorkflowStore) -> None:
    calls: list[str] = []

    def charge(ctx: Any) -> None:
        calls.append("charge")
        raise BillingError(status_code=402)

    def follow(ctx: Any) -> None:
        calls.append("follow")

    steps = [Step("charge", charge), Step("follow", follow)]
    runner = WorkflowRunner(store)
    result = runner.run("op-skip-replay", steps)
    assert result.skipped == ("charge",)
    assert calls == ["charge", "follow"]
    _rewind(store, "op-skip-replay")
    result = runner.run("op-skip-replay", steps)
    assert calls == ["charge", "follow"]
    assert result.executed == ()
    assert result.replayed == ("charge", "follow")
    assert (
        store.get_step_run("op-skip-replay", "charge", 1).state
        is StepState.SKIPPED_BILLING
    )


def test_crash_leaves_running_checkpoint_and_resumes(store: WorkflowStore) -> None:
    calls: list[int] = []
    first_attempt = True

    def action(ctx: Any) -> None:
        nonlocal first_attempt
        if first_attempt:
            first_attempt = False
            raise SimulatedCrash()
        calls.append(ctx.attempt)

    steps = [Step("work", action)]
    runner = WorkflowRunner(store)
    with pytest.raises(SimulatedCrash):
        runner.run("op-crash", steps)
    run = store.get_step_run("op-crash", "work", 1)
    assert run is not None and run.state is StepState.RUNNING
    assert store.get_cursor("op-crash") == 0

    result = runner.run("op-crash", steps)
    assert result.completed == ("work",)
    assert calls == [2]
    assert runner.run("op-crash", steps).already_completed is True
    assert calls == [2]


def test_pii_is_redacted_in_audit_context(store: WorkflowStore) -> None:
    metadata = {
        "api_token": "tok_live_123",
        "user_email": "operator@example.com",
        "nested": {"card_number": "4111111111111111"},
        "safe": "visible",
    }

    def charge(ctx: Any) -> None:
        raise BillingError(status_code=402)

    WorkflowRunner(store).run("op-pii", [Step("charge", charge, metadata=metadata)])
    event = _event(store, "op-pii", AuditEventType.STEP_SKIPPED_BILLING.value)
    assert event.sanitized_context["api_token"] == "[REDACTED]"
    assert event.sanitized_context["user_email"] == "[REDACTED]"
    assert event.sanitized_context["nested"]["card_number"] == "[REDACTED]"
    assert event.sanitized_context["safe"] == "visible"
    assert "tok_live_123" not in str(event.sanitized_context)
    assert "operator@example.com" not in str(event.sanitized_context)


def test_idempotency_key_is_stable_and_versioned(store: WorkflowStore) -> None:
    asserted: list[str] = []

    def action(ctx: Any) -> None:
        asserted.append(ctx.idempotency_key)

    WorkflowRunner(store).run("op-key", [Step("step", action, version=2)])
    assert WorkflowStore.make_key("op-key", "step", 2) == "op-key:step:v2"
    assert asserted == ["op-key:step:v2"]
    assert classify_error(http_status=400).error_class is ErrorClass.NON_BILLING


def test_validation_rejects_duplicate_and_empty_workflows(store: WorkflowStore) -> None:
    runner = WorkflowRunner(store)
    with pytest.raises(WorkflowValidationError, match="non-empty sequence"):
        runner.run("op-empty", [])
    with pytest.raises(WorkflowValidationError, match="duplicate"):
        runner.run(
            "op-dup",
            [Step("same", lambda ctx: None), Step("same", lambda ctx: None)],
        )


def test_cursor_beyond_workflow_is_corruption(store: WorkflowStore) -> None:
    with store._lock:
        store._conn.execute(
            "INSERT INTO workflow_cursors (operation_id, next_step_index, updated_at) VALUES (?, 9, ?)",
            ("op-corrupt", "2026-01-01T00:00:00.000000Z"),
        )
    with pytest.raises(StateCorruptionError, match="exceeds workflow"):
        WorkflowRunner(store).run("op-corrupt", [Step("one", lambda ctx: None)])


def test_audit_failure_rolls_back_completion(store: WorkflowStore) -> None:
    def action(ctx: Any) -> None:
        return None

    with store._lock:
        store._conn.execute(
            "CREATE TRIGGER test_fail_audit BEFORE INSERT ON audit_events "
            "WHEN NEW.event_type = 'STEP_COMPLETED' "
            "BEGIN SELECT RAISE(ABORT, 'simulated audit outage'); END"
        )
    with pytest.raises(AuditWriteError):
        WorkflowRunner(store).run("op-audit-fail", [Step("one", action)])
    run = store.get_step_run("op-audit-fail", "one", 1)
    assert run is not None and run.state is StepState.RUNNING
    assert store.get_cursor("op-audit-fail") == 0
