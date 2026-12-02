"""C3: skip-and-continue workflow runner with crash-safe checkpoints."""

from __future__ import annotations

import time
from collections.abc import Callable, Mapping, Sequence
from dataclasses import dataclass, field
from types import MappingProxyType
from typing import Any, Protocol, runtime_checkable

from observability.feature_flags import SkipMode, outbox_required, skip_mode
from observability.metrics import (
    observe_checkpoint,
    observe_classification,
    observe_halted,
    observe_replay,
    observe_shadow_skip,
    observe_skip,
)

from .classifier import Classification, ErrorClass, classify_exception
from .errors import (
    BillingResilienceError,
    StateCorruptionError,
    WorkflowHaltedError,
    WorkflowValidationError,
)
from .outbox import Outbox, OutboxIntent
from .store import TERMINAL_STATES, StepRun, StepState, WorkflowStore


@dataclass(frozen=True, slots=True)
class StepContext:
    """Read-only context passed to a step action on every attempt."""

    operation_id: str
    step_id: str
    step_version: int
    idempotency_key: str
    attempt: int
    resumed: bool


@dataclass(frozen=True, slots=True)
class Step:
    """A named action plus its stable identity and optional audit metadata.

    ``step_id`` and ``version`` participate in the idempotency key. Changing
    either creates a new key and therefore a new execution identity. Metadata
    is included in audit context and is redacted with the normal key rules.
    """

    step_id: str
    action: Callable[[StepContext], Any]
    version: int = 1
    metadata: Mapping[str, Any] = field(default_factory=dict)

    def __post_init__(self) -> None:
        if not isinstance(self.step_id, str) or not self.step_id.strip():
            raise WorkflowValidationError("step_id must be a non-empty string")
        if not callable(self.action):
            raise WorkflowValidationError(
                f"action for {self.step_id!r} is not callable"
            )
        if (
            isinstance(self.version, bool)
            or not isinstance(self.version, int)
            or self.version < 1
        ):
            raise WorkflowValidationError("step version must be an integer >= 1")
        if not isinstance(self.metadata, Mapping):
            raise WorkflowValidationError("step metadata must be a mapping")
        object.__setattr__(self, "metadata", MappingProxyType(dict(self.metadata)))

    @property
    def idempotency_suffix(self) -> str:
        """Return the stable ``step_id:vN`` portion of the key."""
        return f"{self.step_id}:v{self.version}"


@dataclass(frozen=True, slots=True)
class WorkflowResult:
    """Summary of one runner invocation; never contains external side effects."""

    operation_id: str
    completed: tuple[str, ...]
    skipped: tuple[str, ...]
    replayed: tuple[str, ...]
    executed: tuple[str, ...]
    resumed_from: int
    already_completed: bool = False


class TransientStepError(BillingResilienceError):
    """Raised after a transient failure has been checkpointed as PENDING.

    ``retryable`` is always True. The caller decides when to call run() again;
    this package never loops or automatically retries.
    """

    retryable = True

    def __init__(
        self,
        *,
        operation_id: str,
        step_id: str,
        classification: Classification,
        original: BaseException,
    ) -> None:
        self.operation_id = operation_id
        self.step_id = step_id
        self.classification = classification
        self.original = original
        super().__init__(
            f"transient failure at step {step_id!r} of operation {operation_id!r}: "
            f"{type(original).__name__}: {original}; retry is allowed"
        )


@runtime_checkable
class WorkflowStoreLike(Protocol):
    """Structural contract shared by the SQLite and PostgreSQL stores."""

    def get_cursor(self, operation_id: str) -> int: ...

    def get_step_run(
        self, operation_id: str, step_id: str, step_version: int
    ) -> StepRun | None: ...

    def mark_running(self, **kwargs: Any) -> int: ...

    def mark_completed(self, **kwargs: Any) -> None: ...

    def mark_skipped_billing(self, **kwargs: Any) -> None: ...

    def mark_transient(self, **kwargs: Any) -> None: ...

    def mark_failed(self, **kwargs: Any) -> None: ...

    def mark_replayed(self, **kwargs: Any) -> None: ...

    def mark_workflow_completed(self, **kwargs: Any) -> None: ...


