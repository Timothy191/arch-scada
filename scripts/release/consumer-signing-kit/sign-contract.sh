#!/usr/bin/env bash
# Fill the consumer-owned fields in a copy of the downstream contract, hash it,
# and emit the signature block. This does not sign on the consumer's behalf.
set -euo pipefail

ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/../../.." && pwd)"
CONTRACT="${CONTRACT:-$ROOT/docs/billing-resilience/downstream-integration-contract.md}"
OUT="${OUT:-$PWD/consumer-contract-filled.md}"
OWNER="${CONSUMER_OWNER:-}"
SERVICE="${CONSUMER_SERVICE:-}"
DEDUP="${CONSUMER_DEDUP_PATH:-}"
RUNBOOK="${CONSUMER_RUNBOOK:-}"
TEST="${CONSUMER_TEST_PATH:-}"

[[ -n "$OWNER" && -n "$SERVICE" && -n "$DEDUP" && -n "$RUNBOOK" && -n "$TEST" ]] || {
    echo "set CONSUMER_OWNER, CONSUMER_SERVICE, CONSUMER_DEDUP_PATH, CONSUMER_RUNBOOK, CONSUMER_TEST_PATH" >&2
    exit 2
}
[[ -f "$CONTRACT" ]] || { echo "contract not found: $CONTRACT" >&2; exit 1; }
[[ -f "$TEST" ]] || { echo "integration test not found: $TEST" >&2; exit 1; }

python3 - "$CONTRACT" "$OUT" "$OWNER" "$SERVICE" "$DEDUP" "$RUNBOOK" "$TEST" <<'PY'
import hashlib, pathlib, sys
src, out, owner, service, dedup, runbook, test = sys.argv[1:]
text = pathlib.Path(src).read_text(encoding="utf-8")
replacements = {
    "| Consumer owner | ____________________ |": f"| Consumer owner | {owner} |",
    "| Service / system | ____________________ |": f"| Service / system | {service} |",
    "| Dedup mechanism | ____________________ |": f"| Dedup mechanism | {dedup} |",
    "| Failure/retry runbook link | ____________________ |": f"| Failure/retry runbook link | {runbook} |",
}
for old, new in replacements.items():
    if old not in text:
        raise SystemExit(f"contract field not found: {old}")
    text = text.replace(old, new)
test_hash = hashlib.sha256(pathlib.Path(test).read_bytes()).hexdigest()
text += f"\n\n## Consumer attestation\n\nIntegration test SHA-256: {test_hash}\n\n**Signature:** _______________________________________\n"
pathlib.Path(out).write_text(text, encoding="utf-8")
print(f"filled_contract={out}")
print(f"contract_sha256={hashlib.sha256(text.encode()).hexdigest()}")
print(f"integration_test_sha256={test_hash}")
print("signature=UNSIGNED — consumer owner must sign")
PY
