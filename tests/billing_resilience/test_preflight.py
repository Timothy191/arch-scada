"""Tests for pre-run GitHub Actions billing-lock classification."""

from __future__ import annotations

import pytest

from billing_resilience.classifier import ErrorClass
from billing_resilience.preflight import classify_preflight_failure

GITHUB_LOCK_MESSAGE = (
    "The job was not started because your account is locked due to a billing issue."
)


def test_github_account_lock_is_terminal_and_not_retryable() -> None:
    result = classify_preflight_failure(GITHUB_LOCK_MESSAGE)
    assert result.error_class is ErrorClass.BILLING_TERMINAL
    assert result.code == "account_lock_billing"
    assert result.retryable is False
    assert result.billing_signal is True


@pytest.mark.parametrize(
    "reason",
    [
        "Your account is locked due to a billing issue.",
        "The job was not started because recent account payments have failed.",
        "The job was not started because your spending limit needs to be increased.",
    ],
)
def test_known_github_pre_run_variants_are_billing_terminal(reason: str) -> None:
    result = classify_preflight_failure(reason)
    assert result.error_class is ErrorClass.BILLING_TERMINAL
    assert result.code == "account_lock_billing"
    assert result.retryable is False


def test_unknown_preflight_text_stays_fail_closed() -> None:
    result = classify_preflight_failure("arbitrary runner startup failure")
    assert result.error_class is ErrorClass.NON_BILLING
    assert result.retryable is False
