# Billing Resilience DR and Backup

## Objectives

| Objective | Target | Basis |
|---|---|---|
| RTO | <= 1 hour | Restore PostgreSQL backup and restart one application replica |
| RPO | <= 15 minutes | WAL archiving / managed PITR interval |
| Audit checksum integrity after restore | 100% of rows verified | scripts/verify-restore.sh must exit 0 |

These are targets, not measured production results. The local restore drill
proves the verification command, not a production RTO.

## Backup cadence

- Continuous WAL archiving or managed PostgreSQL PITR: RPO <= 15 minutes.
- Daily base backup retained 35 days.
- Weekly archive retained 12 months, subject to the retention policy.
- Backups are encrypted at rest and copied to a separate failure domain.
- The audit ledger is append-only. Never TRUNCATE or restore by deleting rows;
  restore to a point in time and append corrective events.

## Restore drill

1. Provision an isolated PostgreSQL instance from the latest base backup.
2. Replay WAL to the chosen recovery point.
3. Create the non-owner billing_resilience_app role; do not run as owner.
4. Apply deploy/policy/audit_immutable.sql and confirm both triggers.
5. Run:
       scripts/verify-restore.sh postgresql://billing_resilience_app:...@host/db
6. Confirm checked rows equal the source count and mismatches is empty.
7. Smoke a replay-only workflow; confirm existing terminal keys produce
   STEP_REPLAYED and no action invocation.
8. Record restore start/end, recovery point, row count, verifier hash, and
   operator in the release evidence.

## SQLite reference drill

    cp state.db restored.db
    scripts/verify-restore.sh restored.db

Tamper test: copy the database, drop the audit triggers, mutate one row, and
confirm the verifier exits non-zero. A clean copy must exit zero.

## Checksum-chain re-verification

The verifier recomputes every event checksum from its canonical payload and
reports mismatched event IDs. A mismatch means the restored ledger is not the
ledger that was backed up; stop and restore from another recovery point.

## Cadence

Run a restore drill quarterly and after any schema, policy, or PostgreSQL major
version change. A failed drill blocks release until resolved.
