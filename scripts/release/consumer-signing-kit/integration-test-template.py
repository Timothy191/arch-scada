"""Drop-in pytest template for a billing_resilience consumer.

Replace FakeProvider with the real money-moving client and keep the invariant:
the dedup row is checked before the side effect, a duplicate returns the stored
result, and terminal state never moves backward.
"""
from __future__ import annotations

import json
import sqlite3


class FakeProvider:
    def __init__(self) -> None:
        self.charges: list[str] = []

    def charge(self, key: str, amount: int) -> dict:
        self.charges.append(key)
        return {"charged": amount}


def apply_effect(conn: sqlite3.Connection, provider: FakeProvider, key: str, amount: int) -> dict:
    row = conn.execute(
        "SELECT state, result_json FROM dedup WHERE dedup_key = ?", (key,)
    ).fetchone()
    if row and row[0] == "APPLIED":
        return json.loads(row[1])
    if row and row[0] == "FAILED":
        raise RuntimeError("terminal key cannot be retried")
    if row is None:
        conn.execute(
            "INSERT INTO dedup (dedup_key, state) VALUES (?, 'PENDING')", (key,)
        )
    result = provider.charge(key, amount)
    conn.execute(
        "UPDATE dedup SET state='APPLIED', result_json=? WHERE dedup_key=?",
        (json.dumps(result), key),
    )
    conn.commit()
    return result


def test_dedup_precedes_side_effect_and_is_monotonic() -> None:
    conn = sqlite3.connect(":memory:")
    conn.execute(
        "CREATE TABLE dedup (dedup_key TEXT PRIMARY KEY, state TEXT NOT NULL, result_json TEXT)"
    )
    conn.execute(
        "CREATE TRIGGER dedup_terminal_guard BEFORE UPDATE ON dedup "
        "WHEN OLD.state='APPLIED' AND NEW.state!='APPLIED' "
        "BEGIN SELECT RAISE(ABORT, 'terminal state is monotonic'); END"
    )
    provider = FakeProvider()
    first = apply_effect(conn, provider, "op-1:step-1:v1", 100)
    second = apply_effect(conn, provider, "op-1:step-1:v1", 100)
    assert first == second
    assert provider.charges == ["op-1:step-1:v1"], "side effect ran twice"
    with __import__("pytest").raises(sqlite3.IntegrityError):
        conn.execute(
            "UPDATE dedup SET state='PENDING' WHERE dedup_key='op-1:step-1:v1'"
        )
