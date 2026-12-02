"""Shared fixtures for the billing resilience test suite."""

from __future__ import annotations

from collections.abc import Iterator
from pathlib import Path

import pytest

from billing_resilience import WorkflowStore


@pytest.fixture
def store(tmp_path: Path) -> Iterator[WorkflowStore]:
    """Provide a fresh file-backed store with production durability."""
    instance = WorkflowStore(tmp_path / "workflow.db", synchronous="FULL")
    try:
        yield instance
    finally:
        instance.close()
