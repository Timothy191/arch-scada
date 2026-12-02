"""C1: classify failures as terminal billing, transient or non-billing."""

from __future__ import annotations

from dataclasses import dataclass
from enum import StrEnum
from typing import Any


class ErrorClass(StrEnum):
    """The only three classes a workflow failure may have."""

    BILLING_TERMINAL = "BILLING_TERMINAL"
    TRANSIENT = "TRANSIENT"
    NON_BILLING = "NON_BILLING"


BILLING_ERROR_CODES = frozenset(
    {
        "billing_hard_limit_reached",
        "insufficient_quota",
        "credit_balance_exhausted",
        "account_locked_billing",
        "payment_required",
        "spending_limit_exceeded",
    }
)

TRANSIENT_HTTP_STATUSES = frozenset({429, 500, 502, 503, 504})

BILLING_MESSAGE_FRAGMENTS = (
    "account is locked due to a billing issue",
    "recent account payments have failed",
    "spending limit needs to be increased",
)


@dataclass(frozen=True, slots=True)
class Classification:
    """Immutable result of classifying one workflow failure."""

    error_class: ErrorClass
    code: str | None
    http_status: int | None
    retryable: bool
    billing_signal: bool

    @property
    def billing_terminal(self) -> bool:
        """True only when the failure must be skipped, never retried."""
        return self.error_class is ErrorClass.BILLING_TERMINAL

    @property
    def transient(self) -> bool:
        """True only when the caller may retry the same step later."""
        return self.error_class is ErrorClass.TRANSIENT


def _normalize_http_status(value: Any) -> int | None:
    if value is None or isinstance(value, bool):
        return None
    try:
        status = int(value)
    except (TypeError, ValueError):
        return None
    return status if 100 <= status <= 599 else None


def _normalize_code(value: Any) -> str | None:
    if value is None:
        return None
    text = str(value).strip().casefold()
    return text or None


def classify_error(
    *,
    http_status: Any = None,
    error_code: Any = None,
    error_type: Any = None,
    message: str | None = None,
) -> Classification:
    """Classify one failure for workflow routing.

    Precedence is deliberate and fail-closed:

    1. A billing indicator (HTTP 402, a known billing code on error_code or
       error_type, or a known billing message fragment) wins over everything,
       because retrying a terminal billing failure wastes money and time.
    2. HTTP 429/500/502/503/504 is TRANSIENT and retryable.
    3. Everything else is NON_BILLING and is propagated, never skipped.

    Unknown codes and malformed status values therefore never cause a skip.
    """
    status = _normalize_http_status(http_status)
    code = _normalize_code(error_code)
    type_code = _normalize_code(error_type)
    message_text = (message or "").casefold()

    code_signal = code in BILLING_ERROR_CODES or type_code in BILLING_ERROR_CODES
    message_signal = any(
        fragment in message_text for fragment in BILLING_MESSAGE_FRAGMENTS
    )
    billing_signal = status == 402 or code_signal or message_signal

    if billing_signal:
        return Classification(
            error_class=ErrorClass.BILLING_TERMINAL,
            code=code or type_code,
            http_status=status,
            retryable=False,
            billing_signal=True,
        )

    if status in TRANSIENT_HTTP_STATUSES:
        return Classification(
            error_class=ErrorClass.TRANSIENT,
            code=code or type_code,
            http_status=status,
            retryable=True,
            billing_signal=False,
        )

    return Classification(
        error_class=ErrorClass.NON_BILLING,
        code=code or type_code,
        http_status=status,
        retryable=False,
        billing_signal=False,
    )


def _attribute(exception: BaseException, *names: str) -> Any:
    for name in names:
        if hasattr(exception, name):
            value = getattr(exception, name)
            if value is not None:
                return value
    return None


def classify_exception(exception: BaseException) -> Classification:
    """Classify an exception using common SDK/HTTP error attributes.

    Recognised attributes: ``http_status``/``status_code``/``status``, a
    ``response.status_code`` for requests-style errors, and
    ``error_code``/``code``. Missing attributes simply reduce the evidence and
    push the result toward NON_BILLING (fail closed).
    """
    status = _attribute(exception, "http_status", "status_code", "status")
    response = getattr(exception, "response", None)
    if status is None and response is not None:
        status = getattr(response, "status_code", None)
    code = _attribute(exception, "error_code", "code")
    if status is None and isinstance(code, int) and 100 <= code <= 599:
        status = code
        code = None
    return classify_error(
        http_status=status,
        error_code=code,
        error_type=type(exception).__name__,
        message=str(exception),
    )
