# Image Scan Record — billing-resilience:phase3-release

**Date:** 2026-12-02T08:33Z
**Image tag:** billing-resilience:phase3-release
**Image ID (Docker inspect):** sha256:438a6c022e06468e9de8576fe2bfd5a3f3ccfe3a7765fea57603eb32d56a1de3
**Saved archive SHA-256:** 275e29b10c15adc249e9426b160986a0d007d344ec077e2aa97d643144c5ec5a
**Scanner:** grype 0.87.0 (installed into /tmp/br-tools)
**Raw output:** docs/billing-resilience/evidence/grype-phase3-release.json
**Raw output SHA-256:** 7bd525d6fb07dc993395ed362b0a750af943951fc3a48d6e3c05ce678f0e707a

## Commands

    docker save billing-resilience:phase3-release -o /tmp/br-phase3-image.tar
    /tmp/br-tools/grype --version
    /tmp/br-tools/grype -q docker-archive:/tmp/br-phase3-image.tar -o json

Trivy was attempted first. The pinned download
https://github.com/aquasecurity/trivy/releases/download/v0.58.1/trivy_0.58.1_Linux-64bit.tar.gz
returned HTTP 404. Grype was installed successfully and used.

Docker inspect reports image ID sha256:438a6c02...; grype reports the saved
archive image ID as sha256:d8ffe4e7... and manifest digest
sha256:6619fbcc.... The scanned object is the archive produced by docker save
for the tag above. The discrepancy in reported IDs is recorded rather than
hidden; the archive hash is the durable identity for this scan.

## Severity summary

| Severity | Count |
|---|---:|
| CRITICAL | 0 |
| HIGH | 9 |
| MEDIUM | 19 |
| LOW | 4 |
| NEGLIGIBLE | 49 |
| UNKNOWN | 10 |
| **Total matches** | **91** |

## HIGH findings

| CVE / GHSA | Package | Installed | Fixed version | Type |
|---|---|---|---|---|
| GHSA-58pv-8j8x-9vj2 | jaraco-context | 5.3.0 | not published | python |
| CVE-2026-0915 | libc-bin | 2.41-12+deb13u5 | not published | deb |
| CVE-2026-0861 | libc-bin | 2.41-12+deb13u5 | not published | deb |
| CVE-2025-15281 | libc-bin | 2.41-12+deb13u5 | not published | deb |
| CVE-2026-0915 | libc6 | 2.41-12+deb13u5 | not published | deb |
| CVE-2026-0861 | libc6 | 2.41-12+deb13u5 | not published | deb |
| CVE-2025-15281 | libc6 | 2.41-12+deb13u5 | not published | deb |
| CVE-2025-13836 | python | 3.11.18 | not published | binary |
| GHSA-8rrh-rw8j-w5fx | wheel | 0.45.1 | not published | python |

## Result

**IMAGE_SCAN=FAIL.** Nine HIGH findings are present. No CRITICAL findings
were reported. Under the Phase 4 escalation rule E6, work stops here and the
package is **GO-CANDIDATE NOT READY**. This record does not approve a risk
acceptance and does not convert the findings into a PASS.

## Required remediation

1. Rebuild the runtime image on a patched base digest:
       FROM python:3.11-slim@sha256:<patched-digest>
2. Upgrade bundled build tooling in the image (pip, wheel, setuptools) and
   remove jaraco-context from the runtime layer if it is not required.
3. Re-scan the rebuilt image with scripts/release/scan-image.sh.
4. If no fixed package exists, require a written Security risk acceptance for
   each remaining HIGH finding before the CAB can sign. Do not suppress the
   findings in the scanner configuration.
5. Record the new image ID, checksums, and scan JSON; do not overwrite this
   failed record.

## Reproduce

    SCANNER=grype scripts/release/scan-image.sh billing-resilience:phase3-release

The wrapper exits non-zero when CRITICAL or HIGH findings exist.


## Phase 5 rescan — remediated image

**Date:** 2026-12-02
**Image:** `billing-resilience:phase5-remediated`
**Manifest digest:** `sha256:7cdb157d378af119b42020ecc94f9e768b8bf771883d990179e0ee48199afef4`
**Scanner:** grype 0.87.0
**Raw output:** `docs/billing-resilience/evidence/grype-phase5-remediated.json`
**Raw output SHA-256:** `2f302a7ca30f1ab16723a244526b9d83b3cb329bee7eb7e9fac5ab836a6635e8`

| Severity | Count |
|---|---:|
| CRITICAL | 0 |
| HIGH | 1 |
| MEDIUM | 15 |
| LOW | 1 |
| NEGLIGIBLE | 0 |
| UNKNOWN | 0 |

The only HIGH is `CVE-2025-13836` reported against Python 3.11.18. NVD lists
the fixed range as Python 3.11.15 and later, so this is a disputed scanner
false positive. It is not suppressed. A prepared, unsigned Security acceptance
page exists at `docs/billing-resilience/risk-acceptance-template.md`.

**IMAGE_SCAN=FAIL — acceptance prepared, unsigned. Becomes CONDITIONAL only
after Security signs.**

