"""Prometheus-compatible metrics with a zero-dependency no-op fallback.

`prometheus_client` is optional. When it is absent, all metric objects are
safe no-ops, so importing or running the workflow does not require the extra.
"""

from __future__ import annotations

from typing import Any

try:  # pragma: no cover - exercised by the no-op test path when absent
    from prometheus_client import Counter, Histogram  # type: ignore[import-not-found]

    METRICS_AVAILABLE = True
except ImportError:  # pragma: no cover - environment-dependent
    Counter = None  # type: ignore[assignment,misc]
    Histogram = None  # type: ignore[assignment,misc]
    METRICS_AVAILABLE = False


class _NoopChild:
    def inc(self, amount: float = 1.0) -> None:
        return None

    def observe(self, amount: float) -> None:
        return None


class _NoopMetric:
    def labels(self, **kwargs: Any) -> _NoopChild:
        return _NoopChild()

    def inc(self, amount: float = 1.0) -> None:
        return None

    def observe(self, amount: float) -> None:
        return None


def _counter(name: str, documentation: str, labels: tuple[str, ...]) -> Any:
    if not METRICS_AVAILABLE:
        return _NoopMetric()
    return Counter(name, documentation, labels)


def _histogram(name: str, documentation: str, buckets: tuple[float, ...]) -> Any:
    if not METRICS_AVAILABLE:
        return _NoopMetric()
    return Histogram(name, documentation, buckets=buckets)


CLASSIFICATIONS = _counter(
    "billing_resilience_classifications_total",
    "Workflow step failures by classification.",
    ("class",),
)
SKIPPED = _counter(
    "billing_resilience_skipped_total",
    "Billing-terminal steps skipped by error code.",
    ("code",),
)
SHADOW_SKIPS = _counter(
    "billing_resilience_shadow_skip_total",
    "Billing-terminal steps that would have been skipped in shadow mode.",
    ("code",),
)
HALTED = _counter(
    "billing_resilience_halted_total",
    "Workflows halted by fail-closed handling.",
    ("class",),
)
REPLAYS = _counter(
    "billing_resilience_replay_total",
    "Terminal steps replayed without invoking the action.",
    (),
)
AUDIT_WRITE_SECONDS = _histogram(
    "billing_resilience_audit_write_seconds",
    "Time to commit an audit append.",
    (0.001, 0.005, 0.01, 0.025, 0.05, 0.1, 0.25, 0.5),
)
CHECKPOINT_SECONDS = _histogram(
    "billing_resilience_checkpoint_seconds",
    "Time to commit a workflow checkpoint.",
    (0.001, 0.005, 0.01, 0.025, 0.05, 0.1, 0.25, 0.5),
)


def observe_classification(error_class: str) -> None:
    CLASSIFICATIONS.labels(**{"class": error_class}).inc()


def observe_skip(code: str) -> None:
    SKIPPED.labels(code=code).inc()


def observe_shadow_skip(code: str) -> None:
    SHADOW_SKIPS.labels(code=code).inc()


def observe_halted(error_class: str) -> None:
    HALTED.labels(**{"class": error_class}).inc()


def observe_replay() -> None:
    REPLAYS.inc()


def observe_audit_write(seconds: float) -> None:
    AUDIT_WRITE_SECONDS.observe(seconds)


def observe_checkpoint(seconds: float) -> None:
    CHECKPOINT_SECONDS.observe(seconds)
