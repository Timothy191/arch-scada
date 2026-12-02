-- Idempotent application-role provisioning for billing_resilience.
-- Run as a PostgreSQL administrator; does not set a password.
DO $$
BEGIN
    IF NOT EXISTS (SELECT 1 FROM pg_roles WHERE rolname = 'billing_resilience_app') THEN
        CREATE ROLE billing_resilience_app LOGIN NOSUPERUSER NOCREATEDB NOCREATEROLE;
    END IF;
END
$$;

DO $$
BEGIN
    EXECUTE format(
        'GRANT CONNECT ON DATABASE %I TO billing_resilience_app',
        current_database()
    );
END
$$;

GRANT USAGE ON SCHEMA billing_resilience TO billing_resilience_app;
