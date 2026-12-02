"""Canonical JSON, UTC timestamps and audit-context redaction helpers."""

from __future__ import annotations

import json
import math
from collections.abc import Mapping, Sequence
from datetime import UTC, datetime
from hashlib import sha256
from typing import Any

SENSITIVE_KEY_FRAGMENTS = ("token", "secret", "password", "email", "card", "ssn")
REDACTED = "[REDACTED]"


def utc_now_iso() -> str:
    """Return the current UTC time as an ISO-8601 string with a Z suffix.

    Microseconds are retained so audit ordering survives high-rate appends.
    """
    return datetime.now(UTC).isoformat(timespec="microseconds").replace("+00:00", "Z")


def _freeze_scalar(value: Any) -> Any:
    if value is None or isinstance(value, (str, bool, int)):
        return value
    if isinstance(value, float):
        if not math.isfinite(value):
            return str(value)
        return value
    if isinstance(value, bytes):
        return f"<{len(value)} bytes>"
    return str(value)


def _is_sensitive_key(key: str) -> bool:
    lowered = key.casefold()
    return any(fragment in lowered for fragment in SENSITIVE_KEY_FRAGMENTS)


def _sanitize(value: Any) -> Any:
    if isinstance(value, Mapping):
        sanitized: dict[str, Any] = {}
        for raw_key, raw_value in value.items():
            key = str(raw_key)
            sanitized[key] = (
                REDACTED if _is_sensitive_key(key) else _sanitize(raw_value)
            )
        return sanitized
    if isinstance(value, Sequence) and not isinstance(value, (str, bytes, bytearray)):
        return [_sanitize(item) for item in value]
    return _freeze_scalar(value)


def sanitize_context(context: Mapping[str, Any] | None) -> dict[str, Any]:
    """Return a JSON-safe copy of *context* with sensitive keys redacted.

    Any key whose case-insensitive name contains token, secret, password,
    email, card or ssn has its value replaced with ``[REDACTED]``. Nested
    mappings and lists are traversed. Non-JSON values are rendered as strings
    so a hostile object cannot execute code through the JSON encoder.
    """
    if context is None:
        return {}
    if not isinstance(context, Mapping):
        raise TypeError("audit context must be a mapping")
    return _sanitize(context)


def canonical_json(payload: Mapping[str, Any]) -> str:
    """Serialize *payload* deterministically for checksum computation.

    Keys are sorted, whitespace is removed, NaNs are rejected, and Unicode is
    preserved. The same logical event always produces the same bytes.
    """
    return json.dumps(
        payload,
        sort_keys=True,
        separators=(",", ":"),
        ensure_ascii=False,
        allow_nan=False,
    )


def sha256_hex(text: str) -> str:
    """Return the lowercase SHA-256 hex digest of *text* encoded as UTF-8."""
    return sha256(text.encode("utf-8")).hexdigest()
