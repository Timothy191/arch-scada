"""Opt-in transactional outbox for exactly-once external effects.

The workflow runner guarantees at-most-once execution of a step within one
process lifetime after a COMPLETED checkpoint, and at-least-once across crash
recovery. This helper closes the remaining gap for external effects:

1. The business writes an `OutboxIntent` from a step action.
2. The store commits the step checkpoint and the outbox row in one SQLite
   transaction.
3. A separate drain calls the external API with the stable idempotency key and
   marks the row APPLIED only after the call succeeds.

A crash after the external call but before the APPLIED update causes a retry
with the same key. The downstream API must de-duplicate that key; this module
does not claim distributed two-phase commit.
"""

from __future__ import annotations

import json
from collections.abc import Callable, Mapping
from dataclasses import dataclass
from enum import StrEnum
from types import MappingProxyType
from typing import Any

from .store import WorkflowStore


class OutboxState(StrEnum):
    """Delivery state of one intended external effect."""

    PENDING = "PENDING"
    APPLIED = "APPLIED"


@dataclass(frozen=True, slots=True)
class OutboxIntent:
    """Value returned by a step action to enqueue an external effect."""

    payload: Mapping[str, Any]

    def __post_init__(self) -> None:
        if not isinstance(self.payload, Mapping):
            raise TypeError("outbox payload must be a mapping")
        object.__setattr__(self, "payload", MappingProxyType(dict(self.payload)))


@dataclass(frozen=True, slots=True)
class OutboxRecord:
    """Persisted outbox row."""

    idempotency_key: str
    operation_id: str
    step_id: str
    step_version: int
    payload: Mapping[str, Any]
    state: OutboxState
    attempts: int
    created_at: str
    applied_at: str | None
    last_error: str | None


ApplyEffect = Callable[[Mapping[str, Any], str], Any]


class Outbox:
    """Transactional outbox bound to one :class:`WorkflowStore`."""

    def __init__(self, store: WorkflowStore) -> None:
        if not isinstance(store, WorkflowStore):
            raise TypeError("outbox requires a WorkflowStore")
        self._store = store

    @property
    def store(self) -> WorkflowStore:
        """The store whose checkpoint and outbox rows share a transaction."""
        return self._store

    def complete_step(
        self,
        *,
        operation_id: str,
        step_index: int,
        step_id: str,
        step_version: int,
        attempt: int,
        payload: Mapping[str, Any],
        context: Mapping[str, Any] | None = None,
    ) -> None:
        """Commit COMPLETED plus the outbox row in one transaction.

        This is the explicit API for callers that are not using
        `WorkflowRunner`. It performs the same terminal transition as
        `WorkflowStore.mark_completed` and cannot leave an outbox row without
        the corresponding checkpoint.
        """
        if not isinstance(payload, Mapping):
            raise TypeError("payload must be a mapping")
        self._store.mark_completed(
            operation_id=operation_id,
            step_index=step_index,
            step_id=step_id,
            step_version=step_version,
            attempt=attempt,
            context=context,
            outbox_effect=payload,
        )

    def get(self, idempotency_key: str) -> OutboxRecord | None:
        """Return one outbox row, or None when the key has no effect."""
        with self._store._lock:
            row = self._store._conn.execute(
                "SELECT * FROM outbox_effects WHERE idempotency_key = ?",
                (idempotency_key,),
            ).fetchone()
        return None if row is None else self._row_to_record(row)

    def pending(self, *, limit: int = 100) -> tuple[OutboxRecord, ...]:
        """Return pending effects in creation order."""
        if limit < 1:
            raise ValueError("limit must be >= 1")
        with self._store._lock:
            rows = self._store._conn.execute(
                "SELECT * FROM outbox_effects WHERE state = 'PENDING' "
                "ORDER BY created_at, idempotency_key LIMIT ?",
                (limit,),
            ).fetchall()
        return tuple(self._row_to_record(row) for row in rows)

    def drain(self, apply: ApplyEffect, *, limit: int = 100) -> int:
        """Apply pending effects once, returning the number marked APPLIED.

        `apply(payload, idempotency_key)` must be idempotent on the key. The
        row is marked APPLIED only after `apply` returns. If it raises, the
        row remains PENDING, attempts increments, and the exception propagates
        so the scheduler can retry. Run a single drainer per store; the store
        lock serializes this process, not multiple processes.
        """
        if not callable(apply):
            raise TypeError("apply must be callable")
        applied = 0
        with self._store._lock:
            rows = self._store._conn.execute(
                "SELECT * FROM outbox_effects WHERE state = 'PENDING' "
                "ORDER BY created_at, idempotency_key LIMIT ?",
                (limit,),
            ).fetchall()
            for row in rows:
                key = row["idempotency_key"]
                self._store._conn.execute(
                    "UPDATE outbox_effects SET attempts = attempts + 1 "
                    "WHERE idempotency_key = ? AND state = 'PENDING'",
                    (key,),
                )
                try:
                    payload = json.loads(row["payload"])
                    if not isinstance(payload, dict):
                        raise TypeError("stored outbox payload is not a JSON object")
                    apply(payload, key)
                except BaseException as exc:
                    self._store._conn.execute(
                        "UPDATE outbox_effects SET last_error = ? "
                        "WHERE idempotency_key = ? AND state = 'PENDING'",
                        (str(exc)[:2000], key),
                    )
                    raise
                self._store._conn.execute(
                    "UPDATE outbox_effects SET state = 'APPLIED', "
                    "applied_at = ?, last_error = NULL "
                    "WHERE idempotency_key = ? AND state = 'PENDING'",
                    (self._clock(), key),
                )
                applied += 1
        return applied

    def _clock(self) -> str:
        from ._canonical import utc_now_iso

        return utc_now_iso()

    @staticmethod
    def _row_to_record(row: Any) -> OutboxRecord:
        payload = json.loads(row["payload"])
        if not isinstance(payload, dict):
            raise TypeError("stored outbox payload is not a JSON object")
        return OutboxRecord(
            idempotency_key=row["idempotency_key"],
            operation_id=row["operation_id"],
            step_id=row["step_id"],
            step_version=row["step_version"],
            payload=payload,
            state=OutboxState(row["state"]),
            attempts=row["attempts"],
            created_at=row["created_at"],
            applied_at=row["applied_at"],
            last_error=row["last_error"],
        )
