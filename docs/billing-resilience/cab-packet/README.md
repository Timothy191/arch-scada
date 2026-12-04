# CAB Packet — billing-resilience v1.0.0

**Status: GO-CANDIDATE — NOT GO. All five signatures are blank.**
**Image gate: FAIL pending Security signature** — one disputed scanner HIGH
(`CVE-2025-13836`) has an unsigned acceptance page. It becomes CONDITIONAL only
after Security signs.

**Release identity:** commit `0d832ce9d`, annotated tag
`billing-resilience-v1.0.0`, image manifest
`sha256:7cdb157d378af119b42020ecc94f9e768b8bf771883d990179e0ee48199afef4`.

## Packet contents

| Document | Purpose |
|---|---|
| `signoff.md` | Signature index and decision record |
| `signoff-release-lead.md` | Release evidence and gate ownership |
| `signoff-security.md` | Security risk acceptance and image disposition |
| `signoff-operations.md` | Shadow/rollback/DR readiness |
| `signoff-consumer.md` | Downstream dedup contract |
| `signoff-cab-chair.md` | Final CAB decision |

## Gate summary

| Gate | Result |
|---|---|
| Functional, SQLite, PostgreSQL | PASS (76 tests, including live PG on musl) |
| Static analysis | PASS |
| Wheel build/install | PASS |
| Image smoke, non-root, read-only | PASS |
| Image scan | FAIL pending signature (0 CRITICAL, 1 HIGH disputed, acceptance unsigned) |
| Signing | NOT MEASURED |
| GitHub Actions | NOT MEASURED (external billing lock) |
| CI fallback `ci/run-all.sh` | PASS, 15/15 |
| Shadow window | NOT RUN (kit and dry runs prepared) |
| Production RTO/RPO | NOT MEASURED (local drill PASS) |
| Consumer contract | UNSIGNED |
| Compliance owner | UNSIGNED |

A CAB member must not treat this packet as signed or as GO. Only a human CAB
may sign GO.
