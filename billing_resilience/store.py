"""C3/C4 persistence: atomic checkpoints and idempotent step state."""

from __future__ import annotations

import sqlite3
from collections.abc import Mapping
from dataclasses import dataclass
from enum import StrEnum
from pathlib import Path
from typing import Any

from ._canonical import canonical_json, utc_now_iso
from .audit import AuditEventType, AuditStore
from .classifier import Classification
from .errors import StateCorruptionError, StateStoreError, WorkflowValidationError


class StepState(StrEnum):
    """Every legal state of one workflow step."""

    PENDING = "PENDING"
    RUNNING = "RUNNING"
    COMPLETED = "COMPLETED"
    SKIPPED_BILLING = "SKIPPED_BILLING"
    FAILED = "FAILED"


TERMINAL_STATES = frozenset({StepState.COMPLETED, StepState.SKIPPED_BILLING})


@dataclass(frozen=True, slots=True)
class StepRun:
    """Persisted snapshot of one idempotency key."""

    key: str
    operation_id: str
    step_id: str
    step_version: int
    state: StepState
    attempts: int
    updated_at: str
    error_class: str | None
    error_code: str | None


_WORKFLOW_SCHEMA = """
    CREATE TABLE IF NOT EXISTS workflow_cursors (
        operation_id TEXT PRIMARY KEY,
        next_step_index INTEGER NOT NULL CHECK (next_step_index >= 0),
        updated_at TEXT NOT NULL
    );
    CREATE TABLE IF NOT EXISTS step_runs (
        key TEXT PRIMARY KEY,
        operation_id TEXT NOT NULL,
        step_id TEXT NOT NULL,
        step_version INTEGER NOT NULL CHECK (step_version >= 1),
        state TEXT NOT NULL CHECK (
            state IN ('PENDING','RUNNING','COMPLETED','SKIPPED_BILLING','FAILED')
        ),
        attempts INTEGER NOT NULL DEFAULT 0 CHECK (attempts >= 0),
        updated_at TEXT NOT NULL,
        error_class TEXT,
        error_code TEXT,
        UNIQUE (operation_id, step_id, step_version)
    );
    CREATE INDEX IF NOT EXISTS idx_step_runs_operation
        ON step_runs (operation_id, state);
    CREATE TABLE IF NOT EXISTS outbox_effects (
        idempotency_key TEXT PRIMARY KEY,
        operation_id TEXT NOT NULL,
        step_id TEXT NOT NULL,
        step_version INTEGER NOT NULL CHECK (step_version >= 1),
        payload TEXT NOT NULL,
        state TEXT NOT NULL CHECK (state IN ('PENDING','APPLIED')),
        attempts INTEGER NOT NULL DEFAULT 0 CHECK (attempts >= 0),
        created_at TEXT NOT NULL,
        applied_at TEXT,
        last_error TEXT
    );
    CREATE INDEX IF NOT EXISTS idx_outbox_pending
        ON outbox_effects (state, created_at);
    """


