"""Tests for the OUTBOX_REQUIRED startup guard."""

from __future__ import annotations

import pytest

from billing_resilience import WorkflowRunner, WorkflowStore, WorkflowValidationError
from billing_resilience.outbox import Outbox


def test_required_outbox_rejects_missing_configuration(
    store: WorkflowStore, monkeypatch: pytest.MonkeyPatch
) -> None:
    monkeypatch.setenv("OUTBOX_REQUIRED", "true")
    with pytest.raises(WorkflowValidationError, match="OUTBOX_REQUIRED"):
        WorkflowRunner(store)


def test_default_is_permissive(
    store: WorkflowStore, monkeypatch: pytest.MonkeyPatch
) -> None:
    monkeypatch.delenv("OUTBOX_REQUIRED", raising=False)
    WorkflowRunner(store)


def test_required_outbox_accepts_configured_outbox(
    store: WorkflowStore, monkeypatch: pytest.MonkeyPatch
) -> None:
    monkeypatch.setenv("OUTBOX_REQUIRED", "1")
    WorkflowRunner(store, outbox=Outbox(store))
