# Billing Resilience Compliance Map

| Control | Requirement | Artifact | Evidence / status |
|---|---|---|---|
| SOC 2 CC6.1 | Logical access restricts audit and state mutation | deploy/policy/audit_immutable.sql; deploy/scripts/provision-app-role.sql; billing_resilience/pg_audit.py | Non-owner role guard test; PG trigger tests; PASS |
| SOC 2 CC6.6 | Boundary protections against unauthorized changes | deploy/policy/audit_immutable.sql; tests/billing_resilience/test_pg_integration.py | UPDATE/DELETE/TRUNCATE rejected after grants added; PASS |
| SOC 2 CC7.2 | Monitoring of system components | observability/metrics.py; docs/billing-resilience/observability.md; tests/billing_resilience/test_metrics.py | Metrics/SLO/alert specification; lossy if prometheus extra not installed; design-time |
| SOC 2 CC7.3 | Evaluate security events and incidents | docs/billing-resilience/go-no-go.md; runbooks/billing-resilience.md | Incident and no-go review paths documented |
| SOC 2 CC8.1 | Change management with authorization and traceability | release commit; tag billing-resilience-v1.0.0; deploy/sbom.json; deploy/checksums.txt; docs/billing-resilience/signing.md | Commit/tag/SBOM/checksums; signing NOT MEASURED |
| GDPR Art. 5/32 | Integrity, confidentiality, and audit trail | billing_resilience/audit.py; billing_resilience/_canonical.py; tests/billing_resilience/test_runner.py | Append-only SHA-256 ledger; recursive redaction; PASS |
| GDPR Art. 30 | Records of processing / audit evidence | billing_resilience/audit.py; docs/billing-resilience/dr-and-backup.md | Event schema and retention guidance |
| Retention | Audit records retained per policy | docs/billing-resilience/dr-and-backup.md | 35-day base, 12-month weekly target; policy owner must confirm |
| Availability | RTO/RPO for the audit store | docs/billing-resilience/dr-and-backup.md; scripts/verify-restore.sh | RTO <= 1h, RPO <= 15m; local verifier drill only |

## Known gaps

- The compliance owner has not signed this map.
- Retention periods are targets; legal/records management must confirm them.
- Signing is NOT MEASURED because no cosign binary or GPG secret key exists.
- SOC 2 report evidence must be exported from the production monitoring system;
  local metrics tests are not production observations.
