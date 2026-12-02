"""GitHub Actions pre-run billing-lock detection."""

from __future__ import annotations

from .classifier import (
    Classification,
    ErrorClass,
    classify_error,
)

ACCOUNT_LOCK_CODE = "account_lock_billing"

_GITHUB_BILLING_FRAGMENTS = (
    "job was not started because your account is locked due to a billing issue",
    "account is locked due to a billing issue",
    "recent account payments have failed",
    "spending limit needs to be increased",
)


def classify_preflight_failure(reason: str) -> Classification:
    """Classify a job-failure reason, including GitHub's pre-run account lock.

    GitHub rejects a workflow before any step or checkout runs when the
    account is billing-locked. That failure surface is server-side: it cannot
    be caught by repository code, `if:` conditions, or a retry step. The
    function maps the known pre-run messages to `BILLING_TERMINAL` with the
    stable code `account_lock_billing` so schedulers can skip the run and
    notify the billing owner instead of retrying.

    Unknown text falls back to the normal fail-closed classifier.
    """
    if not isinstance(reason, str):
        raise TypeError("reason must be a string")
    normalized = " ".join(reason.casefold().split())
    if any(fragment in normalized for fragment in _GITHUB_BILLING_FRAGMENTS):
        base = classify_error(message=reason)
        return Classification(
            error_class=ErrorClass.BILLING_TERMINAL,
            code=ACCOUNT_LOCK_CODE,
            http_status=base.http_status,
            retryable=False,
            billing_signal=True,
        )
    return classify_error(message=reason)
