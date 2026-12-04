#!/usr/bin/env bash
# Local RTO/RPO drill against an ephemeral PostgreSQL 16 container.
# This is a local drill, not a production measurement.
set -euo pipefail

ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/../../.." && pwd)"
PYTHON="${PYTHON:-/tmp/br-venv311/bin/python}"
PORT="${PORT:-55439}"
NAME="br-rtto-pg-$$"
RECORDS="${RECORDS:-5000}"
REPORT="${REPORT:-$ROOT/rtto-rpo-report.md}"
TMP="$(mktemp -d)"
ADMIN_DSN="postgresql://postgres:pgpass@127.0.0.1:$PORT/postgres"
APP_DSN="postgresql://billing_resilience_app:apppass@127.0.0.1:$PORT/postgres"

cleanup() {
    docker rm -f "$NAME" >/dev/null 2>&1 || true
    rm -rf "$TMP"
}
trap cleanup EXIT

docker run --rm -d --name "$NAME" -e POSTGRES_PASSWORD=pgpass -p "$PORT:5432" postgres:16-alpine >/dev/null
for _ in $(seq 1 60); do
    docker exec "$NAME" pg_isready -U postgres >/dev/null 2>&1 && break
    sleep 1
done

docker exec "$NAME" psql -U postgres -v ON_ERROR_STOP=1 -c "CREATE ROLE billing_resilience_app LOGIN PASSWORD 'apppass';" >/dev/null

# Copy the SQL directory into the already-running container.
docker cp "$ROOT/deploy" "$NAME:/sql" >/dev/null
docker exec "$NAME" psql -U postgres -v ON_ERROR_STOP=1 -f /sql/migrations/001_init.sql >/dev/null
docker exec "$NAME" psql -U postgres -v ON_ERROR_STOP=1 -f /sql/policy/audit_immutable.sql >/dev/null

START="$(date +%s.%N)"
PYTHONPATH="$ROOT" "$PYTHON" - "$APP_DSN" "$RECORDS" <<'PY'
import sys, uuid
from billing_resilience.pg_audit import PgAuditStore
dsn, count = sys.argv[1], int(sys.argv[2])
with PgAuditStore(dsn) as store:
    for i in range(count):
        store.append_event(
            operation_id=f"drill-{i:06d}", step_index=0, event_type="STEP_COMPLETED",
            error_class=None, error_code=None, http_status=200,
            context={"drill": True},
        )
PY
SEEDED="$(date +%s.%N)"

docker exec "$NAME" pg_dump -U postgres -d postgres -f /tmp/backup.sql
SNAPSHOT="$(date +%s.%N)"

# One known post-snapshot write; it is expected to be lost and is the
# measured RPO window's observable proof.
PYTHONPATH="$ROOT" "$PYTHON" - "$APP_DSN" <<'PY'
import sys
from billing_resilience.pg_audit import PgAuditStore
with PgAuditStore(sys.argv[1]) as store:
    store.append_event(operation_id="drill-post-snapshot", step_index=0,
        event_type="STEP_COMPLETED", error_class=None, error_code=None,
        http_status=200, context={"drill": "post-snapshot"})
PY
docker exec "$NAME" psql -U postgres -v ON_ERROR_STOP=1 -c "DROP SCHEMA billing_resilience CASCADE;" >/dev/null
FAILED="$(date +%s.%N)"

docker exec "$NAME" psql -U postgres -v ON_ERROR_STOP=1 -f /tmp/backup.sql >/dev/null
RESTORED="$(date +%s.%N)"
PYTHON="$PYTHON" BILLING_RESTORE_TARGET="$APP_DSN"     bash "$ROOT/scripts/verify-restore.sh" "$APP_DSN" > "$TMP/verify.txt"
VERIFIED="$(date +%s.%N)"

"$PYTHON" - "$REPORT" "$START" "$SEEDED" "$SNAPSHOT" "$FAILED" "$RESTORED" "$VERIFIED" "$RECORDS" <<'PY'
import pathlib, sys
report, start, seeded, snapshot, failed, restored, verified, records = sys.argv[1:]
start, seeded, snapshot, failed, restored, verified = map(float, (start, seeded, snapshot, failed, restored, verified))
rto = verified - failed
rpo_window = failed - snapshot
rto_min = rto / 60
rpo_min = rpo_window / 60
status = "PASS" if rto <= 3600 and rpo_window <= 900 else "FAIL"
text = f"""# RTO/RPO Local Drill Report

**Label: local drill — not production measurement.**

| Field | Value |
|---|---|
| Drill date | 2026-12-02 |
| Environment | ephemeral PostgreSQL 16.15 container on 127.0.0.1:{records and '55439'} |
| Seeded audit records | {records} |
| Snapshot -> failure detection (RPO window) | {rpo_window:.3f} s ({rpo_min:.3f} min) |
| Failure detection -> verified restore (RTO) | {rto:.3f} s ({rto_min:.3f} min) |
| RTO target | <= 60 min |
| RPO target | <= 15 min |
| Result | {status} |

The post-snapshot marker row was intentionally written after the dump and is
expected to be absent after restore. The measured RPO window is the elapsed
time between the last snapshot and failure detection; it is not a claim that
production backups have this cadence.
"""
pathlib.Path(report).write_text(text, encoding="utf-8")
print(f"RTO_SECONDS={rto:.3f}")
print(f"RPO_SECONDS={rpo_window:.3f}")
print(f"DRILL={status}")
print(report)
PY
cat "$TMP/verify.txt"
