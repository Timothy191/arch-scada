# CAB Sign-off — Security

**Decision: [ ] GO  [ ] NO-GO  [ ] DEFER**

**Name:** ______________________________

**Role:** Security

**Date (UTC):** ______________________________

**Signature:** _______________________________________

## Security attestation

- Image scan is FAIL pending this signature; it becomes CONDITIONAL only after
  Security signs. There are 0 CRITICAL and 1 HIGH (`CVE-2025-13836`).
- The HIGH is disputed because NVD lists the fixed range as Python 3.11.15+
  and the runtime is 3.11.18. It is not suppressed.
- Security must either sign
  `docs/billing-resilience/risk-acceptance-template.md` or keep the image at
  FAIL. No other role may sign that page.
- The musl base change was validated by 76 passing tests, including live
  PostgreSQL 16.15 adapter tests under Alpine.


Signing attests that this role reviewed the evidence in the CAB packet and
accepts the residual items listed for that role. A signature is not a waiver
of any unlisted item.
