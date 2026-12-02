"""Opt-in runtime flags for billing skip behaviour.

The default is `enforce`, which preserves the pre-feature-flag behaviour of
the runner. Production rollout starts with `SKIP_MODE=shadow`; the value is
changed to `enforce` only after the go/no-go sign-off.
"""

from __future__ import annotations

import os
from enum import StrEnum


class SkipMode(StrEnum):
    """How a BILLING_TERMINAL classification is handled."""

    ENFORCE = "enforce"
    SHADOW = "shadow"
    OFF = "off"


def skip_mode() -> SkipMode:
    """Return the validated `SKIP_MODE` value, defaulting to `enforce`."""
    raw = os.environ.get("SKIP_MODE", SkipMode.ENFORCE.value).strip().lower()
    try:
        return SkipMode(raw)
    except ValueError as exc:
        raise ValueError(
            f"invalid SKIP_MODE={raw!r}; expected one of off, shadow, enforce"
        ) from exc


def outbox_required() -> bool:
    """Return true when the deployment requires an outbox."""
    raw = os.environ.get("OUTBOX_REQUIRED", "").strip().lower()
    return raw in {"1", "true", "yes", "on"}
