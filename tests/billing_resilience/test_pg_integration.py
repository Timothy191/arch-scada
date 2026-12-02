"""PostgreSQL integration tests; skipped unless live DSNs are supplied.

Required environment variables:

* `BILLING_RESILIENCE_PG_DSN` — non-owner application-role DSN.
* `BILLING_RESILIENCE_PG_ADMIN_DSN` — schema-owner DSN used only to apply
  the shipped migration/policy and to grant mutation rights for the
  trigger-firing proof.

The tests deliberately grant UPDATE/DELETE/TRUNCATE to the app role after
applying the policy. Without that grant, a rejected mutation could merely be a
missing privilege; with it, the rejection proves the append-only triggers fire.
"""

from __future__ import annotations

import os
import uuid
from pathlib import Path
from typing import Any

import pytest

psycopg = pytest.importorskip("psycopg")
from psycopg import ClientCursor
from psycopg.rows import dict_row

from billing_resilience import (
    StateStoreError,
    Step,
    TransientStepError,
    WorkflowRunner,
)
from billing_resilience.pg_audit import PgAuditStore
from billing_resilience.pg_store import PgWorkflowStore

APP_DSN = os.environ.get("BILLING_RESILIENCE_PG_DSN")
ADMIN_DSN = os.environ.get("BILLING_RESILIENCE_PG_ADMIN_DSN")

pytestmark = pytest.mark.skipif(
    not (APP_DSN and ADMIN_DSN),
    reason="BILLING_RESILIENCE_PG_DSN and BILLING_RESILIENCE_PG_ADMIN_DSN not set",
)

ROOT = Path(__file__).resolve().parents[2]
MIGRATION = (ROOT / "deploy/migrations/001_init.sql").read_text(encoding="utf-8")
POLICY = (ROOT / "deploy/policy/audit_immutable.sql").read_text(encoding="utf-8")


def _admin_execute(sql: str) -> None:
    assert ADMIN_DSN
    with psycopg.connect(
        ADMIN_DSN, autocommit=True, cursor_factory=ClientCursor
    ) as conn:
        conn.execute(sql)


@pytest.fixture(scope="session", autouse=True)
def applied_schema() -> None:
    """Apply migration and policy, then deliberately grant mutation rights.

    The grant is test-only and exists so UPDATE/DELETE/TRUNCATE reach the
    trigger rather than failing at the privilege check.
    """
    _admin_execute(MIGRATION)
    _admin_execute(POLICY)
    _admin_execute(
        "GRANT UPDATE, DELETE, TRUNCATE "
        "ON billing_resilience.audit_events TO billing_resilience_app"
    )


@pytest.fixture()
def store() -> PgWorkflowStore:
    assert APP_DSN
    with PgWorkflowStore(APP_DSN) as opened:
        yield opened


def _app_connection() -> Any:
    assert APP_DSN
    return psycopg.connect(APP_DSN, autocommit=True, row_factory=dict_row)


def test_migration_and_policy_created_both_triggers() -> None:
    assert ADMIN_DSN
    with psycopg.connect(ADMIN_DSN, row_factory=dict_row) as conn:
        rows = conn.execute(
            "SELECT tgname FROM pg_trigger "
            "WHERE tgrelid = 'billing_resilience.audit_events'::regclass "
            "AND NOT tgisinternal ORDER BY tgname"
        ).fetchall()
    names = {row["tgname"] for row in rows}
    assert names == {"audit_events_no_truncate", "audit_events_no_update_delete"}


def test_owner_connection_is_rejected() -> None:
    assert ADMIN_DSN
    with pytest.raises(StateStoreError, match="non-owner"):
        PgAuditStore(ADMIN_DSN)


def test_append_redaction_and_checksum_verify(store: PgWorkflowStore) -> None:
    event = store.append_event(
        operation_id=f"pg-audit-{uuid.uuid4()}",
        step_index=0,
        event_type="STEP_FAILED",
        error_class="NON_BILLING",
        error_code="E_TEST",
        http_status=500,
        context={"api_token": "super-secret", "nested": {"email": "a@b.test"}},
    )
    assert event.sanitized_context["api_token"] == "[REDACTED]"
    assert event.sanitized_context["nested"]["email"] == "[REDACTED]"
    assert store.verify_checksums().valid is True
    assert any(item.id == event.id for item in store.iter_events(event.operation_id))


def test_update_delete_truncate_are_rejected_by_trigger(store: PgWorkflowStore) -> None:
    event = store.append_event(
        operation_id=f"pg-immutable-{uuid.uuid4()}",
        step_index=0,
        event_type="STEP_FAILED",
    )
    statements = (
        "UPDATE billing_resilience.audit_events SET error_code = 'tampered' WHERE id = %s",
        "DELETE FROM billing_resilience.audit_events WHERE id = %s",
        "TRUNCATE billing_resilience.audit_events",
    )
    for statement in statements:
        with (
            _app_connection() as conn,
            pytest.raises(psycopg.errors.InsufficientPrivilege) as exc,
        ):
            if "%s" in statement:
                conn.execute(statement, (event.id,))
            else:
                conn.execute(statement)
        assert "append-only" in str(exc.value), statement


def test_happy_path_completed_state_and_replay_are_idempotent(
    store: PgWorkflowStore,
) -> None:
    operation_id = f"pg-happy-{uuid.uuid4()}"
    calls: list[int] = []

    def action(ctx: Any) -> None:
        calls.append(ctx.attempt)

    steps = [Step("one", action), Step("two", action)]
    first = WorkflowRunner(store).run(operation_id, steps)
    assert first.completed == ("one", "two")
    assert calls == [1, 1]

    second = WorkflowRunner(store).run(operation_id, steps)
    assert second.already_completed is True
    assert calls == [1, 1], "terminal replay must not execute actions"

    runs = store.list_step_runs(operation_id)
    assert [run.state.value for run in runs] == ["COMPLETED", "COMPLETED"]
    assert store.get_cursor(operation_id) == 2
    assert store.verify_checksums().valid is True


def test_billing_skip_and_transient_parity(store: PgWorkflowStore) -> None:
    operation_id = f"pg-billing-{uuid.uuid4()}"
    executed: list[str] = []

    def billing(ctx: Any) -> None:
        executed.append("billing")
        error = RuntimeError("payment required")
        error.http_status = 402  # type: ignore[attr-defined]
        raise error

    def next_step(ctx: Any) -> None:
        executed.append("next")

    result = WorkflowRunner(store).run(
        operation_id, [Step("charge", billing), Step("receipt", next_step)]
    )
    assert result.skipped == ("charge",)
    assert executed == ["billing", "next"]
    assert (
        store.get_step_run(operation_id, "charge", 1).state.value == "SKIPPED_BILLING"
    )  # type: ignore[union-attr]

    transient_operation = f"pg-transient-{uuid.uuid4()}"

    def transient(ctx: Any) -> None:
        error = RuntimeError("service unavailable")
        error.http_status = 503  # type: ignore[attr-defined]
        raise error

    with pytest.raises(TransientStepError) as exc:
        WorkflowRunner(store).run(transient_operation, [Step("retry", transient)])
    assert exc.value.classification.retryable is True
    assert store.get_step_run(transient_operation, "retry", 1).state.value == "PENDING"  # type: ignore[union-attr]
