"""C2 PostgreSQL adapter: append-only, checksummed, redacted audit storage."""

from __future__ import annotations

import json
import time
from collections.abc import Iterator, Mapping
from datetime import UTC, datetime
from threading import RLock
from typing import Any, Self

from observability.metrics import observe_audit_write

from ._canonical import canonical_json, sha256_hex, utc_now_iso
from .audit import AuditEvent, IntegrityMismatch, IntegrityReport
from .errors import AuditIntegrityError, AuditWriteError, StateStoreError


def _load_psycopg() -> tuple[Any, Any, Any]:
    """Import the optional PostgreSQL driver only when the adapter is used."""
    try:
        import psycopg
        from psycopg.rows import dict_row
        from psycopg.types.json import Jsonb
    except ImportError as exc:  # pragma: no cover - exercised by optional installs
        raise ImportError(
            "PostgreSQL support requires the optional dependency: "
            "pip install 'billing-resilience[postgres]'"
        ) from exc
    return psycopg, dict_row, Jsonb


def _iso(value: datetime | str) -> str:
    """Normalize a PostgreSQL timestamptz to the package ISO-8601 UTC form."""
    if isinstance(value, str):
        return value
    if value.tzinfo is None:
        value = value.replace(tzinfo=UTC)
    return (
        value.astimezone(UTC).isoformat(timespec="microseconds").replace("+00:00", "Z")
    )


class PgAuditStore:
    """PostgreSQL implementation of the append-only audit ledger.

    The schema and mutation policy are installed by the shipped SQL files.
    This class never creates or alters schema, and it connects with the
    non-owner ``billing_resilience_app`` role.
    """

    def __init__(self, dsn: str, *, clock: Any = utc_now_iso) -> None:
        if not isinstance(dsn, str) or not dsn.strip():
            raise ValueError("dsn must be a non-empty PostgreSQL connection string")
        psycopg, dict_row, jsonb = _load_psycopg()
        self._dsn = dsn
        self._clock = clock
        self._lock = RLock()
        self._Jsonb: Any = jsonb
        self._conn: Any = None
        try:
            conn = psycopg.connect(dsn, autocommit=True, row_factory=dict_row)
            present = conn.execute(
                "SELECT to_regclass('billing_resilience.audit_events') AS rel"
            ).fetchone()
            if present is None or present["rel"] is None:
                conn.close()
                raise StateStoreError(
                    "billing_resilience.audit_events is missing; apply the migration"
                )
            role = conn.execute(
                """
                SELECT current_user AS role,
                       (SELECT rolsuper FROM pg_roles WHERE rolname = current_user)
                           AS is_super,
                       pg_get_userbyid(c.relowner) AS owner
                FROM pg_class c
                WHERE c.oid = 'billing_resilience.audit_events'::regclass
                """
            ).fetchone()
            if role is None or role["is_super"] or role["role"] == role["owner"]:
                conn.close()
                raise StateStoreError(
                    "PostgreSQL adapter must connect as the non-owner "
                    "billing_resilience_app role"
                )
            self._conn = conn
        except StateStoreError:
            raise
        except Exception as exc:
            raise StateStoreError(f"cannot open PostgreSQL audit store: {exc}") from exc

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

    def _insert(self, conn: Any, event: AuditEvent) -> None:
        try:
            conn.execute(
                """
                INSERT INTO billing_resilience.audit_events (
                    id, occurred_at, operation_id, step_index, event_type,
                    error_class, error_code, http_status, sanitized_context, checksum
                ) VALUES (%s, %s::timestamptz, %s, %s, %s, %s, %s, %s, %s, %s)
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
                    self._Jsonb(dict(event.sanitized_context)),
                    event.checksum,
                ),
            )
        except Exception as exc:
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
        """Append one event atomically and return the persisted object."""
        with self._lock:
            started = time.perf_counter()
            try:
                with self._conn.transaction():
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
                observe_audit_write(time.perf_counter() - started)
                return event
            except AuditWriteError:
                raise
            except Exception as exc:
                raise AuditWriteError(f"audit append failed: {exc}") from exc

    @staticmethod
    def _row_to_event(row: Mapping[str, Any]) -> AuditEvent:
        context = row["sanitized_context"]
        if isinstance(context, str):
            context = json.loads(context)
        if not isinstance(context, dict):
            raise AuditIntegrityError("stored sanitized_context is not a JSON object")
        return AuditEvent(
            id=str(row["id"]),
            occurred_at=_iso(row["occurred_at"]),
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
        """Yield stored events in insertion order, optionally for one operation."""
        with self._lock:
            if operation_id is None:
                rows = self._conn.execute(
                    "SELECT * FROM billing_resilience.audit_events "
                    "ORDER BY occurred_at, id"
                ).fetchall()
            else:
                rows = self._conn.execute(
                    "SELECT * FROM billing_resilience.audit_events "
                    "WHERE operation_id = %s ORDER BY occurred_at, id",
                    (operation_id,),
                ).fetchall()
        for row in rows:
            yield self._row_to_event(row)

    def verify_checksums(self) -> IntegrityReport:
        """Recompute every checksum and report mismatches without mutating."""
        mismatches: list[IntegrityMismatch] = []
        checked = 0
        with self._lock:
            rows = self._conn.execute(
                "SELECT * FROM billing_resilience.audit_events ORDER BY occurred_at, id"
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
                        event_id=str(row["id"]),
                        expected=row["checksum"],
                        actual=actual,
                    )
                )
        return IntegrityReport(checked=checked, mismatches=tuple(mismatches))

    def close(self) -> None:
        """Close the underlying connection; safe to call more than once."""
        with self._lock:
            if self._conn is not None and not self._conn.closed:
                self._conn.close()

    def __enter__(self) -> Self:
        return self

    def __exit__(self, *exc_info: object) -> None:
        self.close()
