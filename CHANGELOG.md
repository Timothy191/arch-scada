# Changelog

All notable changes to Arch SCADA are documented here. The format follows
[Keep a Changelog](https://keepachangelog.com/en/1.1.0/), and the project adheres to
[Semantic Versioning](https://semver.org/spec/v2.0.0.html). Tags continue the upstream Rapid SCADA
series (`v6.1.x`).

## [1.0.0] - 2026-12-02

### Added

- Standalone `billing_resilience` package v1.0.0: billing classifier (C1),
  append-only checksummed audit (C2), skip-and-continue state machine (C3),
  idempotent replay (C4), PostgreSQL adapter and immutable policy, GitHub
  account-lock preflight, and opt-in transactional outbox.
- Runner-agnostic release gate `ci/run-all.sh` and GitLab CI fallback; GitHub
  Actions remains externally blocked by an account billing lock.
- Canonical reconstructed acceptance criteria, downstream at-least-once
  integration contract, observability/SLO specification, DR/restore drill,
  rollback and shadow-rollout doctrine, DB provisioning SQL, compliance map,
  SBOM/checksums/signing procedure, and CAB go/no-go document.
- Optional `prometheus` extra; the default install still has no runtime
  dependencies.

## [Unreleased] — onboarding remediation (branches `fix/remediate-onboarding-gaps` → `master` → `fix/audit-chain-verification`, 2026-12-02)

Verification baseline for this section: Release build with `-warnaserror` at 0 warnings / 0 errors,
**281 tests passing** across 6 suites (was 230), and all six quality gates green — Gates 1–5 headless and
Gate 6 (Desktop GPU budget) re-run with the GUI on 2026-12-04
(see `docs/scada/06-release-readiness.md`).

### Fixed

- **2026-12-04**: `ArchScada.Unity`'s `ProjectVersion.txt` pinned the real editor version 2022.3.40f1 to a
  fabricated revision hash (`f2a0f6a0b1c2`); corrected to the genuine revision `cbdda657d2f0` from Unity's
  release API, so Unity Hub no longer treats the pin as a mismatched install.

### Added

- **Audit chain anchor** (`ControlAuditLogger`): a sibling `*.head` file records the entry count and
  chain head on every append. An append-only SHA-256 chain cannot prove that nothing was removed from
  the end — a truncated log is still a valid prefix from `GENESIS` — so tail truncation, whole-file
  deletion, and in-place rewriting are now detectable. The anchor is not a keyed HMAC or an off-host
  anchor; a writer with directory permissions can rewrite both files.
- `ControlAuditLogger.TailCorruptionDetail` reports a log that could not be walked to a
  chain-consistent tail at startup, without preventing the HMI from launching.
- `CauseAndEffectMatrixLoader.DefaultMatrixFileName`, and a `LoadFromJson` overload that reports the
  matrix entries it rejected instead of discarding them silently.
- `DeploymentReadinessOptions.CauseAndEffectMatrixPath` so the enforced matrix is selectable and
  testable per environment.
- 48 new regression tests: `AuditChainTamperRegressionTests`, `TelemetryStalenessRegressionTests`,
  `CauseAndEffectMatrixResolutionRegressionTests` (ControlBoundary); `AuditChainGateRegressionTests`,
  `CauseAndEffectGateRegressionTests`, `OperatorAuthAndAlarmRegressionTests`,
  `AuditVerificationCliTests` (Desktop).
- `.mcp.example.json`: the committed MCP server-name contract.
- `ArchScada.Desktop --verify-audit <path>`: headless re-derivation of every audit entry hash, so an
  archived control log can be authenticated without the HMI. Covered by `AuditVerificationCliTests`.
- `deploy/scripts/audit-chain-fixture.sh`: shared self-test fixture producing a chained audit log plus its
  anchor, used by both backup scripts.
- `docs/scada/06-release-readiness.md`: measured release readiness assessment (build, 281 tests, coverage,
  security scans, gate results, remaining items) linked from `README.md`.
- This `CHANGELOG.md`.

### Fixed

- **Audit logger could brick HMI startup.** A torn final record from a power loss made the logger
  throw in its constructor, taking the whole shell down; it now walks back to the last
  self-verifying entry, resumes the chain there, and reports the damage instead of crashing or
  silently rewinding to `GENESIS`.
- **Stale/unknown telemetry failed open.** The boundary treated an unset `LastTelemetryAge` as fresh,
  so a command with no telemetry evidence passed the staleness gate. Absent, negative, and
  over-5-second ages now block.
- **RBAC failed open on an empty credential set.** Replacing the seeded accounts with a configured
  set that resolved to no users left the auto-adopted operator identity authenticated, granting
  control privileges to a principal that cannot be named in an audit record. It now drops to an
  unauthenticated read-only observer.
- **ISA-18.2 escalation never re-annunciated.** Crossing a harder limit on an already-acknowledged
  alarm kept the acknowledgement silently, because `AlarmItem.Severity` is immutable and the item was
  never replaced. An escalation now replaces the entry, clears the acknowledgement, and re-raises the
  horn; de-escalation still keeps the standing acknowledgement.
- **Unverified device writes were reported as confirmed.** The `RealControlAdapter` device-writer path
  returned `Success` with `ExecutedOnDevice = true` and no read-back. It now returns `Unconfirmed` with
  the reason in the audit record; only the tele-command dispatcher path can report `Confirmed`.
- **Readiness gate skipped the audit check when the audit file was absent** — exactly what a deletion
  looks like — and **certified the built-in fallback C&E matrix** rather than the engineered matrix on
  disk. Both conditions now load from disk and fail the gate with the loader's reason.
- **Partially damaged C&E matrices loaded silently.** One malformed rule previously vanished from the
  enforced interlock set while the load reported success; any rejection now fails the load.
- **Matrix resolution order.** A user-writable `%LocalAppData%` copy outranked the tracked
  `ArchScada/Config/CauseAndEffectMatrix.json`; tracked and installed locations now win, with
  `ARCHSCADA_CE_MATRIX_PATH` and an explicit path still available as deliberate overrides.
- **HMI self-test audit attribution.** The interlock audit recorded a synthetic `HMI_OPERATOR`; it now
  records the signed-in operator, falling back to `HMI_SELFTEST` when nobody is authenticated.
- **Backup failures were silent.** `create-backup.sh` discarded `pg_dump` stderr, logged a failed dump
  at INFO, and exited 0 when the historian produced nothing. It now captures and reports the
  diagnostic, warns when no PostgreSQL data is included, and exits non-zero when a running historian
  yields no dump. The historian port is resolved from the running container instead of assuming 5432,
  which matters because `provision-postgres.sh` moves to 55432 when 5432 is occupied.
- **Quality gate aborted on a fresh clone.** `swarm_orchestrator.py` required the gitignored
  `.mcp.json`, and the Security specialist owned that same untracked path. The loader now falls back to
  `.mcp.example.json`, and ownership moved to the tracked template.
- **Gitleaks allowlist blinded 644 files.** The path-based allowlist exempted whole directories from
  every rule, so a real credential committed into `LangPack/**` or a mimic language file was invisible
  to both CI and the pre-commit hook (verified: two planted PATs reported "no leaks found"). The
  allowlist is now content-exact over the eight upstream literals that misfire, so every file is
  scanned and only those literals are exempt.
- **`global.json` pinned SDK 8 for a `net10.0` solution.** Rolled forward to `10.0.100` /
  `latestFeature`, so a machine without an SDK 10 fails with a clear SDK message instead of a
  confusing target-framework error.
- **`verify-backup.sh` claimed an audit check it never ran.** The header promised "tamper-evident control
  audit log continuity" while the script never opened a `.jsonl` file, and a missing `.sha256` sidecar
  printed the digest and passed — deleting the integrity evidence deleted the check. It now verifies
  linkage from `GENESIS` and anchor agreement for every archived audit log, treats an absent sidecar as a
  failure, auto-discovers `ArchScada.Desktop --verify-audit` for hash re-derivation (with a capability
  probe, so a stale installed build that would fall through to the GUI cannot hang a backup timer), and its
  self-test asserts rejection of a deleted middle entry, a missing sidecar, and a tail-truncated log.
  Verified against a real C#-written chain: an entry with `user` edited passes linkage/anchor checks and is
  rejected only by re-derivation.
- **Backups could not detect audit truncation.** `create-backup.sh` copied the audit log but not its
  `*.head` anchor, which is the only evidence that entries were removed from the tail; the anchor is now
  archived and checksummed, and a live log without one is reported.
- Documentation test-count drift: `README.md`, `docs/scada/05-3d-chpp-process-simulation.md`,
  `ONBOARDING_INSIGHTS_REPORT.md`, and `docs/scada/onboarding-insights-and-stabilization.md` are
  synchronized to the verified 281-test baseline.
- **Gate 1 could not pass from a clean restore.** `ScadaCommon.csproj` pinned `System.Composition`
  `2.0.0` (nonexistent; NuGet resolved 5.0.0 and emitted 22 NU1603 warnings, fatal under
  `-warnaserror`). Pinned to `8.0.0`, matching the rest of the solution, and documented the public
  `SamplePlugin` members so the enforced XML-doc policy no longer reports CS1591.
- **Unity tier did not compile.** Removed an 81-line duplicated `IGridReferenceProvider` implementation
  emitted after the `GridSystem` namespace/class close, added the missing `ArchScada.DigitalTwin` /
  `ArchScada.Unity` imports, and synchronized `BN-201`, `WP-301`, `CV-201`, `CV-202`, `CV-203`,
  `CV-301`, and `CV-302` transforms in `ArchScadaSceneBuilder.cs` to `Plant3DSceneData.cs`.
- **USD validator was host-specific and stale.** `UsdBridgeService` hardcoded `/home/tim/Projects/Plant`
  paths and asserted 109 nodes. It now resolves the repository root (with `ARCHSCADA_REPO_ROOT`
  override), regenerates into a temporary stage instead of rewriting the tracked one, validates the
  108-node / 22-model baseline, selects the `pxr` interpreter via `OPENUSD_MCP_PYTHON` or the
  documented uv install, and is exercised by `UsdSnapshotTests`.

## [6.1.1] — historical

See `git log --tags --simplify-by-decoration` for the pre-changelog history.

[Unreleased]: https://github.com/Timothy191/arch-scada/compare/v6.1.1...HEAD
