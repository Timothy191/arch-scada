# Billing Resilience Rollback

## Objectives

| Item | Target |
|---|---|
| Time to rollback | <= 15 minutes |
| Data loss | none |
| Audit ledger action | append-only corrective events; never truncate |
| Default post-rollback skip mode | off (fail closed) |

## Version pin

Pin the release by tag billing-resilience-v1.0.0 and record the image digest in
deploy/checksums.txt. Never deploy a mutable latest tag.

    docker pull registry.example/billing-resilience@sha256:<digest>
    kubectl set image deployment/billing-resilience app=<image>@sha256:<digest>

## Rollback procedure

1. Announce the rollback and freeze new billing operations.
2. Set SKIP_MODE=off on the running deployment. This changes BILLING_TERMINAL
   handling from skip-and-continue to halt, so no billing failure can be
   silently absorbed while the version is being replaced.
3. Wait for in-flight steps to finish or crash; the append-only audit ledger
   records the outcome.
4. Deploy the previously signed image digest.
5. Verify:
   - python -m pytest tests/billing_resilience/test_feature_flags.py -q
   - scripts/verify-restore.sh <database>
   - replay a known terminal operation; confirm STEP_REPLAYED and no action call
6. Re-enable the intended SKIP_MODE only after the rollback review. Do not
   re-enable enforce just to clear an alert.

## Shadow mode

SKIP_MODE=shadow classifies BILLING_TERMINAL failures but halts instead of
skipping. It records the would-have-skipped code in
billing_resilience_shadow_skip_total and in STEP_FAILED context. Use it for
side-by-side validation, not as a production skip mode.

## 7-day shadow rollout doctrine

1. Deploy with SKIP_MODE=shadow and OUTBOX_REQUIRED=true.
2. Run classification side-by-side with manual billing review for 7 days.
3. Collect at least 1,000 operations, including every BILLING_TERMINAL code.
4. Require 100% match between the module classification and manual review.
5. Review halt volume, replay count, audit latency, and paging noise.
6. Obtain Release lead, Security, Ops, and Consumer owner sign-off.
7. Change to SKIP_MODE=enforce in a separate change window.
8. Roll back to off immediately if any unexplained charge or duplicate occurs.

## Data safety

The audit store is append-only. Never TRUNCATE, DELETE, or restore by dropping
rows. A wrong decision is corrected with a new corrective audit event that
references the original operation. PostgreSQL policies remain in force during
rollback.

## Rollback test

tests/billing_resilience/test_feature_flags.py proves SKIP_MODE=off halts a
BILLING_TERMINAL step with STEP_FAILED and never writes STEP_SKIPPED_BILLING.
