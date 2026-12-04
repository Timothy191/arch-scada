# CAB Sign-off — Release lead

**Decision: [ ] GO  [ ] NO-GO  [ ] DEFER**

**Name:** ______________________________

**Role:** Release lead

**Date (UTC):** ______________________________

**Signature:** _______________________________________

## Release lead attestation

- Release identity is commit `0d832ce9d` and annotated tag
  `billing-resilience-v1.0.0`; the tag is not moved.
- The wheel, SBOM, image, scan record, and checksums match the provenance
  anchor.
- `ci/run-all.sh` passed 15/15 on a clean checkout.
- GitHub Actions is NOT MEASURED because of the external billing lock; the
  alternative gate is adopted in `docs/billing-resilience/ci-adoption-record.md`.
- Signing is NOT MEASURED. No signature is claimed until a verified bundle
  exists.


Signing attests that this role reviewed the evidence in the CAB packet and
accepts the residual items listed for that role. A signature is not a waiver
of any unlisted item.
