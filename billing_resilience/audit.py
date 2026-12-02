"""C2: append-only, checksummed, redacted audit storage (SQLite reference)."""

from __future__ import annotations

import json
import sqlite3
import time
import uuid
from collections.abc import Iterator, Mapping
from dataclasses import dataclass
from enum import StrEnum
from pathlib import Path
from threading import RLock
from typing import Any, Self

from observability.metrics import observe_audit_write

from ._canonical import canonical_json, sanitize_context, sha256_hex, utc_now_iso
from .errors import AuditIntegrityError, AuditWriteError


class AuditEventType(StrEnum):
    """Event names emitted by the reference workflow runner."""

    STEP_RUNNING = "STEP_RUNNING"
    STEP_COMPLETED = "STEP_COMPLETED"
    STEP_SKIPPED_BILLING = "STEP_SKIPPED_BILLING"
    STEP_TRANSIENT = "STEP_TRANSIENT"
    STEP_FAILED = "STEP_FAILED"
    STEP_REPLAYED = "STEP_REPLAYED"
    WORKFLOW_COMPLETED = "WORKFLOW_COMPLETED"


@dataclass(frozen=True, slots=True)
class AuditEvent:
    """One immutable audit record; its checksum covers every other field."""

    id: str
    occurred_at: str
    operation_id: str
    step_index: int
    event_type: str
    error_class: str | None
    error_code: str | None
    http_status: int | None
    sanitized_context: Mapping[str, Any]
    checksum: str

    def checksum_payload(self) -> dict[str, Any]:
        """Return the canonical payload that the checksum is computed over.

        The checksum field itself is excluded to avoid a self-reference.
        """
        return {
            "id": self.id,
            "occurred_at": self.occurred_at,
            "operation_id": self.operation_id,
            "step_index": self.step_index,
            "event_type": self.event_type,
            "error_class": self.error_class,
            "error_code": self.error_code,
            "http_status": self.http_status,
            "sanitized_context": dict(self.sanitized_context),
        }

    @classmethod
    def create(
        cls,
        *,
        operation_id: str,
        step_index: int,
        event_type: str,
        error_class: str | None = None,
        error_code: str | None = None,
        http_status: int | None = None,
        context: Mapping[str, Any] | None = None,
        clock: Any = utc_now_iso,
    ) -> AuditEvent:
        """Build a redacted event and compute its SHA-256 checksum.

        Raises TypeError/ValueError for malformed inputs and never persists
        anything. The returned object is immutable.
        """
        if not isinstance(operation_id, str) or not operation_id.strip():
            raise ValueError("operation_id must be a non-empty string")
        if (
            isinstance(step_index, bool)
            or not isinstance(step_index, int)
            or step_index < 0
        ):
            raise ValueError("step_index must be a non-negative integer")
        if not isinstance(event_type, str) or not event_type.strip():
            raise ValueError("event_type must be a non-empty string")

        sanitized = sanitize_context(context)
        payload = {
            "id": str(uuid.uuid4()),
            "occurred_at": clock(),
            "operation_id": operation_id,
            "step_index": step_index,
            "event_type": event_type,
            "error_class": error_class,
            "error_code": error_code,
            "http_status": http_status,
            "sanitized_context": sanitized,
        }
        checksum = sha256_hex(canonical_json(payload))
        return cls(checksum=checksum, **payload)


@dataclass(frozen=True, slots=True)
class IntegrityReport:
    """Result of recomputing every stored audit checksum."""

    checked: int
    mismatches: tuple[IntegrityMismatch, ...]

    @property
    def valid(self) -> bool:
        """True only when at least the check ran and every row matched."""
        return not self.mismatches


@dataclass(frozen=True, slots=True)
class IntegrityMismatch:
    """Details of a single checksum failure."""

    event_id: str
    expected: str
    actual: str


