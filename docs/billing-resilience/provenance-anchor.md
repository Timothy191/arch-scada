# Provenance Anchor — billing-resilience v1.0.0

**UNSIGNED.** This is a SHA-256 integrity anchor, not a cryptographic
signature. It proves the listed bytes match the bytes reviewed; it does not
prove who produced them.

| Field | Value |
|---|---|
| Release commit | `0d832ce9d` |
| Annotated tag | `billing-resilience-v1.0.0` |
| Branch at release | `master` |
| Image manifest | `sha256:7cdb157d378af119b42020ecc94f9e768b8bf771883d990179e0ee48199afef4` |
| Manifest file | `deploy/provenance-anchor.txt` |
| Combined SHA-256 | `e04ae5e4e4c01f5b1abbadf4b81d4922afe491d62be19b85a8dcdc7798194a30` |

The combined digest is SHA-256 over `deploy/provenance-anchor.txt` **before**
the final `combined_sha256=` line is appended. Recompute it with:

```bash
sed '/^combined_sha256=/d' deploy/provenance-anchor.txt | sha256sum
```

## Artifacts covered

The manifest lists SHA-256 values for the release wheel, SBOM, pinned base
image lock, Dockerfile, raw grype scan, unsigned risk acceptance, image
remediation record, signing attestation, signing/rescan scripts, CAB sign-off
index, go/no-go record, go-candidate record, shadow runbook, local RTO/RPO
record, and CI adoption record.

The wheel is an external release asset; its manifest label is
`billing_resilience-1.0.0-py3-none-any.whl`, SHA-256
`1a47a182246ac2d5088094900c5d6afe69e8c3e980bec1ba7e5fa0c396931ff2`.

## Git note

A local git note under `refs/notes/provenance` records this digest against
`0d832ce9d`. The note is not signed and is not pushed by this work. Verify:

```bash
git notes --ref=provenance show 0d832ce9d
```

## Limits

- No release signature exists: `signing-attestation.md`.
- The tag is not moved.
- The working tree contains the Phase 5 evidence files; the release commit is
  still `0d832ce9d`. The manifest describes the evidence bytes, not a tagged
  tree containing every evidence file.
- Scanner database is dated 2026-03-09; the one HIGH is a disputed false
  positive, not a suppressed finding.
