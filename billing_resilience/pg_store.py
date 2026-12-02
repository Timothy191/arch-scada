"""C3/C4 PostgreSQL store: atomic checkpoints and idempotent step state."""

from __future__ import annotations

from collections.abc import Mapping
from typing import Any

from ._canonical import utc_now_iso
from .audit import AuditEventType
from .classifier import Classification
from .errors import AuditWriteError, StateCorruptionError, StateStoreError
from .pg_audit import PgAuditStore, _iso
from .store import TERMINAL_STATES, StepRun, StepState, WorkflowStore


class PgWorkflowStore(PgAuditStore):
    """PostgreSQL counterpart of :class:`WorkflowStore`.

    Audit rows, step checkpoints and cursor movement share one database
    transaction. The adapter does not create schema; apply
    `deploy/migrations/001_init.sql` and the immutable policy before opening
    it. It must connect as the non-owner application role.
    """

    make_key = staticmethod(WorkflowStore.make_key)

    def __init__(self, dsn: str, *, clock: Any = utc_now_iso) -> None:
        super().__init__(dsn, clock=clock)
        try:
            rows = self._conn.execute(
                """
                SELECT to_regclass('billing_resilience.step_runs') AS steps,
                       to_regclass('billing_resilience.workflow_cursors') AS cursors
                """
            ).fetchone()
            if rows is None or rows["steps"] is None or rows["cursors"] is None:
                self.close()
                raise StateStoreError(
                    "billing_resilience state tables are missing; apply the migration"
                )
        except StateStoreError:
            raise
        except Exception as exc:
            self.close()
            raise StateStoreError(
                f"cannot inspect PostgreSQL state schema: {exc}"
            ) from exc

    def get_cursor(self, operation_id: str) -> int:
        """Return the next unexecuted step index, or 0 for a new operation."""
        with self._lock:
            row = self._conn.execute(
                "SELECT next_step_index FROM billing_resilience.workflow_cursors "
                "WHERE operation_id = %s",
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
                "SELECT * FROM billing_resilience.step_runs WHERE key = %s", (key,)
            ).fetchone()
        return None if row is None else self._row_to_run(row)

    def list_step_runs(self, operation_id: str) -> tuple[StepRun, ...]:
        """Return all persisted step runs for an operation, in key order."""
        with self._lock:
            rows = self._conn.execute(
                "SELECT * FROM billing_resilience.step_runs "
                "WHERE operation_id = %s ORDER BY key",
                (operation_id,),
            ).fetchall()
        return tuple(self._row_to_run(row) for row in rows)

    @staticmethod
    def _row_to_run(row: Mapping[str, Any]) -> StepRun:
        return StepRun(
            key=row["key"],
            operation_id=row["operation_id"],
            step_id=row["step_id"],
            step_version=row["step_version"],
            state=StepState(row["state"]),
            attempts=row["attempts"],
            updated_at=_iso(row["updated_at"]),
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
        """Commit the pre-execution RUNNING checkpoint and return the attempt."""
        key = self.make_key(operation_id, step_id, step_version)
        try:
            with self._lock, self._conn.transaction():
                inserted = self._conn.execute(
                    """
                    INSERT INTO billing_resilience.step_runs (
                        key, operation_id, step_id, step_version, state,
                        attempts, updated_at
                    ) VALUES (%s, %s, %s, %s, 'RUNNING', 1, %s::timestamptz)
                    ON CONFLICT (key) DO NOTHING
                    RETURNING key
                    """,
                    (key, operation_id, step_id, step_version, self._clock()),
                ).fetchone()
                row = self._conn.execute(
                    "SELECT state, attempts FROM billing_resilience.step_runs "
                    "WHERE key = %s FOR UPDATE",
                    (key,),
                ).fetchone()
                if row is None:
                    raise StateStoreError(
                        f"step row {key} disappeared during checkpoint"
                    )
                state = StepState(row["state"])
                if inserted is None:
                    if state not in (StepState.PENDING, StepState.RUNNING):
                        raise StateCorruptionError(
                            f"refusing to run terminal step {key} in state {state.value}"
                        )
                    attempts = int(row["attempts"]) + 1
                    self._conn.execute(
                        """
                        UPDATE billing_resilience.step_runs
                        SET state = 'RUNNING', attempts = %s,
                            updated_at = %s::timestamptz,
                            error_class = NULL, error_code = NULL
                        WHERE key = %s
                        """,
                        (attempts, self._clock(), key),
                    )
                else:
                    attempts = 1
                self._conn.execute(
                    """
                    INSERT INTO billing_resilience.workflow_cursors
                        (operation_id, next_step_index, updated_at)
                    VALUES (%s, 0, %s::timestamptz)
                    ON CONFLICT (operation_id) DO NOTHING
                    """,
                    (operation_id, self._clock()),
                )
                event = self._new_event(
                    operation_id=operation_id,
                    step_index=step_index,
                    event_type=AuditEventType.STEP_RUNNING.value,
                    context=WorkflowStore._context(
                        step_id, step_version, attempts, context
                    ),
                )
                self._insert(self._conn, event)
                return attempts
        except (StateCorruptionError, StateStoreError, AuditWriteError):
            raise
        except Exception as exc:
            raise StateStoreError(f"cannot commit RUNNING checkpoint: {exc}") from exc

    def mark_completed(
        self,
        *,
        operation_id: str,
        step_index: int,
        step_id: str,
        step_version: int,
        attempt: int,
        context: Mapping[str, Any] | None = None,
    ) -> None:
        """Commit COMPLETED and advance the cursor atomically."""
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
        """Commit SKIPPED_BILLING with the classified error and advance."""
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
        """Return the step to PENDING and keep the cursor for a caller retry."""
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
        """Commit FAILED without advancing; the workflow is halted."""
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
        """Audit a terminal key observed on replay and advance the cursor."""
        if state not in TERMINAL_STATES:
            raise StateCorruptionError(f"cannot replay non-terminal state {state}")
        key = self.make_key(operation_id, step_id, step_version)
        try:
            with self._lock, self._conn.transaction():
                row = self._conn.execute(
                    "SELECT state FROM billing_resilience.step_runs "
                    "WHERE key = %s FOR UPDATE",
                    (key,),
                ).fetchone()
                if row is None or StepState(row["state"]) not in TERMINAL_STATES:
                    raise StateCorruptionError(f"terminal state for {key} disappeared")
                event = self._new_event(
                    operation_id=operation_id,
                    step_index=step_index,
                    event_type=AuditEventType.STEP_REPLAYED.value,
                    context=WorkflowStore._context(
                        step_id, step_version, None, context
                    ),
                )
                self._insert(self._conn, event)
                self._advance_cursor(self._conn, operation_id, step_index + 1)
        except (StateCorruptionError, StateStoreError, AuditWriteError):
            raise
        except Exception as exc:
            raise StateStoreError(f"cannot commit replay: {exc}") from exc

    def mark_workflow_completed(
        self,
        *,
        operation_id: str,
        total_steps: int,
        context: Mapping[str, Any] | None = None,
    ) -> None:
        """Move the cursor to the end and append a WORKFLOW_COMPLETED event."""
        try:
            with self._lock, self._conn.transaction():
                event = self._new_event(
                    operation_id=operation_id,
                    step_index=total_steps,
                    event_type=AuditEventType.WORKFLOW_COMPLETED.value,
                    context=context,
                )
                self._insert(self._conn, event)
                self._advance_cursor(self._conn, operation_id, total_steps)
        except (StateCorruptionError, StateStoreError, AuditWriteError):
            raise
        except Exception as exc:
            raise StateStoreError(f"cannot mark workflow complete: {exc}") from exc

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
        try:
            with self._lock, self._conn.transaction():
                row = self._conn.execute(
                    "SELECT state FROM billing_resilience.step_runs "
                    "WHERE key = %s FOR UPDATE",
                    (key,),
                ).fetchone()
                if row is None or StepState(row["state"]) is not StepState.RUNNING:
                    current = None if row is None else row["state"]
                    raise StateCorruptionError(
                        f"cannot transition {key} from {current} to {new_state.value}"
                    )
                self._conn.execute(
                    """
                    UPDATE billing_resilience.step_runs
                    SET state = %s, updated_at = %s::timestamptz,
                        error_class = %s, error_code = %s
                    WHERE key = %s
                    """,
                    (new_state.value, self._clock(), error_class, error_code, key),
                )
                event = self._new_event(
                    operation_id=operation_id,
                    step_index=step_index,
                    event_type=event_type,
                    error_class=error_class,
                    error_code=error_code,
                    http_status=http_status,
                    context=WorkflowStore._context(
                        step_id,
                        step_version,
                        attempt,
                        context,
                        error_http_status=http_status,
                    ),
                )
                self._insert(self._conn, event)
                if advance:
                    self._advance_cursor(self._conn, operation_id, step_index + 1)
        except (StateCorruptionError, StateStoreError, AuditWriteError):
            raise
        except Exception as exc:
            raise StateStoreError(
                f"cannot commit checkpoint transition: {exc}"
            ) from exc

    def _advance_cursor(
        self,
        conn: Any,
        operation_id: str,
        next_step_index: int,
    ) -> None:
        conn.execute(
            """
            INSERT INTO billing_resilience.workflow_cursors
                (operation_id, next_step_index, updated_at)
            VALUES (%s, %s, %s::timestamptz)
            ON CONFLICT (operation_id) DO UPDATE SET
                next_step_index = GREATEST(
                    billing_resilience.workflow_cursors.next_step_index,
                    EXCLUDED.next_step_index
                ),
                updated_at = EXCLUDED.updated_at
            """,
            (operation_id, next_step_index, self._clock()),
        )
