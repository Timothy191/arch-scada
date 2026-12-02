-- Billing resilience reference schema for PostgreSQL 14+.
-- The runtime package ships a SQLite store; this migration is for the
-- production deployment path described in runbooks/billing-resilience.md.
--
-- Apply with: psql "$DATABASE_URL" -v ON_ERROR_STOP=1 -f 001_init.sql
-- Then apply policy/audit_immutable.sql as a separate, auditable step.

BEGIN;

CREATE SCHEMA IF NOT EXISTS billing_resilience;

CREATE TABLE IF NOT EXISTS billing_resilience.audit_events (
    id               UUID        PRIMARY KEY,
    occurred_at      TIMESTAMPTZ NOT NULL,
    operation_id     TEXT        NOT NULL CHECK (length(operation_id) > 0),
    step_index       INTEGER     NOT NULL CHECK (step_index >= 0),
    event_type       TEXT        NOT NULL CHECK (length(event_type) > 0),
    error_class      TEXT        CHECK (
        error_class IS NULL OR error_class IN (
            'BILLING_TERMINAL', 'TRANSIENT', 'NON_BILLING'
        )
    ),
    error_code       TEXT,
    http_status      INTEGER     CHECK (http_status IS NULL OR http_status BETWEEN 100 AND 599),
    sanitized_context JSONB      NOT NULL DEFAULT '{}'::jsonb,
    checksum         TEXT        NOT NULL CHECK (checksum ~ '^[0-9a-f]{64}$')
);

CREATE INDEX IF NOT EXISTS idx_audit_operation
    ON billing_resilience.audit_events (operation_id, step_index, occurred_at);

CREATE TABLE IF NOT EXISTS billing_resilience.step_runs (
    key          TEXT        PRIMARY KEY,
    operation_id TEXT        NOT NULL CHECK (length(operation_id) > 0),
    step_id      TEXT        NOT NULL CHECK (length(step_id) > 0),
    step_version INTEGER     NOT NULL CHECK (step_version >= 1),
    state        TEXT        NOT NULL CHECK (
        state IN ('PENDING','RUNNING','COMPLETED','SKIPPED_BILLING','FAILED')
    ),
    attempts     INTEGER     NOT NULL DEFAULT 0 CHECK (attempts >= 0),
    updated_at   TIMESTAMPTZ NOT NULL,
    error_class  TEXT,
    error_code   TEXT,
    UNIQUE (operation_id, step_id, step_version)
);

CREATE INDEX IF NOT EXISTS idx_step_runs_operation
    ON billing_resilience.step_runs (operation_id, state);

CREATE TABLE IF NOT EXISTS billing_resilience.workflow_cursors (
    operation_id    TEXT        PRIMARY KEY,
    next_step_index INTEGER     NOT NULL CHECK (next_step_index >= 0),
    updated_at      TIMESTAMPTZ NOT NULL
);

COMMENT ON TABLE billing_resilience.audit_events IS
    'Append-only billing audit ledger. Mutations are rejected by policy/audit_immutable.sql.';
COMMENT ON COLUMN billing_resilience.audit_events.checksum IS
    'SHA-256 over canonical sorted JSON of every field except checksum.';

COMMIT;