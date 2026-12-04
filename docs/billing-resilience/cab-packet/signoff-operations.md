# CAB Sign-off — Operations

**Decision: [ ] GO  [ ] NO-GO  [ ] DEFER**

**Name:** ______________________________

**Role:** Operations

**Date (UTC):** ______________________________

**Signature:** _______________________________________

## Operations attestation

- Rollback guide and feature-flag tests are present.
- The shadow kit passed a synthetic 1,000-operation PASS and a seeded FAIL dry
  run. The seven-day production shadow window has **not** run.
- A local restore drill measured RTO 0.535 s and RPO 0.289 s over 5,000 audit
  events. This is not a production measurement.
- Operations must not enable `SKIP_MODE=enforce` until the shadow window is
  complete and reviewed.


Signing attests that this role reviewed the evidence in the CAB packet and
accepts the residual items listed for that role. A signature is not a waiver
of any unlisted item.
