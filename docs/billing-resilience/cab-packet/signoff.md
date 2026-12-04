# CAB Sign-off Index — billing-resilience v1.0.0

**No signature on this page is real. All fields are blank.**

| Role | Page | Decision | Signature | Date |
|---|---|---|---|---|
| Release lead | `signoff-release-lead.md` | __________ | __________ | __________ |
| Security | `signoff-security.md` | __________ | __________ | __________ |
| Operations | `signoff-operations.md` | __________ | __________ | __________ |
| Consumer owner | `signoff-consumer.md` | __________ | __________ | __________ |
| CAB chair | `signoff-cab-chair.md` | __________ | __________ | __________ |

## Rules

- GO requires all five signatures and zero unresolved FAIL gate.
- Security signs the image risk acceptance separately in
  `docs/billing-resilience/risk-acceptance-template.md`; that signature is a
  precondition, not a substitute for the Security CAB signature.
- The consumer signature is valid only for the consumer named on the page; it
  does not bind any other money-moving consumer.
- A `NO-GO` or withheld signature keeps the release at GO-CANDIDATE.
- Signatures are dated UTC and retained with the packet.

## Evidence anchor

The provenance anchor and combined SHA-256 are in
`docs/billing-resilience/provenance-anchor.md`. Verify it before signing.
