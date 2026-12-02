"""Exception hierarchy for the billing resilience package."""

from __future__ import annotations


class BillingResilienceError(Exception):
    """Base class for every failure raised by this package."""


class AuditWriteError(BillingResilienceError):
    """Raised when an audit event cannot be committed.

    The workflow must fail closed: a step is never marked complete when its
    audit record could not be persisted.
    """


class AuditIntegrityError(BillingResilienceError):
    """Raised when the audit store itself cannot be read or verified."""


class StateStoreError(BillingResilienceError):
    """Raised when a checkpoint or state transition cannot be persisted."""


class StateCorruptionError(BillingResilienceError):
    """Raised when persisted state is inconsistent with the workflow shape."""


class WorkflowValidationError(BillingResilienceError):
    """Raised for invalid workflow definitions supplied by the caller."""


class WorkflowHaltedError(BillingResilienceError):
    """Raised when an operation previously failed with a non-billing error.

    A FAILED step is never retried automatically. An operator must resolve the
    cause and start a new operation (or repair the checkpoint explicitly).
    """

    def __init__(self, operation_id: str, step_id: str) -> None:
        self.operation_id = operation_id
        self.step_id = step_id
        super().__init__(
            f"operation {operation_id!r} is halted at failed step {step_id!r}; "
            "review the audit trail before retrying"
        )
