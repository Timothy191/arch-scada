# Shadow Rollout Runbook

**Status:** harness ready; the seven-day window has **not** run.

1. Deploy the release image with `SKIP_MODE=shadow` and
   `OUTBOX_REQUIRED=true`. Keep production billing effects disabled.
2. Verify the deploy is in shadow mode and the outbox is configured. A missing
   outbox must refuse startup.
3. Run for seven consecutive days and at least 1,000 operations. Record every
   operation with `tracker.py` and fill `daily-report.md.tmpl` each day.
4. Review halts, replays, audit p99 latency, and alert noise daily. Escalate
   any unexplained classification, duplicate charge, or missing audit row.
5. At window close, export `operation_id,shadow_class,manual_class` for every
   operation and run:

       python scripts/release/shadow-rollout/compare.py \
         --input shadow.csv --min-ops 1000 --out shadow-report.md

   The gate requires 100% match. A single mismatch is FAIL.
6. Obtain Release lead, Security, Operations, and Consumer owner signatures on
   the CAB packet. A passing shadow report is necessary but not sufficient.
7. Flip to `SKIP_MODE=enforce` only in a separate approved change window.
8. Roll back to `SKIP_MODE=off` immediately on any duplicate charge or any
   classification that cannot be explained from the audit record.

Do not describe this runbook or the synthetic dry run as a completed
production shadow window.
