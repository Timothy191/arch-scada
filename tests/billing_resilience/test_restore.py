"""Restore verifier: clean ledger passes, tampered ledger fails."""

from __future__ import annotations

import os
import shutil
import sqlite3
import subprocess
import sys
from pathlib import Path

from billing_resilience import AuditStore

ROOT = Path(__file__).resolve().parents[2]
SCRIPT = ROOT / "scripts/verify-restore.sh"


def _make_ledger(path: Path) -> None:
    with AuditStore(path) as store:
        for index in range(3):
            store.append_event(
                operation_id="drill",
                step_index=index,
                event_type="STEP_COMPLETED",
            )


def _run(path: Path) -> subprocess.CompletedProcess[str]:
    env = {**os.environ, "PYTHON": sys.executable}
    return subprocess.run(
        ["bash", str(SCRIPT), str(path)],
        capture_output=True,
        text=True,
        env=env,
        check=False,
    )


def test_clean_restore_passes(tmp_path: Path) -> None:
    db = tmp_path / "clean.db"
    _make_ledger(db)
    result = _run(db)
    assert result.returncode == 0, result.stderr
    assert "RESTORE_VERIFY=PASS" in result.stdout
    assert "checked=3" in result.stdout


def test_tampered_restore_fails(tmp_path: Path) -> None:
    db = tmp_path / "clean.db"
    _make_ledger(db)
    tampered = tmp_path / "tampered.db"
    shutil.copyfile(db, tampered)
    with sqlite3.connect(tampered) as conn:
        conn.execute("DROP TRIGGER audit_events_no_update")
        conn.execute(
            "UPDATE audit_events SET error_code='tampered' "
            "WHERE operation_id='drill' AND step_index=0"
        )
        conn.commit()
    result = _run(tampered)
    assert result.returncode != 0
    assert "RESTORE_VERIFY=FAIL" in result.stderr
    assert "mismatches=1" in result.stdout
