# Billing Resilience Database Provisioning

## Role creation

Run as a PostgreSQL administrator. The application must never connect as the
schema owner or a superuser.

    psql "$ADMIN_DSN" -v ON_ERROR_STOP=1 \
      -f deploy/scripts/provision-app-role.sql

The SQL is idempotent: it creates billing_resilience_app only if absent and
re-grants CONNECT/USAGE. It does not embed a password.

Set the password out of band:

    ALTER ROLE billing_resilience_app PASSWORD :'app_password';

Use a secret manager; never commit the password or put it in a shell history.

## Required grants

| Object | Privilege | Source |
|---|---|---|
| database | CONNECT | provision-app-role.sql |
| schema billing_resilience | USAGE | policy + provisioning SQL |
| audit_events | SELECT, INSERT | deploy/policy/audit_immutable.sql |
| step_runs | SELECT, INSERT, UPDATE | deploy/policy/audit_immutable.sql |
| workflow_cursors | SELECT, INSERT, UPDATE | deploy/policy/audit_immutable.sql |

The policy revokes UPDATE, DELETE, TRUNCATE on audit_events and installs
BEFORE UPDATE/DELETE and BEFORE TRUNCATE triggers. Triggers are the
independent control; grants alone are not accepted as evidence.

## Secret rotation

1. Create a new password in the secret manager.
2. ALTER ROLE billing_resilience_app PASSWORD with the new secret.
3. Roll application pods in a controlled batch.
4. Verify new connections with SELECT current_user.
5. Revoke the old secret and confirm no session still uses it.
6. Record the rotation time and operator in the change ticket.

## Pool sizing

Start with pgbouncer transaction pooling and:

- max_client_conn = 4 x peak application workers
- default_pool_size = min(2 x PostgreSQL CPU cores, 40)
- reserve 5 connections for migrations and health checks
- statement_timeout = 30s; idle_in_transaction_session_timeout = 60s

Measure p99 checkpoint latency and pool wait before increasing. Do not raise
pool size to hide an audit-write bottleneck.

## Failover

1. Confirm synchronous replication or managed high-availability state.
2. Promote the standby and update the writer endpoint in the secret/config store.
3. Run the restore verifier against the promoted database.
4. Confirm both audit triggers exist before restoring traffic.
5. Roll application pods; keep SKIP_MODE=off until the audit check passes.
6. Record RTO/RPO actuals and any audit gap.

## Provisioning evidence

The local release gate applied the migration and policy to PostgreSQL 16.15,
created billing_resilience_app as a non-owner login, proved CONNECT, and
executed the provisioning SQL twice. See docs/billing-resilience/go-no-go.md.
