-- Database-level append-only policy for the billing audit ledger.
-- Apply after migrations/001_init.sql, as the schema owner.
--
-- The trigger blocks UPDATE/DELETE/TRUNCATE for every role, including the
-- table owner (unless the owner deliberately disables the trigger). The
-- REVOKE statements additionally deny the application role those privileges,
-- so a compromised application cannot rewrite history.

BEGIN;

CREATE OR REPLACE FUNCTION billing_resilience.reject_audit_mutation()
RETURNS trigger
LANGUAGE plpgsql
AS $$
BEGIN
    RAISE EXCEPTION 'audit_events is append-only: % rejected', TG_OP
        USING ERRCODE = 'insufficient_privilege';
END;
$$;

DROP TRIGGER IF EXISTS audit_events_no_update_delete
    ON billing_resilience.audit_events;
CREATE TRIGGER audit_events_no_update_delete
    BEFORE UPDATE OR DELETE ON billing_resilience.audit_events
    FOR EACH ROW
    EXECUTE FUNCTION billing_resilience.reject_audit_mutation();

DROP TRIGGER IF EXISTS audit_events_no_truncate
    ON billing_resilience.audit_events;
CREATE TRIGGER audit_events_no_truncate
    BEFORE TRUNCATE ON billing_resilience.audit_events
    FOR EACH STATEMENT
    EXECUTE FUNCTION billing_resilience.reject_audit_mutation();

-- Remove dangerous privileges from the application role if it exists.
-- PUBLIC never receives mutation rights on the ledger.
REVOKE UPDATE, DELETE, TRUNCATE ON billing_resilience.audit_events FROM PUBLIC;

DO $$
BEGIN
    IF EXISTS (SELECT 1 FROM pg_roles WHERE rolname = 'billing_resilience_app') THEN
        EXECUTE 'GRANT USAGE ON SCHEMA billing_resilience TO billing_resilience_app';
        EXECUTE 'REVOKE UPDATE, DELETE, TRUNCATE ON billing_resilience.audit_events FROM billing_resilience_app';
        EXECUTE 'GRANT SELECT, INSERT ON billing_resilience.audit_events TO billing_resilience_app';
        EXECUTE 'GRANT SELECT, INSERT, UPDATE ON billing_resilience.step_runs TO billing_resilience_app';
        EXECUTE 'GRANT SELECT, INSERT, UPDATE ON billing_resilience.workflow_cursors TO billing_resilience_app';
    END IF;
END
$$;

COMMIT;