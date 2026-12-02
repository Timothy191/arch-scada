"""Billing resilience: classify failures, audit them and skip safely.

The public API is intentionally small. Import from ``billing_resilience``
rather than from private modules; the underscored modules are implementation
details and may change without notice.
"""

from __future__ import annotations

from ._canonical import (
    REDACTED,
    canonical_json,
    sanitize_context,
    sha256_hex,
    utc_now_iso,
)
from .audit import (
    AuditEvent,
    AuditEventType,
    AuditStore,
    IntegrityMismatch,
    IntegrityReport,
)
from .classifier import (
    BILLING_ERROR_CODES,
    BILLING_MESSAGE_FRAGMENTS,
    TRANSIENT_HTTP_STATUSES,
    Classification,
    ErrorClass,
    classify_error,
    classify_exception,
)
from .errors import (
    AuditIntegrityError,
    AuditWriteError,
    BillingResilienceError,
    StateCorruptionError,
    StateStoreError,
    WorkflowHaltedError,
    WorkflowValidationError,
)
from .outbox import Outbox, OutboxIntent, OutboxRecord, OutboxState
from .preflight import classify_preflight_failure
from .runner import (
    Step,
    StepContext,
    TransientStepError,
    WorkflowResult,
    WorkflowRunner,
)
from .store import TERMINAL_STATES, StepRun, StepState, WorkflowStore

__all__ = [
    "BILLING_ERROR_CODES",
    "BILLING_MESSAGE_FRAGMENTS",
    "REDACTED",
    "TERMINAL_STATES",
    "TRANSIENT_HTTP_STATUSES",
    "AuditEvent",
    "AuditEventType",
    "AuditIntegrityError",
    "AuditStore",
    "AuditWriteError",
    "BillingResilienceError",
    "Classification",
    "ErrorClass",
    "IntegrityMismatch",
    "IntegrityReport",
    "Outbox",
    "OutboxIntent",
    "OutboxRecord",
    "OutboxState",
    "StateCorruptionError",
    "StateStoreError",
    "Step",
    "StepContext",
    "StepRun",
    "StepState",
    "TransientStepError",
    "WorkflowHaltedError",
    "WorkflowResult",
    "WorkflowRunner",
    "WorkflowStore",
    "WorkflowValidationError",
    "canonical_json",
    "classify_error",
    "classify_exception",
    "classify_preflight_failure",
    "sanitize_context",
    "sha256_hex",
    "utc_now_iso",
]

__version__ = "1.0.0"
