# CI Adoption Record — billing-resilience-v1.0.0

**Date:** 2026-12-02
**Status:** READY-TO-SIGN — Release lead and Security signature required.

## What happened

GitHub Actions is **NOT MEASURED**. The repository's GitHub account is under an
external billing lock. The failure occurs before any workflow step starts, so
no repository change, workflow edit, runner label, or permissions change can
make it run. This condition pre-dates the billing_resilience work.

The failed GitHub run URL must be supplied by the repository billing owner; it
is not invented here.

## Canonical release gate

The release CI record is the runner-agnostic gate:

    git archive --format=tar HEAD | tar -x -C /tmp/br-clean
    cd /tmp/br-clean
    python3.11 -m venv .venv
    . .venv/bin/activate
    bash ci/run-all.sh

Result from the Phase 3 clean checkout at tag `billing-resilience-v1.0.0`:
**15/15 gates PASS** on Python 3.11.16. `.gitlab-ci.yml` invokes the same
script and is the alternative hosted runner when GitHub is unavailable.

## What this record proves

- The canonical gate is reproducible from a clean checkout, not from a
  developer worktree.
- It covers lint, format, typing, tests with and without PostgreSQL, wheel
  build/install, Docker build, pip-audit, gitleaks, SBOM presence, checksums,
  restore verification, and provisioning SQL.
- The same command is usable by any CI runner.

## What this record does not prove

- It does **not** claim GitHub Actions ran.
- It does **not** substitute for a GitHub status check in branch protection.
- It does **not** prove production parity beyond the clean-checkout test.
- It does **not** override the external billing lock.

## GitHub remediation path

1. Billing owner updates the payment method or removes the spending limit on
   the GitHub account that owns the repository.
2. Billing owner opens the failed Actions URL, records the run ID and the
   billing error, and confirms the account is unlocked.
3. If the lock persists, the billing owner contacts GitHub Support with the
   failed run URL and the account/billing details. No repository change can
   fix an account-level billing lock.
4. Re-run the workflow and attach the successful run URL to this record.

## Signatures

By signing, the Release lead adopts `ci/run-all.sh` as the release gate for
this release, and Security accepts that GitHub is NOT MEASURED for the stated
external reason.

**Release lead name:** ______________________________

**Release lead signature:** ______________________________  **Date:** __________

**Security approver name:** ______________________________

**Security signature:** ______________________________  **Date:** __________
