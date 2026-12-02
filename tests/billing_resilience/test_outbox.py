"""Transactional outbox tests: atomic checkpoint, idempotent drain, crash."""

from __future__ import annotations

from pathlib import Path
from typing import Any

import pytest

from billing_resilience import Step, WorkflowRunner, WorkflowStore
from billing_resilience.outbox import Outbox, OutboxIntent, OutboxState


def _completed_with_effect(
    store: WorkflowStore,
    outbox: Outbox,
    *,
    key: str = "op-charge:charge:v1",
) -> None:
    def action(ctx: Any) -> OutboxIntent:
        return OutboxIntent({"amount": 125, "currency": "USD"})

    WorkflowRunner(store, outbox=outbox).run("op-charge", [Step("charge", action)])


def test_outbox_row_written_atomically_with_checkpoint(tmp_path: Path) -> None:
    store = WorkflowStore(tmp_path / "state.db")
    outbox = Outbox(store)
    try:
        _completed_with_effect(store, outbox)
        record = outbox.get("op-charge:charge:v1")
        assert record is not None
        assert record.state is OutboxState.PENDING
        assert record.payload == {"amount": 125, "currency": "USD"}
        assert store.get_step_run("op-charge", "charge", 1).state.value == "COMPLETED"  # type: ignore[union-attr]
    finally:
        store.close()


def test_outbox_serialization_failure_rolls_back_completion(tmp_path: Path) -> None:
    store = WorkflowStore(tmp_path / "state.db")
    outbox = Outbox(store)
    try:

        def action(ctx: Any) -> OutboxIntent:
            return OutboxIntent({"not_json": object()})

        with pytest.raises(TypeError):
            WorkflowRunner(store, outbox=outbox).run(
                "op-rollback", [Step("charge", action)]
            )
        run = store.get_step_run("op-rollback", "charge", 1)
        assert run is not None
        assert run.state.value == "RUNNING"
        assert outbox.get("op-rollback:charge:v1") is None
    finally:
        store.close()


def test_drain_is_idempotent(tmp_path: Path) -> None:
    store = WorkflowStore(tmp_path / "state.db")
    outbox = Outbox(store)
    applied: list[str] = []
    try:
        _completed_with_effect(store, outbox)
        assert outbox.drain(lambda payload, key: applied.append(key)) == 1
        assert outbox.drain(lambda payload, key: applied.append(key)) == 0
        record = outbox.get("op-charge:charge:v1")
        assert record is not None
        assert record.state is OutboxState.APPLIED
        assert record.attempts == 1
        assert applied == ["op-charge:charge:v1"]
    finally:
        store.close()


def test_crash_mid_drain_does_not_double_apply(tmp_path: Path) -> None:
    store = WorkflowStore(tmp_path / "state.db")
    outbox = Outbox(store)
    calls: list[str] = []
    logical_effects: set[str] = set()
    fail_once = True
    try:
        _completed_with_effect(store, outbox)

        def apply(payload: dict[str, Any], key: str) -> None:
            nonlocal fail_once
            calls.append(key)
            logical_effects.add(key)  # downstream idempotency on the stable key
            if fail_once:
                fail_once = False
                raise RuntimeError("simulated crash after external apply")

        with pytest.raises(RuntimeError):
            outbox.drain(apply)
        pending = outbox.get("op-charge:charge:v1")
        assert pending is not None
        assert pending.state is OutboxState.PENDING
        assert pending.attempts == 1

        assert outbox.drain(apply) == 1
        record = outbox.get("op-charge:charge:v1")
        assert record is not None
        assert record.state is OutboxState.APPLIED
        assert record.attempts == 2
        assert len(calls) == 2
        assert logical_effects == {"op-charge:charge:v1"}
    finally:
        store.close()
