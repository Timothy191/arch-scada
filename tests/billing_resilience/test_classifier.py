"""C1 acceptance tests: all billing, transient and fail-closed paths."""

from __future__ import annotations

from dataclasses import FrozenInstanceError

import pytest

from billing_resilience import (
    BILLING_ERROR_CODES,
    Classification,
    ErrorClass,
    classify_error,
    classify_exception,
)


@pytest.mark.parametrize(
    ("status", "code", "message", "expected"),
    [
        (402, None, None, ErrorClass.BILLING_TERMINAL),
        (None, "insufficient_quota", None, ErrorClass.BILLING_TERMINAL),
        (None, "billing_hard_limit_reached", None, ErrorClass.BILLING_TERMINAL),
        (None, "credit_balance_exhausted", None, ErrorClass.BILLING_TERMINAL),
        (None, "account_locked_billing", None, ErrorClass.BILLING_TERMINAL),
        (None, "payment_required", None, ErrorClass.BILLING_TERMINAL),
        (None, "spending_limit_exceeded", None, ErrorClass.BILLING_TERMINAL),
        (
            None,
            None,
            "The account is locked due to a billing issue.",
            ErrorClass.BILLING_TERMINAL,
        ),
        (
            None,
            None,
            "Recent account payments have failed.",
            ErrorClass.BILLING_TERMINAL,
        ),
        (
            None,
            None,
            "Your spending limit needs to be increased.",
            ErrorClass.BILLING_TERMINAL,
        ),
        (429, None, None, ErrorClass.TRANSIENT),
        (500, None, None, ErrorClass.TRANSIENT),
        (502, None, None, ErrorClass.TRANSIENT),
        (503, None, None, ErrorClass.TRANSIENT),
        (504, None, None, ErrorClass.TRANSIENT),
        (400, "bad_request", None, ErrorClass.NON_BILLING),
        (None, "mystery_code", None, ErrorClass.NON_BILLING),
        (None, None, "socket reset by peer", ErrorClass.NON_BILLING),
        ("not-a-status", "mystery", None, ErrorClass.NON_BILLING),
    ],
)
def test_classification_matrix(
    status: object, code: str | None, message: str | None, expected: ErrorClass
) -> None:
    result = classify_error(http_status=status, error_code=code, message=message)
    assert result.error_class is expected
    assert result.billing_terminal is (expected is ErrorClass.BILLING_TERMINAL)
    assert result.transient is (expected is ErrorClass.TRANSIENT)
    assert result.retryable is (expected is ErrorClass.TRANSIENT)


def test_billing_wins_over_transient_status() -> None:
    result = classify_error(
        http_status=429,
        error_code="insufficient_quota",
        message="request was throttled",
    )
    assert result.error_class is ErrorClass.BILLING_TERMINAL
    assert result.retryable is False
    assert result.billing_signal is True


def test_classification_is_immutable() -> None:
    result = classify_error(http_status=402)
    with pytest.raises(FrozenInstanceError):
        result.error_class = ErrorClass.TRANSIENT  # type: ignore[misc]


def test_all_required_billing_codes_are_recognised() -> None:
    required = {
        "billing_hard_limit_reached",
        "insufficient_quota",
        "credit_balance_exhausted",
        "account_locked_billing",
        "payment_required",
        "spending_limit_exceeded",
    }
    assert required <= BILLING_ERROR_CODES
    for code in required:
        assert (
            classify_error(error_code=code).error_class is ErrorClass.BILLING_TERMINAL
        )


def test_code_matching_is_case_insensitive() -> None:
    assert (
        classify_error(error_code="INSUFFICIENT_QUOTA").error_class
        is ErrorClass.BILLING_TERMINAL
    )


class _Response:
    status_code = 402


class _SdkError(Exception):
    def __init__(self) -> None:
        super().__init__("billing denied")
        self.response = _Response()


def test_classify_exception_reads_response_status() -> None:
    result = classify_exception(_SdkError())
    assert result.error_class is ErrorClass.BILLING_TERMINAL
    assert result.http_status == 402


def test_classify_exception_reads_numeric_code_as_http_status() -> None:
    class _CodedError(Exception):
        code = 503

    result = classify_exception(_CodedError("unavailable"))
    assert result.error_class is ErrorClass.TRANSIENT
    assert result.http_status == 503


def test_unknown_exception_fails_closed() -> None:
    result = classify_exception(RuntimeError("something odd"))
    assert result.error_class is ErrorClass.NON_BILLING
    assert result.retryable is False
    assert isinstance(result, Classification)