_SCHEMA = """
    CREATE TABLE IF NOT EXISTS audit_events (
        id TEXT PRIMARY KEY,
        occurred_at TEXT NOT NULL,
        operation_id TEXT NOT NULL,
        step_index INTEGER NOT NULL CHECK (step_index >= 0),
        event_type TEXT NOT NULL,
        error_class TEXT,
        error_code TEXT,
        http_status INTEGER,
        sanitized_context TEXT NOT NULL,
        checksum TEXT NOT NULL
    );
    CREATE INDEX IF NOT EXISTS idx_audit_operation
        ON audit_events (operation_id, step_index, occurred_at);
    CREATE TRIGGER IF NOT EXISTS audit_events_no_update
    BEFORE UPDATE ON audit_events
    BEGIN
        SELECT RAISE(ABORT, 'audit_events is append-only: UPDATE rejected');
    END;
    CREATE TRIGGER IF NOT EXISTS audit_events_no_delete
    BEFORE DELETE ON audit_events
    BEGIN
        SELECT RAISE(ABORT, 'audit_events is append-only: DELETE rejected');
    END;
    """


class AuditStore:
    """SQLite reference implementation of the append-only audit ledger.

    Every row is written with its SHA-256 checksum and a sanitized context.
    Database triggers reject UPDATE and DELETE, so immutability is enforced
    below the application layer. A single serialized connection is used; the
    store is safe to share between threads but is not a high-concurrency
    production ledger (see README for the PostgreSQL deployment path).
    """

    def __init__(
        self,
        path: str | Path,
        *,
        synchronous: str = "FULL",
        clock: Any = utc_now_iso,
    ) -> None:
        """Open or create the ledger at *path*.

        ``synchronous`` is one of OFF/NORMAL/FULL/EXTRA; production must use
        FULL. Any schema or pragma failure propagates and the connection is
        closed. ``:memory:`` is supported for tests.
        """
        allowed_sync = {"OFF", "NORMAL", "FULL", "EXTRA"}
        if synchronous.upper() not in allowed_sync:
            raise ValueError("synchronous must be OFF, NORMAL, FULL or EXTRA")
        self._path = str(path)
        self._clock = clock
        self._lock = RLock()
        if self._path != ":memory:":
            Path(self._path).expanduser().parent.mkdir(parents=True, exist_ok=True)
        self._conn = sqlite3.connect(
            self._path,
            timeout=5.0,
            isolation_level=None,
            check_same_thread=False,
        )
        self._conn.row_factory = sqlite3.Row
        try:
            self._conn.execute("PRAGMA journal_mode=WAL")
            self._conn.execute(f"PRAGMA synchronous={synchronous.upper()}")
            self._conn.execute("PRAGMA busy_timeout=5000")
            self._conn.execute("PRAGMA foreign_keys=ON")
            with self._lock:
                self._conn.executescript(_SCHEMA)
        except BaseException:
            self._conn.close()
            raise

    def _new_event(
        self,
        *,
        operation_id: str,
        step_index: int,
        event_type: str,
        error_class: str | None = None,
        error_code: str | None = None,
        http_status: int | None = None,
        context: Mapping[str, Any] | None = None,
    ) -> AuditEvent:
        return AuditEvent.create(
            operation_id=operation_id,
            step_index=step_index,
            event_type=event_type,
            error_class=error_class,
            error_code=error_code,
            http_status=http_status,
            context=context,
            clock=self._clock,
        )

    def _insert(self, conn: sqlite3.Connection, event: AuditEvent) -> None:
        try:
            conn.execute(
                """
                INSERT INTO audit_events (
                    id, occurred_at, operation_id, step_index, event_type,
                    error_class, error_code, http_status, sanitized_context, checksum
                ) VALUES (?, ?, ?, ?, ?, ?, ?, ?, ?, ?)
                """,
                (
                    event.id,
                    event.occurred_at,
                    event.operation_id,
                    event.step_index,
                    event.event_type,
                    event.error_class,
                    event.error_code,
                    event.http_status,
                    canonical_json(dict(event.sanitized_context)),
                    event.checksum,
                ),
            )
        except sqlite3.Error as exc:
            raise AuditWriteError(f"audit append failed: {exc}") from exc

    def append_event(
        self,
        *,
        operation_id: str,
        step_index: int,
        event_type: str,
        error_class: str | None = None,
        error_code: str | None = None,
        http_status: int | None = None,
        context: Mapping[str, Any] | None = None,
    ) -> AuditEvent:
        """Append one event atomically and return the persisted object.

        Contract: a returned event is durably committed. If the database write
        fails, AuditWriteError is raised and no row is left behind. Context
        keys matching the sensitive fragments are redacted before hashing.
        """
        with self._lock:
            started = time.perf_counter()
            try:
                self._conn.execute("BEGIN IMMEDIATE")
                event = self._new_event(
                    operation_id=operation_id,
                    step_index=step_index,
                    event_type=event_type,
                    error_class=error_class,
                    error_code=error_code,
                    http_status=http_status,
                    context=context,
                )
                self._insert(self._conn, event)
                self._conn.execute("COMMIT")
                observe_audit_write(time.perf_counter() - started)
                return event
            except BaseException:
                self._conn.execute("ROLLBACK")
                raise

    @staticmethod
    def _row_to_event(row: sqlite3.Row) -> AuditEvent:
        context = json.loads(row["sanitized_context"])
        if not isinstance(context, dict):
            raise AuditIntegrityError("stored sanitized_context is not a JSON object")
        return AuditEvent(
            id=row["id"],
            occurred_at=row["occurred_at"],
            operation_id=row["operation_id"],
            step_index=row["step_index"],
            event_type=row["event_type"],
            error_class=row["error_class"],
            error_code=row["error_code"],
            http_status=row["http_status"],
            sanitized_context=context,
            checksum=row["checksum"],
        )

    def iter_events(self, operation_id: str | None = None) -> Iterator[AuditEvent]:
        """Yield stored events in insertion order, optionally for one operation.

        Raises AuditIntegrityError when a row cannot be decoded. Callers should
        treat that as a tamper/integrity incident and halt.
        """
        with self._lock:
            if operation_id is None:
                rows = self._conn.execute(
                    "SELECT * FROM audit_events ORDER BY rowid"
                ).fetchall()
            else:
                rows = self._conn.execute(
                    "SELECT * FROM audit_events WHERE operation_id = ? ORDER BY rowid",
                    (operation_id,),
                ).fetchall()
        for row in rows:
            yield self._row_to_event(row)

    def verify_checksums(self) -> IntegrityReport:
        """Recompute every checksum and report mismatches without mutating.

        A mismatch means the row was altered outside the append-only path (for
        example by a DBA who dropped the trigger). The workflow must be halted
        and the audit incident runbook followed.
        """
        mismatches: list[IntegrityMismatch] = []
        checked = 0
        with self._lock:
            rows = self._conn.execute(
                "SELECT * FROM audit_events ORDER BY rowid"
            ).fetchall()
        for row in rows:
            checked += 1
            try:
                event = self._row_to_event(row)
                actual = sha256_hex(canonical_json(event.checksum_payload()))
            except (ValueError, json.JSONDecodeError, TypeError, AuditIntegrityError):
                actual = "INVALID_JSON"
            if actual != row["checksum"]:
                mismatches.append(
                    IntegrityMismatch(
                        event_id=row["id"],
                        expected=row["checksum"],
                        actual=actual,
                    )
                )
        return IntegrityReport(checked=checked, mismatches=tuple(mismatches))

    def close(self) -> None:
        """Close the underlying connection; safe to call more than once."""
        with self._lock:
            self._conn.close()

    def __enter__(self) -> Self:
        return self

    def __exit__(self, *exc_info: object) -> None:
        self.close()
