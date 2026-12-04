# CAB Sign-off — Consumer owner

**Decision: [ ] GO  [ ] NO-GO  [ ] DEFER**

**Name:** ______________________________

**Role:** Consumer owner

**Date (UTC):** ______________________________

**Signature:** _______________________________________

## Consumer attestation

- The consumer has implemented a persistent dedup table keyed on
  `operation_id:step_id:vN`.
- The consumer test proves dedup-before-effect, duplicate result return, and
  monotonic terminal state.
- The consumer accepts the at-least-once boundary and will never treat a
  retry as a second charge.
- The signed contract copy and its SHA-256 are attached to this page.

**Consumer / service:** ______________________________

**Contract SHA-256:** ______________________________


Signing attests that this role reviewed the evidence in the CAB packet and
accepts the residual items listed for that role. A signature is not a waiver
of any unlisted item.
