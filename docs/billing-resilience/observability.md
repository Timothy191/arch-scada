# Billing Resilience Observability and SLOs

## Status

Metric names and SLO targets are design-time specifications. The targets are
not observed production measurements. Local benchmark evidence is in
benchmarks/benchmark_billing_resilience.py and the release report.

prometheus_client is optional: install billing-resilience[prometheus]. Without
it, observability/metrics.py exposes safe no-ops and the workflow does not fail.

## Metrics

| Metric | Type | Labels | Meaning |
|---|---|---|---|
| billing_resilience_classifications_total | counter | class | Step failures by classification class |
| billing_resilience_skipped_total | counter | code | Billing-terminal steps actually skipped |
| billing_resilience_shadow_skip_total | counter | code | Steps that would have been skipped in shadow mode |
| billing_resilience_audit_write_seconds | histogram | none | Audit append commit latency |
| billing_resilience_checkpoint_seconds | histogram | none | Checkpoint commit latency |
| billing_resilience_halted_total | counter | class | Workflows halted by fail-closed handling |
| billing_resilience_replay_total | counter | none | Terminal steps replayed without invoking actions |

## SLOs

| SLO | Target | Measurement |
|---|---|---|
| Non-billing step success | 99.9% over 30 days | completed / (completed + halted non-billing) |
| Audit write latency | p99 < 50 ms | audit_write_seconds histogram |
| Checkpoint latency | p99 < 100 ms | checkpoint_seconds histogram |
| Duplicate charge rate | 0 accepted duplicates | downstream reconciliation |
| Replay safety | 100% of terminal replays avoid action invocation | replay tests + replay counter |

Latency targets are deliberately above the local reference baseline
(audit append p99 0.028 ms; checkpoint p99 0.045 ms under SQLite FULL
durability) to leave room for network and PostgreSQL commit variance.

## Alerts

| Alert | Condition | Severity |
|---|---|---|
| AuditWriteLatencyHigh | histogram_quantile(0.99, audit_write_seconds) > 0.05 for 10m | page |
| CheckpointLatencyHigh | histogram_quantile(0.99, checkpoint_seconds) > 0.1 for 10m | page |
| HaltRateHigh | increase(halted_total[5m]) > 0 and not classified as expected maintenance | page |
| BillingSkipSpike | increase(skipped_total[15m]) > 3x 7-day median | ticket |
| ShadowMismatchReviewDue | shadow_skip_total > 1000 and no sign-off within 7 days | ticket |
| ReplaySpike | increase(replay_total[1h]) > 10x 7-day median | ticket |
| NoClassifications | rate(classifications_total[15m]) == 0 during business hours | ticket |

Use multi-window burn-rate alerts for the 99.9% availability SLO: 2% budget
consumed in 1 hour (fast burn, page) and 5% in 6 hours (slow burn, ticket).

## Dashboard specification

1. Classification volume by class and code (stacked time series).
2. Skip rate and shadow skip rate, with 7-day comparison.
3. Audit and checkpoint p50/p95/p99 latency panels.
4. Halt count and top halt codes.
5. Replay count and terminal-state distribution.
6. SLO budget remaining (30-day rolling) and burn rate.
7. PostgreSQL connection pool saturation and commit latency.

## Feature-flag matrix

| SKIP_MODE | BILLING_TERMINAL behaviour | Audit event | Use |
|---|---|---|---|
| off | Halt; do not skip | STEP_FAILED with skip_mode=off | Incident rollback / fail closed |
| shadow | Halt; record would-have-skipped | STEP_FAILED with skip_mode=shadow | 7-day side-by-side validation |
| enforce | Skip and continue | STEP_SKIPPED_BILLING | Only after go/no-go sign-off |

The default is enforce to preserve pre-flag behaviour. Production rollout must
still start in shadow and require sign-off before enforce.