class WorkflowStore(AuditStore):
    """SQLite reference store for checkpoints plus the immutable audit ledger.

    Checkpoint changes and their audit rows are committed in one transaction.
    A crash therefore leaves either both effects or neither, and a RUNNING
    checkpoint is the durable signal from which the runner resumes.
    """

    def __init__(
        self,
        path: str | Path,
        *,
        synchronous: str = "FULL",
        clock: Any = None,
    ) -> None:
        """Open the state store and create both schemas idempotently."""
        super().__init__(path, synchronous=synchronous, clock=clock or utc_now_iso)
        try:
            with self._lock:
                self._conn.executescript(_WORKFLOW_SCHEMA)
        except BaseException:
            super().close()
            raise

    @staticmethod
    def make_key(operation_id: str, step_id: str, step_version: int) -> str:
        """Return the hard idempotency key ``operation:step:vN``.

        The key is deliberately derived only from stable identities, never
        from attempt number or wall-clock time.
        """
        if not isinstance(operation_id, str) or not operation_id.strip():
            raise WorkflowValidationError("operation_id must be a non-empty string")
        if not isinstance(step_id, str) or not step_id.strip():
            raise WorkflowValidationError("step_id must be a non-empty string")
        if (
            isinstance(step_version, bool)
            or not isinstance(step_version, int)
            or step_version < 1
        ):
            raise WorkflowValidationError("step_version must be an integer >= 1")
        return f"{operation_id}:{step_id}:v{step_version}"

    def get_cursor(self, operation_id: str) -> int:
        """Return the next unexecuted step index, or 0 for a new operation."""
        with self._lock:
            row = self._conn.execute(
                "SELECT next_step_index FROM workflow_cursors WHERE operation_id = ?",
                (operation_id,),
            ).fetchone()
        return 0 if row is None else int(row["next_step_index"])

    def get_step_run(
        self,
        operation_id: str,
        step_id: str,
        step_version: int,
    ) -> StepRun | None:
        """Look up one idempotency key, or None when it never started."""
        key = self.make_key(operation_id, step_id, step_version)
        with self._lock:
            row = self._conn.execute(
                "SELECT * FROM step_runs WHERE key = ?", (key,)
            ).fetchone()
        return None if row is None else self._row_to_run(row)

    def list_step_runs(self, operation_id: str) -> tuple[StepRun, ...]:
        """Return all persisted step runs for an operation, in key order."""
        with self._lock:
            rows = self._conn.execute(
                "SELECT * FROM step_runs WHERE operation_id = ? ORDER BY key",
                (operation_id,),
            ).fetchall()
        return tuple(self._row_to_run(row) for row in rows)

    @staticmethod
    def _row_to_run(row: sqlite3.Row) -> StepRun:
        return StepRun(
            key=row["key"],
            operation_id=row["operation_id"],
            step_id=row["step_id"],
            step_version=row["step_version"],
            state=StepState(row["state"]),
            attempts=row["attempts"],
            updated_at=row["updated_at"],
            error_class=row["error_class"],
            error_code=row["error_code"],
        )

    def mark_running(
        self,
        *,
        operation_id: str,
        step_index: int,
        step_id: str,
        step_version: int,
        context: Mapping[str, Any] | None = None,
    ) -> int:
        """Commit the pre-execution RUNNING checkpoint and return the attempt.

        Contract: the cursor is not advanced. If the process dies after this
        call, the next run resumes at this step and increments the attempt.
        Re-entering a COMPLETED, SKIPPED_BILLING or FAILED key raises
        StateCorruptionError rather than executing it again.
        """
        key = self.make_key(operation_id, step_id, step_version)
        with self._lock:
            try:
                self._begin()
                row = self._conn.execute(
                    "SELECT state, attempts FROM step_runs WHERE key = ?", (key,)
                ).fetchone()
                if row is not None and StepState(row["state"]) not in (
                    StepState.PENDING,
                    StepState.RUNNING,
                ):
                    raise StateCorruptionError(
                        f"refusing to run terminal step {key} in state {row['state']}"
                    )
                self._conn.execute(
                    "INSERT INTO workflow_cursors "
                    "(operation_id, next_step_index, updated_at) "
                    "VALUES (?, ?, ?) ON CONFLICT(operation_id) DO NOTHING",
                    (operation_id, 0, self._clock()),
                )
                now = self._clock()
                if row is None:
                    attempts = 1
                    self._conn.execute(
                        """
                        INSERT INTO step_runs (
                            key, operation_id, step_id, step_version, state,
                            attempts, updated_at
                        ) VALUES (?, ?, ?, ?, 'RUNNING', ?, ?)
                        """,
                        (key, operation_id, step_id, step_version, attempts, now),
                    )
                else:
                    attempts = int(row["attempts"]) + 1
                    self._conn.execute(
                        """
                        UPDATE step_runs
                        SET state = 'RUNNING', attempts = ?, updated_at = ?,
                            error_class = NULL, error_code = NULL
                        WHERE key = ?
                        """,
                        (attempts, now, key),
                    )
                event = self._new_event(
                    operation_id=operation_id,
                    step_index=step_index,
                    event_type=AuditEventType.STEP_RUNNING.value,
                    context=self._context(step_id, step_version, attempts, context),
                )
                self._insert(self._conn, event)
                self._commit()
                return attempts
            except BaseException:
                self._rollback()
                raise

    def mark_completed(
        self,
        *,
        operation_id: str,
        step_index: int,
        step_id: str,
        step_version: int,
        attempt: int,
        context: Mapping[str, Any] | None = None,
        outbox_effect: Mapping[str, Any] | None = None,
    ) -> None:
        """Commit COMPLETED and advance the cursor atomically.

        A completed key is terminal: replaying the operation never calls the
        step action again. When ``outbox_effect`` is supplied, the opt-in
        outbox row is inserted in this same transaction.
        """
        self._finish(
            operation_id=operation_id,
            step_index=step_index,
            step_id=step_id,
            step_version=step_version,
            attempt=attempt,
            new_state=StepState.COMPLETED,
            event_type=AuditEventType.STEP_COMPLETED.value,
            advance=True,
            context=context,
            outbox_effect=outbox_effect,
        )

    def mark_skipped_billing(
        self,
        *,
        operation_id: str,
        step_index: int,
        step_id: str,
        step_version: int,
        attempt: int,
        classification: Classification,
        context: Mapping[str, Any] | None = None,
    ) -> None:
        """Commit SKIPPED_BILLING with the classified error and advance.

        A skipped key is terminal and never retried automatically. The audit
        row carries the error class, code, HTTP status and sanitized context.
        """
        self._finish(
            operation_id=operation_id,
            step_index=step_index,
            step_id=step_id,
            step_version=step_version,
            attempt=attempt,
            new_state=StepState.SKIPPED_BILLING,
            event_type=AuditEventType.STEP_SKIPPED_BILLING.value,
            advance=True,
            classification=classification,
            context=context,
        )

    def mark_transient(
        self,
        *,
        operation_id: str,
        step_index: int,
        step_id: str,
        step_version: int,
        attempt: int,
        classification: Classification,
        context: Mapping[str, Any] | None = None,
    ) -> None:
        """Return the step to PENDING and keep the cursor for a caller retry.

        No automatic retry or skip occurs. The raised TransientStepError makes
        retryability explicit to the caller.
        """
        self._finish(
            operation_id=operation_id,
            step_index=step_index,
            step_id=step_id,
            step_version=step_version,
            attempt=attempt,
            new_state=StepState.PENDING,
            event_type=AuditEventType.STEP_TRANSIENT.value,
            advance=False,
            classification=classification,
            context=context,
        )

    def mark_failed(
        self,
        *,
        operation_id: str,
        step_index: int,
        step_id: str,
        step_version: int,
        attempt: int,
        classification: Classification,
        context: Mapping[str, Any] | None = None,
    ) -> None:
        """Commit FAILED without advancing; the workflow is halted.

        The audit row records the classification. Callers re-raise the
        original exception after this method returns.
        """
        self._finish(
            operation_id=operation_id,
            step_index=step_index,
            step_id=step_id,
            step_version=step_version,
            attempt=attempt,
            new_state=StepState.FAILED,
            event_type=AuditEventType.STEP_FAILED.value,
            advance=False,
            classification=classification,
            context=context,
        )

    def mark_replayed(
        self,
        *,
        operation_id: str,
        step_index: int,
        step_id: str,
        step_version: int,
        state: StepState,
        context: Mapping[str, Any] | None = None,
    ) -> None:
        """Audit a terminal key observed on replay and advance the cursor.

        The step action is not invoked. The existing state is kept unchanged;
        only the cursor and an immutable STEP_REPLAYED row are written.
        """
        if state not in TERMINAL_STATES:
            raise StateCorruptionError(f"cannot replay non-terminal state {state}")
        key = self.make_key(operation_id, step_id, step_version)
        with self._lock:
            try:
                self._begin()
                row = self._conn.execute(
                    "SELECT state FROM step_runs WHERE key = ?", (key,)
                ).fetchone()
                if row is None or StepState(row["state"]) not in TERMINAL_STATES:
                    raise StateCorruptionError(f"terminal state for {key} disappeared")
                event = self._new_event(
                    operation_id=operation_id,
                    step_index=step_index,
                    event_type=AuditEventType.STEP_REPLAYED.value,
                    context=self._context(step_id, step_version, None, context),
                )
                self._insert(self._conn, event)
                self._advance_cursor(self._conn, operation_id, step_index + 1)
                self._commit()
            except BaseException:
                self._rollback()
                raise

    def mark_workflow_completed(
        self,
        *,
        operation_id: str,
        total_steps: int,
        context: Mapping[str, Any] | None = None,
    ) -> None:
        """Move the cursor to the end and append a WORKFLOW_COMPLETED event.

        Idempotent: calling it again only advances a cursor that is behind and
        appends another completion observation for the audit trail.
        """
        with self._lock:
            try:
                self._begin()
                event = self._new_event(
                    operation_id=operation_id,
                    step_index=total_steps,
                    event_type=AuditEventType.WORKFLOW_COMPLETED.value,
                    context=context,
                )
                self._insert(self._conn, event)
                self._advance_cursor(self._conn, operation_id, total_steps)
                self._commit()
            except BaseException:
                self._rollback()
                raise

    def _finish(
        self,
        *,
        operation_id: str,
        step_index: int,
        step_id: str,
        step_version: int,
        attempt: int,
        new_state: StepState,
        event_type: str,
        advance: bool,
        classification: Classification | None = None,
        context: Mapping[str, Any] | None = None,
        outbox_effect: Mapping[str, Any] | None = None,
    ) -> None:
        if new_state not in (
            StepState.COMPLETED,
            StepState.SKIPPED_BILLING,
            StepState.PENDING,
            StepState.FAILED,
        ):
            raise ValueError(f"invalid transition target {new_state}")
        key = self.make_key(operation_id, step_id, step_version)
        error_class = classification.error_class.value if classification else None
        error_code = classification.code if classification else None
        http_status = classification.http_status if classification else None
        with self._lock:
            try:
                self._begin()
                row = self._conn.execute(
                    "SELECT state FROM step_runs WHERE key = ?", (key,)
                ).fetchone()
                if row is None or StepState(row["state"]) is not StepState.RUNNING:
                    current = None if row is None else row["state"]
                    raise StateCorruptionError(
                        f"cannot transition {key} from {current} to {new_state}"
                    )
                self._conn.execute(
                    """
                    UPDATE step_runs
                    SET state = ?, updated_at = ?, error_class = ?, error_code = ?
                    WHERE key = ?
                    """,
                    (new_state.value, self._clock(), error_class, error_code, key),
                )
                audit_context = self._context(
                    step_id,
                    step_version,
                    attempt,
                    context,
                    error_http_status=http_status,
                )
                event = self._new_event(
                    operation_id=operation_id,
                    step_index=step_index,
                    event_type=event_type,
                    error_class=error_class,
                    error_code=error_code,
                    http_status=http_status,
                    context=audit_context,
                )
                self._insert(self._conn, event)
                if outbox_effect is not None:
                    if not isinstance(outbox_effect, Mapping):
                        raise WorkflowValidationError("outbox_effect must be a mapping")
                    self._conn.execute(
                        """
                        INSERT INTO outbox_effects (
                            idempotency_key, operation_id, step_id, step_version,
                            payload, state, attempts, created_at
                        ) VALUES (?, ?, ?, ?, ?, 'PENDING', 0, ?)
                        ON CONFLICT(idempotency_key) DO NOTHING
                        """,
                        (
                            key,
                            operation_id,
                            step_id,
                            step_version,
                            canonical_json(dict(outbox_effect)),
                            self._clock(),
                        ),
                    )
                if advance:
                    self._advance_cursor(self._conn, operation_id, step_index + 1)
                self._commit()
            except BaseException:
                self._rollback()
                raise

    @staticmethod
    def _context(
        step_id: str,
        step_version: int,
        attempt: int | None,
        extra: Mapping[str, Any] | None,
        *,
        error_http_status: int | None = None,
    ) -> dict[str, Any]:
        context: dict[str, Any] = {
            "step_id": step_id,
            "step_version": step_version,
        }
        if attempt is not None:
            context["attempt"] = attempt
        if error_http_status is not None:
            context["http_status"] = error_http_status
        if extra:
            for key, value in extra.items():
                context.setdefault(str(key), value)
        return context

    def _begin(self) -> None:
        try:
            self._conn.execute("BEGIN IMMEDIATE")
        except sqlite3.Error as exc:
            raise StateStoreError(
                f"cannot begin checkpoint transaction: {exc}"
            ) from exc

    def _commit(self) -> None:
        try:
            self._conn.execute("COMMIT")
        except sqlite3.Error as exc:
            raise StateStoreError(f"cannot commit checkpoint: {exc}") from exc

    def _rollback(self) -> None:
        try:
            self._conn.execute("ROLLBACK")
        except sqlite3.Error:
            pass

    def _advance_cursor(
        self,
        conn: sqlite3.Connection,
        operation_id: str,
        next_step_index: int,
    ) -> None:
        conn.execute(
            "INSERT INTO workflow_cursors "
            "(operation_id, next_step_index, updated_at) "
            "VALUES (?, ?, ?) "
            "ON CONFLICT(operation_id) DO UPDATE SET "
            "next_step_index = MAX(workflow_cursors.next_step_index, excluded.next_step_index), "
            "updated_at = excluded.updated_at",
            (operation_id, next_step_index, self._clock()),
        )
