# Security Risk Acceptance — CVE-2025-13836

**Status:** UNSIGNED — this page is prepared for Security signature. It is not
an acceptance until a human signs it.

| Field | Value |
|---|---|
| Advisory | CVE-2025-13836 |
| Scanner | grype 0.87.0 |
| Package reported | python 3.11.18 |
| Image | billing-resilience:phase5-remediated |
| Image digest | sha256:7cdb157d378af119b42020ecc94f9e768b8bf771883d990179e0ee48199afef4 |
| Scan artifact | docs/billing-resilience/evidence/grype-phase5-remediated.json |

## Reachability analysis

The module does not import `http.client`, `urllib`, `requests`, or any
network client. A repository search found no HTTP client call path in
`billing_resilience` or `observability`. The vulnerable behavior described by
CVE-2025-13836 is excessive response buffering when a caller uses
`http.client` without a read amount. That path is not reachable from this
package.

NVD lists CVE-2025-13836 as fixed before Python 3.11.15. The release runtime
is Python 3.11.18. The grype finding is therefore treated as a scanner
version-range false positive, not as a live vulnerability. This page records
that dispute rather than suppressing the scanner row.

## Compensating controls

- Runtime is non-root UID 10001.
- Root filesystem is read-only; only `/tmp` tmpfs is writable.
- pip, wheel, setuptools, jaraco-context, and ensurepip are absent.
- The module exposes no server or outbound HTTP client.
- Deployment network policy should deny unnecessary egress; the consumer
  remains responsible for enforcing it.

## Disposition

If Security agrees with the false-positive analysis, sign below. If Security
does not agree, the image remains FAIL and the package must not proceed.

**Security owner name:** ______________________________

**Role:** ______________________________

**Date:** ______________________________

**Decision:** [ ] Accept scanner false positive  [ ] Reject — image remains FAIL

**Signature:** _______________________________________

**Re-review date:** ______________________________
