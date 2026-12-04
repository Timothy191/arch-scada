# RTO/RPO Measurement — Local Drill

**Label: local drill — not production measurement.**

| Field | Value |
|---|---|
| Drill date | 2026-12-02 |
| Environment | ephemeral PostgreSQL 16.15 container, 127.0.0.1:55439 |
| Seeded audit records | 5,000 |
| Snapshot -> failure detection (RPO window) | 0.289 s (0.005 min) |
| Failure detection -> verified restore (RTO) | 0.535 s (0.009 min) |
| RTO target | <= 60 min |
| RPO target | <= 15 min |
| Verifier result | `checked=5000, mismatches=0, RESTORE_VERIFY=PASS` |
| Drill result | **PASS (local only)** |

The drill used the release SQLite-compatible PostgreSQL schema
`deploy/migrations/001_init.sql` and append-only policy, seeded 5,000 audit
events through `PgAuditStore`, took a `pg_dump` snapshot, wrote one
post-snapshot marker, dropped the schema to simulate loss, restored the dump,
and ran `scripts/verify-restore.sh`.

## Scope and deferred obligation

This result is **not** a production RTO/RPO measurement. Production backup
cadence, storage latency, operator detection time, and network restore time
have not been observed. The production operator must run an equivalent drill
against the production replica before the first incident and record the
measured values; this local result must not be presented as a production SLO.

## Evidence

- Harness: `scripts/release/measure-rtto-rpo/drill.sh`
- Report template: `scripts/release/measure-rtto-rpo/report.md.tmpl`
- Restore verifier: `scripts/verify-restore.sh`
