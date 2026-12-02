#!/usr/bin/env bash
# Verify every audit checksum in a restored SQLite or PostgreSQL ledger.
set -euo pipefail

TARGET="${1:-}"
if [[ -z "$TARGET" ]]; then
    echo "usage: $0 <sqlite-path|postgresql://...>" >&2
    exit 2
fi

PYTHON="${PYTHON:-python3}"
export BILLING_RESTORE_TARGET="$TARGET"

exec "$PYTHON" - <<'PY'
import os
import sys

from billing_resilience import AuditStore

target = os.environ["BILLING_RESTORE_TARGET"]
store = None
try:
    if target.startswith(("postgresql://", "postgres://")):
        from billing_resilience.pg_audit import PgAuditStore

        store = PgAuditStore(target)
    else:
        store = AuditStore(target)
    report = store.verify_checksums()
    print(f"target={target.split('@')[-1] if '@' in target else target}")
    print(f"checked={report.checked}")
    print(f"mismatches={len(report.mismatches)}")
    for mismatch in report.mismatches:
        print(f"mismatch event={mismatch.event_id}")
    if report.mismatches:
        print("RESTORE_VERIFY=FAIL", file=sys.stderr)
        sys.exit(1)
    print("RESTORE_VERIFY=PASS")
finally:
    if store is not None:
        store.close()
PY
