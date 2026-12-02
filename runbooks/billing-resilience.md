# Billing Resilience Runbook

Owner: billing platform on-call. Escalate billing-account decisions to the
billing owner; do not retry a terminal billing failure.

## 1. Signals

| Signal | Meaning | First action |
| --- | --- | --- |
| `SKIPPED_BILLING` audit event | Terminal billing failure; workflow continued | Confirm classification and notify billing owner |
| `TransientStepError` | 429/5xx; step left `PENDING` | Retry the operation after backoff |
| `WorkflowHaltedError` | A prior `FAILED` step is still blocking | Fix the cause, then start a new operation |
| `AuditWriteError` | Checkpoint/audit could not commit | Halt writes; check disk and database health |
| checksum mismatch | Out-of-band audit tampering/corruption | Declare integrity incident; preserve database |

The package does not emit metrics. Instrument `result.skipped`,
`TransientStepError`, `AuditWriteError`, and `verify_checksums()` in the host
application.

## 2. Triage queries (PostgreSQL)

```sql
SELECT occurred_at, step_index, event_type, error_class, error_code,
       http_status, sanitized_context
FROM billing_resilience.audit_events
WHERE operation_id = $1
ORDER BY occurred_at, step_index;

SELECT key, step_id, step_version, state, attempts, error_class, error_code,
       updated_at
FROM billing_resilience.step_runs
WHERE operation_id = $1
ORDER BY key;

SELECT next_step_index, updated_at
FROM billing_resilience.workflow_cursors
WHERE operation_id = $1;
```

For SQLite, run the equivalent query with the `sqlite3` CLI; the schema and
column names are the same.

## GitHub Actions account lock

A workflow can fail before any checkout, setup, or `run:` step starts with an
account-level billing message such as:

> The job was not started because your account is locked due to a billing issue.

This is a GitHub server-side admission rejection. It is **not** a workflow
failure, so repository code cannot catch it, `if:` guards cannot run, and a
retry step cannot execute. Do not edit CI YAML to work around it.

Detection: `billing_resilience.preflight.classify_preflight_failure(reason)`
returns `BILLING_TERMINAL` with code `account_lock_billing` and
`retryable=False`.

Remediation is a billing-owner action:

1. Open the failed run URL and copy the exact pre-run message and timestamp.
2. Update the payment method or raise the spending limit in the GitHub
   account/organization billing settings.
3. If billing settings are correct, open a GitHub Support ticket with the
   failed run URL and the pre-run message. Only GitHub can clear a
   server-side account lock.
4. Re-run the workflow only after the billing owner confirms the lock is
   cleared. A retry before then will be rejected again before steps run.

The package cannot fix this condition and no application-side fallback can
skip a job that GitHub never admitted.

## 3. Billing skip

A `SKIPPED_BILLING` row is a terminal decision, not a transient outage.

1. Verify the audit row has `error_class = 'BILLING_TERMINAL'` and a known
   `error_code` or HTTP 402.
2. Notify the billing/account owner with the operation ID and timestamp.
3. Do **not** reset or replay the key to force a retry.
4. After the account is repaired, start a new operation ID for the affected
   business action. Keep the old operation as the audit record.

## 4. Transient failure

The step is `PENDING` and the cursor did not advance.

1. Confirm the provider/status page and apply backoff.
2. Call `run()` again with the identical operation ID and steps.
3. The attempt counter increments and the idempotency key stays the same.
4. Do not change `step_id` or `version` to force a retry.

The package does not schedule retries. The host scheduler owns the retry
budget and dead-letter policy.

## 5. Non-billing failure

The step is `FAILED`; the original exception propagated.

1. Inspect the audit row and application logs; `FAILED` is never retried
   automatically.
2. Fix the data or dependency defect.
3. Start a new operation ID. Do not mutate a `SKIPPED_BILLING` or `FAILED`
   state by hand unless an incident review explicitly approves a documented
   repair.

## 6. Crash recovery

1. Re-run the same operation ID and same ordered steps.
2. A `RUNNING` step is re-entered with `attempt + 1`; `COMPLETED` and
   `SKIPPED_BILLING` keys are replayed without calling the action.
3. If the process died after the external side effect but before `COMPLETED`,
   the action may be called again. Check the downstream system's idempotency
   key (`operation_id:step_id:vN`) before manual intervention.
4. If the operation uses the opt-in outbox, run `Outbox.drain()` after
   recovery. A row left `PENDING` is retried with the same key; a row marked
   `APPLIED` is never applied again. Rows with `attempts > 1` and a
   `last_error` indicate a downstream failure, not duplicate delivery.

## 7. Audit integrity incident

1. Stop workflow writes immediately.
2. Run `store.verify_checksums()` and record the report.
3. Preserve the database and WAL files; do not run `VACUUM` or delete rows.
4. Restore the last verified backup if corruption is confirmed.
5. A checksum mismatch after a deliberate DBA change is still an incident;
   document who changed what and why.

## 8. Deployment and rollback

1. Apply `deploy/migrations/001_init.sql` as the schema owner.
2. Apply `deploy/policy/audit_immutable.sql`; verify both triggers exist:

   ```sql
   SELECT tgname FROM pg_trigger
   WHERE tgrelid = 'billing_resilience.audit_events'::regclass
     AND NOT tgisinternal;
   ```

3. Create `billing_resilience_app` with `LOGIN`, grant `CONNECT` on the
   database, and run the policy. It grants schema usage and only
   SELECT/INSERT on the ledger plus SELECT/INSERT/UPDATE on state.
4. Point the adapter at the non-owner DSN:

   ```bash
   pip install 'billing-resilience[postgres]'
   export BILLING_RESILIENCE_PG_DSN='postgresql://billing_resilience_app:...@db/app'
   ```

   Use `billing_resilience.pg_store.PgWorkflowStore`; do not connect as the
   schema owner.
5. Prove the triggers, not merely the grants. In a disposable staging
   database, temporarily grant the app role UPDATE/DELETE/TRUNCATE and
   confirm each returns SQLSTATE `42501` with `append-only` in the message,
   then remove the grants. The integration suite does this automatically.
6. Run the image with `--read-only`, a writable volume for
   `/var/lib/billing-resilience`, and no root user.
7. Roll back the application image only. **Never** drop the audit ledger or
   re-enable UPDATE/DELETE to "fix" a workflow. The ledger is forward-only.

Backup:

```bash
sqlite3 var/billing.db ".backup 'backup/billing-$(date +%Y%m%dT%H%M%S).db'"
```

## 9. Verification after recovery

* `verify_checksums().valid` is true.
* The cursor is at the expected index, or at the end for a completed run.
* No `FAILED` or `RUNNING` row remains for an operation that should be done.
* Replayed keys produced `STEP_REPLAYED`, not new action executions.
* Billing skips have a recorded error class/code/status and a notified owner.
