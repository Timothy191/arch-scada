#!/usr/bin/env python3
"""Durable operation counter for the seven-day shadow window."""
from __future__ import annotations

import argparse
import fcntl
import json
import os
from datetime import datetime, timezone
from pathlib import Path


def update(path: Path, operation_id: str | None, day: str | None) -> dict:
    path.parent.mkdir(parents=True, exist_ok=True)
    with path.open("a+", encoding="utf-8") as handle:
        fcntl.flock(handle, fcntl.LOCK_EX)
        handle.seek(0)
        raw = handle.read().strip()
        state = json.loads(raw) if raw else {"count": 0, "days": {}, "operations": []}
        if operation_id:
            if operation_id in state["operations"]:
                raise SystemExit(f"duplicate operation_id: {operation_id}")
            state["operations"].append(operation_id)
            state["count"] += 1
            key = day or datetime.now(timezone.utc).date().isoformat()
            state["days"][key] = state["days"].get(key, 0) + 1
        handle.seek(0)
        handle.truncate()
        json.dump(state, handle, indent=2, sort_keys=True)
        handle.write("\n")
        handle.flush()
        os.fsync(handle.fileno())
        return state


def main() -> int:
    parser = argparse.ArgumentParser()
    parser.add_argument("--state", type=Path, default=Path("shadow-tracker.json"))
    parser.add_argument("--add", metavar="OPERATION_ID")
    parser.add_argument("--day", help="UTC YYYY-MM-DD; defaults to today")
    parser.add_argument("--status", action="store_true")
    args = parser.parse_args()
    state = update(args.state, args.add, args.day)
    print(json.dumps({k: state[k] for k in ("count", "days")}, indent=2, sort_keys=True))
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
