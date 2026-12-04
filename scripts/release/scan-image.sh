#!/usr/bin/env bash
# Scan a Docker image without modifying the host. Prefers trivy, falls back to grype.
set -euo pipefail

IMAGE="${1:-billing-resilience:phase3-release}"
TOOLS_DIR="${TOOLS_DIR:-/tmp/br-tools}"
SCANNER="${SCANNER:-auto}"
TMP_DIR="$(mktemp -d)"
trap 'rm -rf "$TMP_DIR"' EXIT
mkdir -p "$TOOLS_DIR"

install_grype() {
    local version="0.87.0"
    local archive="$TOOLS_DIR/grype.tar.gz"
    if [[ ! -x "$TOOLS_DIR/grype" ]]; then
        curl -fL --connect-timeout 20 --max-time 180 \
            -o "$archive" \
            "https://github.com/anchore/grype/releases/download/v${version}/grype_${version}_linux_amd64.tar.gz"
        tar -xzf "$archive" -C "$TOOLS_DIR" grype
    fi
}

install_trivy() {
    local version="${TRIVY_VERSION:-0.65.0}"
    local archive="$TOOLS_DIR/trivy.tar.gz"
    if [[ ! -x "$TOOLS_DIR/trivy" ]]; then
        curl -fL --connect-timeout 20 --max-time 180 \
            -o "$archive" \
            "https://github.com/aquasecurity/trivy/releases/download/v${version}/trivy_${version}_Linux-64bit.tar.gz"
        tar -xzf "$archive" -C "$TOOLS_DIR" trivy
    fi
}

case "$SCANNER" in
    auto)
        if [[ -x "$TOOLS_DIR/trivy" ]] || install_trivy 2>/dev/null; then
            SCANNER=trivy
        elif [[ -x "$TOOLS_DIR/grype" ]] || install_grype 2>/dev/null; then
            SCANNER=grype
        else
            echo "IMAGE_SCAN=NOT MEASURED: could not install trivy or grype" >&2
            exit 2
        fi
        ;;
    trivy) install_trivy; ;;
    grype) install_grype; ;;
    *) echo "SCANNER must be auto, trivy, or grype" >&2; exit 2 ;;
esac

docker save "$IMAGE" -o "$TMP_DIR/image.tar"
case "$SCANNER" in
    trivy)
        "$TOOLS_DIR/trivy" image --input "$TMP_DIR/image.tar" --format json \
            --output "$TMP_DIR/scan.json" --scanners vuln --quiet
        ;;
    grype)
        "$TOOLS_DIR/grype" -q "docker-archive:$TMP_DIR/image.tar" -o json \
            > "$TMP_DIR/scan.json"
        ;;
esac

python3 - "$TMP_DIR/scan.json" "$SCANNER" <<'PY'
import collections, json, sys
path, scanner = sys.argv[1], sys.argv[2]
data = json.load(open(path))
if scanner == "grype":
    matches = data.get("matches", [])
    rows = [(m["vulnerability"].get("severity", "Unknown"), m["vulnerability"].get("id", ""),
             m["artifact"].get("name", ""), m["artifact"].get("version", ""),
             m["vulnerability"].get("fixedInVersion") or "none") for m in matches]
else:
    rows = []
    for result in data.get("Results", []):
        for v in result.get("Vulnerabilities", []) or []:
            rows.append((v.get("Severity", "Unknown"), v.get("VulnerabilityID", ""),
                         result.get("Target", ""), v.get("InstalledVersion", ""),
                         v.get("FixedVersion") or "none"))
counts = collections.Counter(row[0] for row in rows)
print(f"scanner={scanner}")
for severity in ("CRITICAL", "HIGH", "MEDIUM", "LOW", "UNKNOWN", "NEGLIGIBLE"):
    print(f"{severity}={sum(v for k, v in counts.items() if k.upper() == severity)}")
for severity, cve, package, installed, fixed in sorted(rows):
    if severity.upper() in {"CRITICAL", "HIGH"}:
        print(f"{severity}\t{cve}\t{package}\t{installed}\tfixed={fixed}")
blocking = sum(v for k, v in counts.items() if k.upper() in {"CRITICAL", "HIGH"})
print("IMAGE_SCAN=" + ("FAIL" if blocking else "PASS"))
sys.exit(1 if blocking else 0)
PY
