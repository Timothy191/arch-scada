#!/usr/bin/env bash
# Reproducible Phase 5 image build, smoke test and vulnerability gate.
set -euo pipefail

ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/../.." && pwd)"
IMAGE="${IMAGE:-billing-resilience:phase5-remediated}"
GRYPE="${GRYPE:-/tmp/br-tools/grype}"
SCAN_JSON="${SCAN_JSON:-$ROOT/docs/billing-resilience/evidence/grype-phase5-remediated.json}"
ACCEPTANCE_FILE="${ACCEPTANCE_FILE:-}"
TMP_DIR="$(mktemp -d)"
trap 'rm -rf "$TMP_DIR"' EXIT

if [[ ! -x "$GRYPE" ]]; then
    echo "grype not found at $GRYPE" >&2
    exit 2
fi

echo "== build $IMAGE =="
docker build --pull=false -t "$IMAGE" -f "$ROOT/deploy/Dockerfile" "$ROOT"

echo "== runtime smoke =="
version="$(docker run --rm --read-only --tmpfs /tmp "$IMAGE")"
[[ "$version" == "1.0.0" ]] || { echo "unexpected module version: $version" >&2; exit 1; }
uid="$(docker run --rm --read-only --tmpfs /tmp "$IMAGE" id -u)"
[[ "$uid" == "10001" ]] || { echo "container is not UID 10001: $uid" >&2; exit 1; }
docker run --rm --read-only --tmpfs /tmp "$IMAGE" sh -c \
    'test -f /app/billing_resilience/__init__.py && printf ok >/tmp/smoke && cat /tmp/smoke >/dev/null'
if docker run --rm --read-only --tmpfs /tmp "$IMAGE" python -m pip --version >/dev/null 2>&1; then
    echo "pip is present in the runtime image" >&2
    exit 1
fi

echo "== vulnerability scan =="
docker save "$IMAGE" -o "$TMP_DIR/image.tar"
"$GRYPE" -q "docker-archive:$TMP_DIR/image.tar" -o json > "$TMP_DIR/scan.json"
mkdir -p "$(dirname "$SCAN_JSON")"
cp "$TMP_DIR/scan.json" "$SCAN_JSON"

python3 - "$SCAN_JSON" "$ACCEPTANCE_FILE" <<'PY'
import collections, json, pathlib, sys
scan, acceptance = sys.argv[1], sys.argv[2]
data = json.load(open(scan))
matches = data.get("matches", [])
counts = collections.Counter((m["vulnerability"].get("severity") or "Unknown") for m in matches)
for severity in ("Critical", "High", "Medium", "Low", "Negligible", "Unknown"):
    print(f"{severity.upper()}={counts.get(severity, 0)}")
blocking = [m for m in matches if m["vulnerability"].get("severity") in ("Critical", "High")]
if not blocking:
    print("IMAGE_GATE=PASS")
    sys.exit(0)
ids = sorted({m["vulnerability"]["id"] for m in blocking})
print("BLOCKING=" + ",".join(ids))
if acceptance and pathlib.Path(acceptance).is_file():
    text = pathlib.Path(acceptance).read_text(encoding="utf-8")
    missing = [i for i in ids if i not in text]
    if not missing:
        print("IMAGE_GATE=CONDITIONAL — acceptance prepared, awaiting Security signature")
        print("ACCEPTANCE_FILE=" + acceptance)
        sys.exit(0)
    print("ACCEPTANCE_MISSING=" + ",".join(missing))
print("IMAGE_GATE=FAIL")
sys.exit(1)
PY

echo "== image identity =="
docker image inspect "$IMAGE" --format 'image_id={{.Id}} repo_digest={{index .RepoDigests 0}}'
sha256sum "$SCAN_JSON"
