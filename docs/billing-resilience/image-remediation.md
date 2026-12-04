# Image Remediation — Phase 5

**Image:** `billing-resilience:phase5-remediated`
**Manifest digest:** `sha256:7cdb157d378af119b42020ecc94f9e768b8bf771883d990179e0ee48199afef4`
**Base:** `python:3.11.18-alpine3.24` pinned at
`sha256:7fbad8e4652eae0186429a6f26cf5b23e27e8c6fd7ac4d0cfd7a6988cdeea1e1`
**Scan:** grype 0.87.0, CRITICAL 0, HIGH 1, MEDIUM 15, LOW 1,
NEGLIGIBLE 0, UNKNOWN 0.
**Gate:** FAIL pending Security signature. One scanner HIGH remains and the
prepared acceptance page is unsigned, so the strict governing rule does not
permit PASS or CONDITIONAL. It becomes CONDITIONAL only after Security signs.

## Disposition of Phase 4 HIGH findings

| Advisory | Package | Installed | Upstream fix | Runtime-reachable? | Disposition |
|---|---|---|---|---|---|
| GHSA-58pv-8j8x-9vj2 | jaraco-context | 5.3.0 | 6.1.0 | No — build-only; removed from runtime stage | eliminated-by-construction |
| GHSA-8rrh-rw8j-w5fx | wheel | 0.45.1 | 0.46.2 | No — build-only; removed from runtime stage | eliminated-by-construction |
| CVE-2026-0915 | libc-bin | 2.41-12+deb13u5 | none published | No — glibc absent on musl runtime | eliminated-by-base-update |
| CVE-2026-0915 | libc6 | 2.41-12+deb13u5 | none published | No — glibc absent on musl runtime | eliminated-by-base-update |
| CVE-2026-0861 | libc-bin | 2.41-12+deb13u5 | none published | No — glibc absent on musl runtime | eliminated-by-base-update |
| CVE-2026-0861 | libc6 | 2.41-12+deb13u5 | none published | No — glibc absent on musl runtime | eliminated-by-base-update |
| CVE-2025-15281 | libc-bin | 2.41-12+deb13u5 | upstream commit only | No — glibc absent on musl runtime | eliminated-by-base-update |
| CVE-2025-15281 | libc6 | 2.41-12+deb13u5 | upstream commit only | No — glibc absent on musl runtime | eliminated-by-base-update |
| CVE-2025-13836 | python | 3.11.18 | NVD: fixed before 3.11.15 | No — module has no `http.client` path | risk-acceptance-prepared (disputed false positive) |

## Base change

| | Phase 3 | Phase 5 |
|---|---|---|
| Base | `python:3.11-slim` (Debian trixie) | `python:3.11.18-alpine3.24` |
| Digest | floating tag | `sha256:7fbad8e4...` |
| libc | glibc 2.41 | musl |
| Build tooling | present at runtime | removed |
| Runtime size | ~125 MB | ~84 MB |
| Runtime user | 10001 | 10001 |

The Alpine/musl choice was not made solely to evade a scanner. Before adoption
the complete 76-test suite, including six live PostgreSQL 16.15 adapter tests,
was executed inside `python:3.11.18-alpine3.24` with `psycopg[binary]`; all
76 passed. The release runtime itself has no PyPI dependencies.

## Reachability

- `jaraco-context`, `wheel`, `pip`, `setuptools`: build stage only. The
  runtime stage deletes them and `python -m pip` fails.
- `glibc` advisories: the runtime uses musl; those packages do not exist.
- `CVE-2025-13836`: the module imports no HTTP client and exposes no network
  listener. NVD lists the CVE as fixed before Python 3.11.15; 3.11.18 is
  outside the vulnerable range. Grype's finding is recorded as a disputed
  false positive, not suppressed.

## Smoke evidence

```text
$ docker run --rm --read-only --tmpfs /tmp billing-resilience:phase5-remediated
1.0.0
$ docker run ... id -u
10001
$ docker run ... python -m pip --version
/usr/local/bin/python: No module named pip
```

The read-only root smoke writes only to `/tmp`. The container runs as
UID/GID 10001 and contains no build tooling.

## Residual risk

One scanner HIGH remains, covered by the unsigned
`docs/billing-resilience/risk-acceptance-template.md`. Until Security signs
it, the image gate is **not cleared** and the package is not a GO.

## Evidence hashes

- Scan JSON: `2f302a7ca30f1ab16723a244526b9d83b3cb329bee7eb7e9fac5ab836a6635e8`
- Scan wrapper: `847d6fec00eee59fd806d242884e6fd8e6f65df8c5566cc065ae7dcedc388916`
- Rescan wrapper: see `deploy/checksums.txt`
