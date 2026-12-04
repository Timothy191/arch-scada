#!/usr/bin/env bash
# Canonical, runner-agnostic release gate for billing_resilience.
# GitHub Actions is currently blocked by an external account billing lock.
# Any CI runner that executes this script produces equivalent local evidence.
set -euo pipefail

ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
PYTHON="${PYTHON:-python3}"
SKIP_DOCKER="${SKIP_DOCKER:-0}"
WORK="$(mktemp -d)"
declare -a RESULTS=()
OVERALL=0

cleanup() {
    rm -rf "$WORK"
}
trap cleanup EXIT

run() {
    local name="$1"
    shift
    printf '\n[gate] %s\n' "$name"
    if "$@"; then
        RESULTS+=("PASS|$name")
    else
        RESULTS+=("FAIL|$name")
        OVERALL=1
    fi
}

note() {
    RESULTS+=("NOT MEASURED|$1")
}

cd "$ROOT"
export PYTHONDONTWRITEBYTECODE=1

"$PYTHON" -m venv "$WORK/venv"
"$WORK/venv/bin/pip" install -q --upgrade pip 'setuptools>=84.1.0'
"$WORK/venv/bin/pip" install -q -e ".[test,postgres]" ruff mypy pip-audit build

run "import billing_resilience" "$WORK/venv/bin/python" -c "import billing_resilience, observability; print(billing_resilience.__version__)"
run "ruff lint" "$WORK/venv/bin/ruff" check billing_resilience observability tests/billing_resilience benchmarks
run "ruff format" "$WORK/venv/bin/ruff" format --check billing_resilience/*.py observability/*.py tests/billing_resilience/*.py benchmarks/*.py
run "mypy" "$WORK/venv/bin/mypy" billing_resilience observability
run "pytest SQLite" "$WORK/venv/bin/python" -m pytest tests/billing_resilience -o addopts='' -q -p no:cacheprovider

if [[ -n "${BILLING_RESILIENCE_PG_DSN:-}" && -n "${BILLING_RESILIENCE_PG_ADMIN_DSN:-}" ]]; then
    run "pytest PostgreSQL" "$WORK/venv/bin/python" -m pytest tests/billing_resilience -o addopts='' -q -p no:cacheprovider
else
    note "pytest PostgreSQL (DSNs not set)"
fi

run "pip-audit" "$WORK/venv/bin/pip-audit" --timeout 60
run "SBOM generation" "$WORK/venv/bin/pip-audit" --timeout 60 --format cyclonedx-json --output "$WORK/sbom.json"

if command -v gitleaks >/dev/null 2>&1; then
    # Raw grype JSON embeds the public Python base-image GPG_KEY. Recursive
    # base64 decoding turns that public value into a generic-api-key false
    # positive. Disable decoding only for the scanner-evidence directory;
    # source paths keep the default depth.
    run "gitleaks" bash -c 'for p in billing_resilience tests/billing_resilience benchmarks deploy/migrations deploy/policy runbooks ci observability docs/billing-resilience; do if [ "$p" = docs/billing-resilience ]; then gitleaks dir "$p" --no-banner --redact --max-decode-depth=0; else gitleaks dir "$p" --no-banner --redact; fi; done'
else
    note "gitleaks (binary not installed)"
fi

run "wheel build" "$WORK/venv/bin/python" -m build --wheel --outdir "$WORK/dist" .
WHEEL="$(find "$WORK/dist" -name '*.whl' -print -quit)"
"$WORK/venv/bin/python" -m venv "$WORK/wheel-venv"
"$WORK/wheel-venv/bin/pip" install -q --upgrade pip
run "wheel install" "$WORK/wheel-venv/bin/pip" install -q "$WHEEL"
run "wheel smoke" "$WORK/wheel-venv/bin/python" -c "import billing_resilience as b; s=b.WorkflowStore('$WORK/smoke.db'); b.WorkflowRunner(s).run('ci',[b.Step('ok',lambda c: None)]); s.close()"

if [[ "$SKIP_DOCKER" == "1" ]]; then
    note "Docker build/smoke (SKIP_DOCKER=1)"
elif command -v docker >/dev/null 2>&1; then
    run "docker build" docker build -q -f deploy/Dockerfile -t billing-resilience:ci .
    run "docker read-only smoke" docker run --rm --read-only --tmpfs /tmp billing-resilience:ci
else
    note "Docker build/smoke (docker not installed)"
fi

if [[ -s deploy/sbom.json && -s deploy/checksums.txt && -s deploy/signing.md ]]; then
    RESULTS+=("PASS|release artifacts present")
else
    RESULTS+=("FAIL|release artifacts present")
    OVERALL=1
fi

printf '\n=== RELEASE GATE SUMMARY ===\n'
for row in "${RESULTS[@]}"; do
    printf '%-12s %s\n' "${row%%|*}" "${row#*|}"
done
printf '===========================\n'

if (( OVERALL != 0 )); then
    printf 'RELEASE GATE: FAIL\n'
    exit 1
fi
printf 'RELEASE GATE: PASS\n'
