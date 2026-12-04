#!/usr/bin/env bash
# Sign and verify the release wheel, SBOM and image digest.
#
# This script is intentionally parameterised and refuses to invent key material.
# Run it only where an owner-controlled signing identity is present.
set -euo pipefail

MODE="${SIGNING_MODE:-keyless}"
WHEEL="${WHEEL:-/tmp/br-release-dist/billing_resilience-1.0.0-py3-none-any.whl}"
SBOM="${SBOM:-deploy/sbom.json}"
IMAGE_DIGEST="${IMAGE_DIGEST:-}"
OUT_DIR="${OUT_DIR:-deploy/signatures}"
COSIGN="${COSIGN:-cosign}"

usage() {
    echo "usage: SIGNING_MODE=keyless|key|gpg $0" >&2
    echo "  keyless requires an OIDC identity; key requires COSIGN_KEY" >&2
    echo "  gpg produces detached armored signatures for wheel and SBOM" >&2
    exit 2
}

[[ -f "$WHEEL" ]] || { echo "wheel not found: $WHEEL" >&2; exit 1; }
[[ -f "$SBOM" ]] || { echo "SBOM not found: $SBOM" >&2; exit 1; }
mkdir -p "$OUT_DIR"

case "$MODE" in
    keyless)
        command -v "$COSIGN" >/dev/null || { echo "cosign not found" >&2; exit 1; }
        "$COSIGN" sign-blob --yes --bundle "$OUT_DIR/wheel.sigstore.json" "$WHEEL"
        "$COSIGN" verify-blob --bundle "$OUT_DIR/wheel.sigstore.json" "$WHEEL"
        "$COSIGN" sign-blob --yes --bundle "$OUT_DIR/sbom.sigstore.json" "$SBOM"
        "$COSIGN" verify-blob --bundle "$OUT_DIR/sbom.sigstore.json" "$SBOM"
        if [[ -n "$IMAGE_DIGEST" ]]; then
            "$COSIGN" sign --yes "$IMAGE_DIGEST"
            "$COSIGN" verify "$IMAGE_DIGEST"
        fi
        ;;
    key)
        : "${COSIGN_KEY:?COSIGN_KEY must point at an owner-controlled private key}"
        command -v "$COSIGN" >/dev/null || { echo "cosign not found" >&2; exit 1; }
        "$COSIGN" sign-blob --yes --key "$COSIGN_KEY" --bundle "$OUT_DIR/wheel.sigstore.json" "$WHEEL"
        "$COSIGN" verify-blob --key "${COSIGN_PUB:-}" --bundle "$OUT_DIR/wheel.sigstore.json" "$WHEEL"
        "$COSIGN" sign-blob --yes --key "$COSIGN_KEY" --bundle "$OUT_DIR/sbom.sigstore.json" "$SBOM"
        "$COSIGN" verify-blob --key "${COSIGN_PUB:-}" --bundle "$OUT_DIR/sbom.sigstore.json" "$SBOM"
        ;;
    gpg)
        command -v gpg >/dev/null || { echo "gpg not found" >&2; exit 1; }
        gpg --batch --yes --armor --detach-sign --output "$OUT_DIR/wheel.asc" "$WHEEL"
        gpg --batch --verify "$OUT_DIR/wheel.asc" "$WHEEL"
        gpg --batch --yes --armor --detach-sign --output "$OUT_DIR/sbom.asc" "$SBOM"
        gpg --batch --verify "$OUT_DIR/sbom.asc" "$SBOM"
        ;;
    *) usage ;;
esac

sha256sum "$WHEEL" "$SBOM" > "$OUT_DIR/SHA256SUMS"
echo "signed artifacts written to $OUT_DIR"
