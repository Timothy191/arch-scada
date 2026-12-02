# Billing Resilience Release Signing

## Status

**NOT MEASURED.** This host has no cosign binary and no GPG secret key. No
release artifact was signed for this run. The go/no-go decision is NO-GO until
the signing step is completed and verified.

## Preferred: cosign keyless

    cosign sign-blob --yes \
      --output-signature deploy/billing_resilience-1.0.0.whl.sig \
      --output-certificate deploy/billing_resilience-1.0.0.whl.pem \
      /path/to/billing_resilience-1.0.0-py3-none-any.whl

    cosign sign --yes \
      registry.example/billing-resilience@sha256:<image-digest>

Verify:

    cosign verify-blob \
      --certificate deploy/billing_resilience-1.0.0.whl.pem \
      --signature deploy/billing_resilience-1.0.0.whl.sig \
      --certificate-identity <workflow-identity> \
      --certificate-oidc-issuer https://token.actions.githubusercontent.com \
      /path/to/billing_resilience-1.0.0-py3-none-any.whl

    cosign verify registry.example/billing-resilience@sha256:<image-digest> \
      --certificate-identity <workflow-identity> \
      --certificate-oidc-issuer https://token.actions.githubusercontent.com

## Alternative: GPG detached signature

    gpg --armor --detach-sign --output deploy/billing_resilience-1.0.0.whl.asc \
      /path/to/billing_resilience-1.0.0-py3-none-any.whl

    gpg --verify deploy/billing_resilience-1.0.0.whl.asc \
      /path/to/billing_resilience-1.0.0-py3-none-any.whl

## Release gate

Signing is not complete until the verifier command exits 0 with a key or OIDC
identity controlled by the release owner. Do not replace signing with a
checksum; checksums detect accidental corruption, not authenticity.

## Artifacts to sign

- Wheel: billing_resilience-1.0.0-py3-none-any.whl
- Image digest recorded in deploy/checksums.txt
- SBOM: deploy/sbom.json
- Git tag: billing-resilience-v1.0.0

After signing, add the signature paths to deploy/checksums.txt and update
docs/billing-resilience/go-no-go.md. Signing artifacts are not committed yet
because no key was available.
