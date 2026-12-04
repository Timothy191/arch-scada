-- Portable dedup ledger for billing_resilience consumers.
-- Key is the stable operation_id:step_id:vN value. State is monotonic:
-- PENDING -> APPLIED or FAILED, and a terminal key is never reopened.
CREATE TABLE IF NOT EXISTS billing_effect_dedup (
    dedup_key      TEXT PRIMARY KEY,
    operation_id   TEXT NOT NULL,
    step_id        TEXT NOT NULL,
    version        INTEGER NOT NULL CHECK (version >= 1),
    state          TEXT NOT NULL DEFAULT 'PENDING'
                   CHECK (state IN ('PENDING', 'APPLIED', 'FAILED')),
    result_json    TEXT,
    created_at     TEXT NOT NULL DEFAULT CURRENT_TIMESTAMP,
    terminal_at    TEXT
);

-- Consumers must execute this check and the insert in the same transaction
-- that performs the side effect, or use their provider's idempotency key.
CREATE UNIQUE INDEX IF NOT EXISTS billing_effect_dedup_key_uq
    ON billing_effect_dedup (dedup_key);
