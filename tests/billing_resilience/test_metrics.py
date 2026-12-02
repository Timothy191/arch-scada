"""Tests for optional Prometheus metrics and the zero-dependency fallback."""

from __future__ import annotations

from observability import metrics


def test_metric_helpers_are_safe_without_prometheus() -> None:
    metrics.observe_classification("BILLING_TERMINAL")
    metrics.observe_skip("insufficient_quota")
    metrics.observe_shadow_skip("insufficient_quota")
    metrics.observe_halted("NON_BILLING")
    metrics.observe_replay()
    metrics.observe_audit_write(0.002)
    metrics.observe_checkpoint(0.003)


def test_noop_metric_accepts_labels_and_writes() -> None:
    metric = metrics._NoopMetric()
    metric.labels(code="x").inc()
    metric.observe(0.1)
    assert isinstance(metric.labels(code="x"), metrics._NoopChild)
