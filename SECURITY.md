# Security

## Git credential hygiene

- Never embed tokens in remote URLs. Use `https://github.com/OWNER/REPO.git` or SSH.
- Store credentials in a secret manager or via `gh auth login`; never in `.git/config`,
  `.git-credentials`, scripts, or docs.
- `scripts/check-git-secrets.sh` scans every git config file git reads (local, global,
  system, includes) and plaintext credential stores for GitHub token patterns and URLs
  with embedded userinfo. It prints only file/line and exits non-zero on findings.
- The check runs in the lefthook `pre-push` hook.

### If a token was exposed

1. Revoke it in GitHub: Settings → Developer settings → Personal access tokens
   (classic or fine-grained) → delete the token.
2. Create a least-privilege replacement: fine-grained, scoped to the required
   repository, granting only Contents and Pull requests (read/write), with an expiry.
3. Store it in a secure secret store and load it at runtime (for example
   `gh auth login` or a secret-manager export). Do not paste it into URLs or files.
4. Strip credentials from remotes:
   `git remote set-url origin https://github.com/OWNER/REPO.git`
5. Re-run `scripts/check-git-secrets.sh` and confirm it passes.
6. Audit recent token usage and revoke any additional sessions/SSO authorizations.

## Secret scanning

- Lefthook runs `gitleaks protect --staged` on every commit; CI runs `gitleaks detect` over full history
  (`gitleaks-action@v2`).
- `.gitleaks.toml` allowlists only the exact literal values of known upstream Rapid SCADA strings. There are
  no path, file-extension, or directory exemptions: a rule's `paths` and `regexes` are ANDed, and the global
  allowlist matches the secret value rather than the surrounding line, so any path-wide exception would stop
  the scan from seeing a real credential committed in that file.
- Verified by A/B: with the previous path-based allowlist, two synthetic credentials planted in allowed paths
  produced "no leaks found"; under the value-based policy the same content produced 3 findings and exit 1,
  while the repository's own history scans clean (0 findings).

## Control-command safety

- Real device control requires RBAC authorization, a matching Cause & Effect rule, and telemetry no older than
  `MaxTelemetryAgeForControl` (5 s). Stale, absent, or non-GOOD telemetry fails closed.
- `RealControlAdapter` reports `Unconfirmed`, not `Success`, when a device writer is configured without
  read-back verification; only the `ITeleCommandDispatcher` path confirms the device actually moved. Operators
  must confirm field state for `Unconfirmed` results.
- The Cause & Effect matrix is loaded and validated from disk for the deployment readiness gate. Any rule that
  fails validation causes the whole file to be treated as a failed load rather than silently dropping
  interlocks. Tracked repository locations take precedence over the user-writable AppData copy.
- Every command, rejection, and self-test entry is written to the append-only SHA-256 audit chain with the
  signed-in operator identity (self-test entries are labelled `HMI_SELFTEST` rather than a synthetic operator).

## Audit chain integrity

- Each entry carries the SHA-256 of the previous entry, seeded from `GENESIS`; `VerifyChainIntegrity()`
  recomputes the chain and the deployment readiness gate runs it unconditionally, so a deleted log fails the
  gate instead of reporting "no findings". Torn tail records are detected and recoverable.
- A separate `*.head` anchor records the last entry hash and count, which detects tail truncation and whole-file
  deletion.
- `ArchScada.Desktop --verify-audit <file>` re-derives every entry hash offline, so an archived audit log can be
  authenticated without the HMI. `deploy/scripts/verify-backup.sh` calls it automatically (or through
  `ARCHSCADA_AUDIT_VERIFIER`) and degrades to linkage-plus-anchor checks with a warning when no verifier is found.
- **Not guaranteed**: linkage and anchor checks alone do **not** detect a field edited inside a still-linked entry
  — verified: a log with `user` changed passes shell-level checks and is only rejected by hash re-derivation.
  Neither check resists a coordinated rewrite of the log and its anchor by someone with write access to the
  directory, and the chain is not a protected store. Off-host, write-once copies are required for
  non-repudiation.

## Backup integrity

- `deploy/scripts/create-backup.sh` resolves the historian port from the running container when neither `PGPORT`
  nor `ARCHSCADA_PGPORT` is set, so it cannot silently dump an unrelated server on 5432.
- If the historian container is running but no dump is produced, the script exits non-zero with the captured
  `pg_dump` diagnostics. A zero exit means data is in the archive.
- The producer also copies the audit chain anchor (`*.jsonl.head`) so truncation is detectable from the backup
  alone; a missing anchor on the live log is reported as a warning.
- `deploy/scripts/verify-backup.sh` **requires** the `.sha256` sidecar for every artifact it certifies. Absence
  used to print the digest and pass, which turned the integrity check into a formality once the sidecar was
  deleted. Its self-test asserts rejection of a deleted middle entry, a missing sidecar, and a tail-truncated
  log.

## Known gaps (as of 2026-12-02)

- A `scada-postgres` container unrelated to this repo publishes `0.0.0.0:5432`; it is outside repository scope
  but is network-exposed on this workstation.
- GitHub Actions cannot run: the account is blocked by a billing/credit-card issue, so CI evidence for these
  remediations is local-only until that is resolved.
- `master` is unprotected (no required reviews or status checks).
- `ReadOnlyHardeningMiddleware` has no unit-test coverage; its behavior is verified only through the read-only
  HTTP gate.
