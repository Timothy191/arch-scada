"""Tests for the opt-in feature flags and fail-closed skip modes."""

from __future__ import annotations

from typing import Any

import pytest

from billing_resilience import (
    AuditEventType,
    Step,
    StepState,
    WorkflowHaltedError,
    WorkflowRunner,
    WorkflowStore,
)


class BillingError(Exception):
    def __init__(self, message: str = "billing failure") -> None:
        super().__init__(message)
        self.status_code = 402


def _billing_step() -> Step:
    def action(ctx: Any) -> None:
        raise BillingError()

    return Step("charge", action)


@pytest.mark.parametrize("mode", ["off", "shadow"])
def test_non_enforce_halts_instead_of_skipping(
    store: WorkflowStore, monkeypatch: pytest.MonkeyPatch, mode: str
) -> None:
    monkeypatch.setenv("SKIP_MODE", mode)
    with pytest.raises(WorkflowHaltedError):
        WorkflowRunner(store).run(f"op-{mode}", [_billing_step()])
    run = store.get_step_run(f"op-{mode}", "charge", 1)
    assert run is not None
    assert run.state is StepState.FAILED
    events = [e.event_type for e in store.iter_events(f"op-{mode}")]
    assert AuditEventType.STEP_SKIPPED_BILLING.value not in events
    assert AuditEventType.STEP_FAILED.value in events


def test_default_mode_preserves_enforce(
    store: WorkflowStore, monkeypatch: pytest.MonkeyPatch
) -> None:
    monkeypatch.delenv("SKIP_MODE", raising=False)
    result = WorkflowRunner(store).run("op-enforce", [_billing_step()])
    assert result.skipped == ("charge",)
    assert (
        store.get_step_run("op-enforce", "charge", 1).state is StepState.SKIPPED_BILLING
    )


def test_invalid_mode_refuses_to_start(
    store: WorkflowStore, monkeypatch: pytest.MonkeyPatch
) -> None:
    monkeypatch.setenv("SKIP_MODE", "sometimes")
    with pytest.raises(ValueError, match="invalid SKIP_MODE"):
        WorkflowRunner(store)
