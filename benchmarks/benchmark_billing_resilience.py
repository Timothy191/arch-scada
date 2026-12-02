#!/usr/bin/env python3
"""Measure real latency/throughput for the billing resilience reference store.

Run from the repository root:

    python benchmarks/benchmark_billing_resilience.py

The script prints measured values and never substitutes estimates. It requires
no third-party packages and uses a temporary SQLite database with production
durability (WAL, synchronous=FULL).
"""

from __future__ import annotations

import math
import sys
import tempfile
import time
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT))

from billing_resilience import (
    Step,
    WorkflowRunner,
    WorkflowStore,
    classify_error,
)


def percentile_ms(samples_ns: list[int], quantile: float) -> float:
    """Nearest-rank percentile in milliseconds; samples must be non-empty."""
    ordered = sorted(samples_ns)
    index = max(0, math.ceil(quantile * len(ordered)) - 1)
    return ordered[index] / 1_000_000


def timed(samples_ns: list[int], operation) -> None:
    start = time.perf_counter_ns()
    operation()
    samples_ns.append(time.perf_counter_ns() - start)


def main() -> int:
    print("# Billing resilience reference benchmarks")
    print()
    print(f"Python: {sys.version.split()[0]}")
    print("Durability: SQLite WAL, synchronous=FULL, one transaction per write")
    print()

    # 1. Classifier throughput (pure CPU, no persistence).
    classifier_iterations = 200_000
    payloads = [
        {"http_status": 402},
        {"error_code": "insufficient_quota"},
        {"http_status": 503},
        {"error_code": "unknown_vendor_code"},
        {"message": "The account is locked due to a billing issue."},
    ]
    start = time.perf_counter_ns()
    for index in range(classifier_iterations):
        classify_error(**payloads[index % len(payloads)])
    classifier_elapsed = time.perf_counter_ns() - start
    classifier_per_second = classifier_iterations / (classifier_elapsed / 1e9)

    with tempfile.TemporaryDirectory(prefix="billing-bench-") as temp:
        root = Path(temp)

        # 2. Audit append latency.
        audit_store = WorkflowStore(root / "audit.db", synchronous="FULL")
        try:
            audit_samples: list[int] = []
            for index in range(2_000):
                timed(
                    audit_samples,
                    lambda index=index: audit_store.append_event(
                        operation_id="bench-audit",
                        step_index=index,
                        event_type="STEP_COMPLETED",
                        context={"attempt": 1, "region": "eu-west"},
                    ),
                )
        finally:
            audit_store.close()

        # 3. Checkpoint commit latency: one RUNNING checkpoint transaction.
        checkpoint_store = WorkflowStore(root / "checkpoint.db", synchronous="FULL")
        try:
            checkpoint_samples: list[int] = []
            for index in range(1_000):
                timed(
                    checkpoint_samples,
                    lambda index=index: checkpoint_store.mark_running(
                        operation_id="bench-checkpoint",
                        step_index=index,
                        step_id=f"step-{index}",
                        step_version=1,
                    ),
                )
        finally:
            checkpoint_store.close()

        # 4. Sustained workflow: 10,000 no-op steps, checkpoint + completion.
        workflow_store = WorkflowStore(root / "workflow.db", synchronous="FULL")
        try:
            steps = [Step(f"step-{index}", lambda ctx: None) for index in range(10_000)]
            start = time.perf_counter_ns()
            result = WorkflowRunner(workflow_store).run("bench-workflow", steps)
            workflow_elapsed = time.perf_counter_ns() - start
            audit_rows = sum(1 for _ in workflow_store.iter_events("bench-workflow"))
            integrity = workflow_store.verify_checksums()
        finally:
            workflow_store.close()

    workflow_seconds = workflow_elapsed / 1e9
    workflow_steps_per_second = 10_000 / workflow_seconds
    print("| Metric | Measured result |")
    print("| --- | --- |")
    print(
        f"| Classifier throughput | {classifier_per_second:,.0f} classifications/s "
        f"({classifier_iterations:,} iterations) |"
    )
    print(
        f"| Audit append p50 / p99 | {percentile_ms(audit_samples, 0.50):.3f} ms / "
        f"{percentile_ms(audit_samples, 0.99):.3f} ms (n={len(audit_samples):,}) |"
    )
    print(
        f"| Checkpoint commit p50 / p99 | {percentile_ms(checkpoint_samples, 0.50):.3f} ms / "
        f"{percentile_ms(checkpoint_samples, 0.99):.3f} ms (n={len(checkpoint_samples):,}) |"
    )
    print(
        f"| 10,000-step workflow | {workflow_seconds:.2f} s total, "
        f"{workflow_steps_per_second:,.0f} steps/s |"
    )
    print(
        f"| Audit rows / checksum verification | {audit_rows:,} rows, "
        f"valid={integrity.valid} (checked={integrity.checked:,}) |"
    )
    print()
    print("Workflow completed with", len(result.completed), "completed steps.")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
