"""C2 acceptance tests: redaction, checksums, append-only enforcement."""

from __future__ import annotations

import re
import sqlite3
from pathlib import Path

import pytest

from billing_resilience import (
    REDACTED,
    AuditEventType,
    AuditStore,
    canonical_json,
    sanitize_context,
    sha256_hex,
)

TIMESTAMP = re.compile(r"^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}\.\d{6}Z$")
UUID = re.compile(
    r"^[0-9a-f]{8}-[0-9a-f]{4}-4[0-9a-f]{3}-[89ab][0-9a-f]{3}-[0-9a-f]{12}$"
)


def test_event_has_required_fields_and_valid_checksum(tmp_path: Path) -> None:
    with AuditStore(tmp_path / "audit.db") as store:
        event = store.append_event(
            operation_id="op-1",
            step_index=2,
            event_type=AuditEventType.STEP_SKIPPED_BILLING.value,
            error_class="BILLING_TERMINAL",
            error_code="insufficient_quota",
            http_status=402,
            context={"attempt": 1, "region": "eu-west"},
        )
        assert UUID.match(event.id)
        assert TIMESTAMP.match(event.occurred_at)
        assert event.occurred_at.endswith("Z")
        assert event.operation_id == "op-1"
        assert event.step_index == 2
        assert event.error_code == "insufficient_quota"
        assert event.http_status == 402
        expected = sha256_hex(canonical_json(event.checksum_payload()))
        assert event.checksum == expected
        report = store.verify_checksums()
        assert report.checked == 1
        assert report.valid is True


def test_redaction_is_recursive_and_key_based() -> None:
    sanitized = sanitize_context(
        {
            "api_token": "tok_live_123",
            "client_secret": "shh",
            "password_hash": "hash",
            "user_email": "operator@example.com",
            "card_number": "4111111111111111",
            "ssn_last4": "1234",
            "region": "eu-west",
            "nested": {
                "refresh_token": "refresh",
                "items": [{"email": "a@b.c"}, {"safe": 7}],
            },
        }
    )
    assert sanitized["api_token"] == REDACTED
    assert sanitized["client_secret"] == REDACTED
    assert sanitized["password_hash"] == REDACTED
    assert sanitized["user_email"] == REDACTED
    assert sanitized["card_number"] == REDACTED
    assert sanitized["ssn_last4"] == REDACTED
    assert sanitized["region"] == "eu-west"
    assert sanitized["nested"]["refresh_token"] == REDACTED
    assert sanitized["nested"]["items"][0]["email"] == REDACTED
    assert sanitized["nested"]["items"][1]["safe"] == 7


def test_non_sensitive_keys_are_preserved() -> None:
    sanitized = sanitize_context({"operation": "settle", "retry_count": 3})
    assert sanitized == {"operation": "settle", "retry_count": 3}


def test_database_rejects_update_and_delete(tmp_path: Path) -> None:
    path = tmp_path / "audit.db"
    with AuditStore(path) as store:
        event = store.append_event(
            operation_id="op-2",
            step_index=0,
            event_type="STEP_RUNNING",
        )
        # A second connection proves enforcement is in the database, not in
        # application code or a Python wrapper.
        raw = sqlite3.connect(path)
        try:
            with pytest.raises(sqlite3.IntegrityError, match="append-only"):
                raw.execute(
                    "UPDATE audit_events SET event_type = 'TAMPERED' WHERE id = ?",
                    (event.id,),
                )
            with pytest.raises(sqlite3.IntegrityError, match="append-only"):
                raw.execute("DELETE FROM audit_events WHERE id = ?", (event.id,))
            raw.rollback()
            rows = raw.execute(
                "SELECT event_type FROM audit_events WHERE id = ?", (event.id,)
            ).fetchall()
            assert rows == [("STEP_RUNNING",)]
        finally:
            raw.close()


def test_checksum_detects_out_of_band_tampering(tmp_path: Path) -> None:
    path = tmp_path / "audit.db"
    with AuditStore(path) as store:
        event = store.append_event(
            operation_id="op-3",
            step_index=0,
            event_type="STEP_FAILED",
            context={"safe": "original"},
        )
        assert store.verify_checksums().valid is True
        raw = sqlite3.connect(path)
        try:
            raw.execute("DROP TRIGGER audit_events_no_update")
            raw.execute(
                "UPDATE audit_events SET sanitized_context = ? WHERE id = ?",
                ('{"safe":"tampered"}', event.id),
            )
            raw.commit()
        finally:
            raw.close()
        report = store.verify_checksums()
        assert report.valid is False
        assert len(report.mismatches) == 1
        assert report.mismatches[0].event_id == event.id
        assert report.mismatches[0].expected != report.mismatches[0].actual


def test_checksum_detects_non_object_context(tmp_path: Path) -> None:
    path = tmp_path / "audit.db"
    with AuditStore(path) as store:
        event = store.append_event(
            operation_id="op-3b",
            step_index=0,
            event_type="STEP_FAILED",
        )
        raw = sqlite3.connect(path)
        try:
            raw.execute("DROP TRIGGER audit_events_no_update")
            raw.execute(
                "UPDATE audit_events SET sanitized_context = '[]' WHERE id = ?",
                (event.id,),
            )
            raw.commit()
        finally:
            raw.close()
        report = store.verify_checksums()
        assert report.valid is False
        assert report.mismatches[0].actual == "INVALID_JSON"


def test_audit_event_context_is_redacted_before_storage(tmp_path: Path) -> None:
    path = tmp_path / "audit.db"
    with AuditStore(path) as store:
        event = store.append_event(
            operation_id="op-4",
            step_index=1,
            event_type="STEP_SKIPPED_BILLING",
            context={"api_token": "tok", "detail": {"password": "pw"}},
        )
        assert event.sanitized_context["api_token"] == REDACTED
        assert event.sanitized_context["detail"]["password"] == REDACTED
        raw = sqlite3.connect(path)
        try:
            stored = raw.execute(
                "SELECT sanitized_context FROM audit_events WHERE id = ?", (event.id,)
            ).fetchone()[0]
        finally:
            raw.close()
        assert '"api_token":"tok"' not in stored
        assert '"password":"pw"' not in stored


def test_shipped_postgres_policy_revokes_mutations() -> None:
    root = Path(__file__).resolve().parents[2]
    policy = (root / "deploy" / "policy" / "audit_immutable.sql").read_text(
        encoding="utf-8"
    )
    assert "BEFORE UPDATE OR DELETE" in policy
    assert "BEFORE TRUNCATE" in policy
    assert "REVOKE UPDATE, DELETE, TRUNCATE" in policy
    assert "billing_resilience_app" in policy