class WorkflowRunner:
    """Execute an ordered workflow, skipping only terminal billing failures.

    Guarantees for the reference store:

    * a step is checkpointed RUNNING before its action is called;
    * completion, cursor advance and audit append are one transaction;
    * a COMPLETED or SKIPPED_BILLING key is never executed again;
    * TRANSIENT leaves the step PENDING and raises TransientStepError;
    * NON_BILLING leaves the step FAILED and propagates the original error.
    """

    def __init__(
        self,
        store: WorkflowStoreLike,
        *,
        outbox: Outbox | None = None,
    ) -> None:
        if not isinstance(store, WorkflowStoreLike):
            raise TypeError("store must implement the WorkflowStore contract")
        if outbox is not None and outbox.store is not store:
            raise ValueError("outbox must be bound to the runner's store")
        if outbox_required() and outbox is None:
            raise WorkflowValidationError(
                "OUTBOX_REQUIRED=true but no outbox was configured"
            )
        self._store = store
        self._outbox = outbox
        self._skip_mode = skip_mode()

    @property
    def store(self) -> WorkflowStoreLike:
        """The store used for checkpoints and audit rows."""
        return self._store

    def run(self, operation_id: str, steps: Sequence[Step]) -> WorkflowResult:
        """Run or resume *operation_id*, returning only after the cursor is end.

        Raises WorkflowValidationError for a malformed workflow,
        StateCorruptionError for impossible persisted state, TransientStepError
        after a retryable failure, WorkflowHaltedError when a previously FAILED
        step is encountered, and the original exception for any NON_BILLING
        failure.
        """
        if not isinstance(operation_id, str) or not operation_id.strip():
            raise WorkflowValidationError("operation_id must be a non-empty string")
        if (
            not isinstance(steps, Sequence)
            or isinstance(steps, (str, bytes))
            or not steps
        ):
            raise WorkflowValidationError("steps must be a non-empty sequence")
        ordered = tuple(steps)
        if any(not isinstance(step, Step) for step in ordered):
            raise WorkflowValidationError("every workflow item must be a Step")
        seen: set[str] = set()
        for step in ordered:
            if step.step_id in seen:
                raise WorkflowValidationError(
                    f"duplicate step_id {step.step_id!r} in one workflow"
                )
            seen.add(step.step_id)

        total = len(ordered)
        initial_cursor = self._store.get_cursor(operation_id)
        if initial_cursor > total:
            raise StateCorruptionError(
                f"cursor {initial_cursor} exceeds workflow length {total} for {operation_id!r}"
            )
        if initial_cursor == total:
            return WorkflowResult(
                operation_id=operation_id,
                completed=(),
                skipped=(),
                replayed=(),
                executed=(),
                resumed_from=initial_cursor,
                already_completed=True,
            )

        completed: list[str] = []
        skipped: list[str] = []
        replayed: list[str] = []
        executed: list[str] = []

        for index in range(initial_cursor, total):
            step = ordered[index]
            run = self._store.get_step_run(operation_id, step.step_id, step.version)
            if run is not None and run.state in TERMINAL_STATES:
                self._store.mark_replayed(
                    operation_id=operation_id,
                    step_index=index,
                    step_id=step.step_id,
                    step_version=step.version,
                    state=run.state,
                    context=step.metadata,
                )
                observe_replay()
                replayed.append(step.step_id)
                continue
            if run is not None and run.state is StepState.FAILED:
                raise WorkflowHaltedError(operation_id, step.step_id)

            attempt = self._store.mark_running(
                operation_id=operation_id,
                step_index=index,
                step_id=step.step_id,
                step_version=step.version,
                context=step.metadata,
            )
            context = StepContext(
                operation_id=operation_id,
                step_id=step.step_id,
                step_version=step.version,
                idempotency_key=WorkflowStore.make_key(
                    operation_id, step.step_id, step.version
                ),
                attempt=attempt,
                resumed=initial_cursor > index or attempt > 1,
            )
            try:
                outcome = step.action(context)
            except Exception as exc:
                classification = classify_exception(exc)
                observe_classification(classification.error_class.value)
                error_context = dict(step.metadata)
                error_context["error_type"] = type(exc).__name__
                if classification.error_class is ErrorClass.BILLING_TERMINAL:
                    mode = self._skip_mode
                    if mode is SkipMode.SHADOW:
                        observe_shadow_skip(classification.code or "unknown")
                    if mode is not SkipMode.ENFORCE:
                        self._store.mark_failed(
                            operation_id=operation_id,
                            step_index=index,
                            step_id=step.step_id,
                            step_version=step.version,
                            attempt=attempt,
                            classification=classification,
                            context={**error_context, "skip_mode": mode.value},
                        )
                        observe_halted(classification.error_class.value)
                        raise WorkflowHaltedError(operation_id, step.step_id) from exc
                    started = time.perf_counter()
                    self._store.mark_skipped_billing(
                        operation_id=operation_id,
                        step_index=index,
                        step_id=step.step_id,
                        step_version=step.version,
                        attempt=attempt,
                        classification=classification,
                        context=error_context,
                    )
                    observe_checkpoint(time.perf_counter() - started)
                    observe_skip(classification.code or "unknown")
                    skipped.append(step.step_id)
                    continue
                if classification.error_class is ErrorClass.TRANSIENT:
                    self._store.mark_transient(
                        operation_id=operation_id,
                        step_index=index,
                        step_id=step.step_id,
                        step_version=step.version,
                        attempt=attempt,
                        classification=classification,
                        context=error_context,
                    )
                    raise TransientStepError(
                        operation_id=operation_id,
                        step_id=step.step_id,
                        classification=classification,
                        original=exc,
                    ) from exc
                self._store.mark_failed(
                    operation_id=operation_id,
                    step_index=index,
                    step_id=step.step_id,
                    step_version=step.version,
                    attempt=attempt,
                    classification=classification,
                    context=error_context,
                )
                raise
            else:
                effect = None
                if isinstance(outcome, OutboxIntent):
                    if self._outbox is None:
                        raise WorkflowValidationError(
                            "step returned OutboxIntent but runner has no outbox"
                        )
                    effect = outcome.payload
                completion: dict[str, Any] = {
                    "operation_id": operation_id,
                    "step_index": index,
                    "step_id": step.step_id,
                    "step_version": step.version,
                    "attempt": attempt,
                    "context": step.metadata,
                }
                if effect is not None:
                    completion["outbox_effect"] = effect
                started = time.perf_counter()
                self._store.mark_completed(**completion)
                observe_checkpoint(time.perf_counter() - started)
                completed.append(step.step_id)
                executed.append(step.step_id)

        self._store.mark_workflow_completed(
            operation_id=operation_id, total_steps=total
        )
        return WorkflowResult(
            operation_id=operation_id,
            completed=tuple(completed),
            skipped=tuple(skipped),
            replayed=tuple(replayed),
            executed=tuple(executed),
            resumed_from=initial_cursor,
        )
