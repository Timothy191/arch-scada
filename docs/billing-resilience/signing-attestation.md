# Signing Attestation — billing-resilience v1.0.0

**Status: Signing: NOT MEASURED — cosign binary present but no OIDC identity
or key material; no GPG secret key present in build environment. Script
prepared and reviewed; execute at release time with an owner-controlled key.**

## Probe output

```text
$ cosign version
GitVersion:    v3.1.6
GitCommit:     252f10a80ba871152a12e5ee324ad1e02c85d079
BuildDate:     2026-11-25T21:32:12Z

$ gpg --list-secret-keys
(no output)
```

The cosign binary was downloaded into `/tmp/br-tools`. It is not part of the
repository and is not a release dependency. Keyless signing requires an OIDC
identity and browser/device authorization; this environment has neither.
Creating a key pair would not establish an owner-controlled identity and was
not done.

## Prepared procedure

`scripts/release/sign-artifacts.sh` signs and verifies the wheel, SBOM, and
(optionally) the image digest in `keyless`, `key`, or `gpg` mode. It refuses
to run when the required key/identity is absent.

Script SHA-256: `392bdba4770914c32ef998db62b07a02fe9173d89d512c2e9bf48da9fb418cbf`

## Execution at release time

```bash
# keyless with an authorized OIDC identity
SIGNING_MODE=keyless IMAGE_DIGEST=sha256:7cdb157d378af119b42020ecc94f9e768b8bf771883d990179e0ee48199afef4 \
  scripts/release/sign-artifacts.sh

# or an owner-controlled GPG key
SIGNING_MODE=gpg scripts/release/sign-artifacts.sh
```

Bundles/signatures are written to `deploy/signatures/`. Only after the
verification commands succeed may the release record state SIGNED.

## What is not claimed

No verifiable signature exists. The wheel, SBOM, and image are unauthenticated.
