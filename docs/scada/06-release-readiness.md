# 06 — Release Readiness Assessment

Assessed on 2026-12-02, branch `fix/audit-chain-verification` from `master@0a6ec8bad`.
Every number below was measured on this workstation during this assessment; nothing is carried over from
an earlier report unless explicitly labelled as such.

## 1. Verdict

**Code is release-candidate ready. Release evidence is not complete.** No known defect blocks a tag on
functionality, but the repository has never produced a green CI run: hosted GitHub runners fail about two
seconds after queuing, with no runner assigned and zero steps executed. Until CI can actually run, or the
gate suite is run on a protected host as the release record, the release gate should stay closed.

| Gate | Result | Evidence |
| --- | --- | --- |
| Release build, 18 solutions, `-warnaserror` | PASS | 0 warnings, 0 errors (Gate 1) |
| Unit + integration + stability tests | PASS | 281/281 (Gate 2) |
| 3D GLB header & topology | PASS | 22 GLBs validated (Gate 3) |
| Backup + tamper-evident audit self-tests | PASS | producer/verifier self-tests, `--verify-deployment` 8/8 in 206 ms (Gate 4) |
| ScadaWeb read-only security & DigitalTwin3D HTTP | PASS | 22/22 GLB endpoints, headless WebGL 0 page errors (Gate 5) |
| Desktop GPU & performance budget | PASS | re-run 2026-12-04 with GUI on this host: 8 captures, hardware-accelerated, cold GLB load 46.68 ms, flow/pose 9.78 µs/frame, 80 draw calls (figures in §6) |
| Unity 2022.3.40f1 semantic compile | BLOCKED (environment) | matching editor installed and checksum-verified 2026-12-04, but activation fails: the Unity Personal entitlement expired (`LicenseGroupOfflineValidityPeriodIsExpired`) and no Hub session token exists to refresh it — sign in to Unity Hub, then re-run the batchmode compile |
| GitHub Actions | FAIL (environment) | 5 runs, each 2–3 s, `runner_name=""`, `steps=0` |

## 2. Defects resolved in this cycle

| Area | Defect (before) | Fix | Regression coverage |
| --- | --- | --- | --- |
| Control boundary | Unverified device writes reported `Success`, showing the operator a confirmed command with no read-back evidence | `RealControlAdapter` returns `Unconfirmed` with an explicit instruction to confirm field state | `RealControl_DeviceWriterPath_ReportsUnconfirmed_WithoutReadBack` |
| Control boundary | Unset `LastTelemetryAge` counted as fresh, so commands with no telemetry evidence passed the staleness gate | Absent/negative/over-age telemetry fails closed at 5 s | `TelemetryStalenessRegressionTests` (7) |
| Control boundary | A C&E matrix that parsed but rejected rules loaded silently, dropping interlocks without telling anyone | Rejections are collected, reported, and treated as a failed load | `CauseAndEffectMatrixResolutionRegressionTests` (7) |
| Control boundary | A user-writable AppData matrix copy outranked the tracked repository matrix | Resolution order: explicit path → env → repo `Config` → repo walk → cwd → AppData last | same suite, precedence tests |
| Audit chain | Torn final record threw in the logger constructor and took the HMI down | Walks back to the last self-verifying entry, resumes, reports `TailCorruptionDetail` | `AuditChainTamperRegressionTests` (11) |
| Audit chain | Truncation and deletion were undetectable: a shortened chain is still a valid prefix | `*.head` anchor records count + head hash; verified unconditionally by the readiness gate | same suite; `AuditChainGateRegressionTests` (4) |
| Readiness gate | Skipped audit verification when the audit file was absent — exactly what deletion looks like | Verifies every candidate log unconditionally | `AuditChainGateRegressionTests` |
| Readiness gate | Certified factory-default C&E rules when no matrix existed on disk | Requires a real, loadable matrix with interlocks | `CauseAndEffectGateRegressionTests` (4) |
| RBAC | An empty configured credential set failed open | Falls back to seeded accounts and reports the condition | `OperatorAuthAndAlarmRegressionTests` (9) |
| Alarming | Severity escalation on an acknowledged active alarm never re-annunciated | ISA-18.2 escalation re-annunciation | same suite |
| Audit attribution | HMI self-test wrote a synthetic `HMI_OPERATOR` that exists in no account list | Writes the signed-in principal, else `HMI_SELFTEST` | same suite |
| Backup | `pg_dump` stderr discarded; a running historian that produced no dump exited 0 | Port resolved from the container, stderr surfaced, fail-loud exit 1 | live run + forced failure (exit 1, `FATAL: role "archscada" does not exist`) |
| Backup | `verify-backup.sh` claimed audit continuity, never opened a `.jsonl`, and passed when the `.sha256` sidecar was missing | Requires sidecars; verifies GENESIS linkage + anchor agreement; auto-discovers the hash re-derivation verifier (capability-probed so a stale build cannot hang a timer) | three negative assertions inside `verify-backup.sh --self-test` |
| Backup | Audit anchor was not archived, so a truncated tail was invisible in the backup | Producer copies and checksums `*.jsonl.head` | self-test truncation case |
| Verification tooling | No way to authenticate an archived audit log without the HMI | `ArchScada.Desktop --verify-audit` | `AuditVerificationCliTests` (5) |
| Secrets | gitleaks allowlist exempted 644 files by path, so a real credential in those paths was invisible to CI and the commit hook | Allowlist is content-exact over the eight upstream literals that misfire | A/B: old config reported "no leaks found" for two planted PATs; new config reports 3 findings, exit 1 |
| Onboarding | `swarm_orchestrator.py` required gitignored `.mcp.json`; the registry declared it an owned path | Falls back to committed `.mcp.example.json`; registry owns the example | fresh-clone self-test 12/12 groups, exit 0 |
| Compatibility | `global.json` pinned SDK 8 against a `net10.0` solution | `10.0.100`, `rollForward: latestFeature` | Gate 1 build |

## 3. Test metrics

`dotnet test Plant.sln -c Release` — **281 passed, 0 failed, 0 skipped** (was 230 at onboarding start).

| Suite | Tests | Duration |
| --- | --- | --- |
| ArchScada.Desktop.Tests | 126 | 3 s |
| ArchScada.ControlBoundary.Tests | 77 | 261 ms |
| ArchScada.CoreIntegration.Tests | 46 | 378 ms |
| ArchScada.Integration.Tests | 7 | 363 ms |
| ScadaReport.Tests | 14 | 91 ms |
| ScadaCommon.Tests | 11 | 82 ms |

48 of those tests are new regression cases added for the defects in §2.

## 4. Coverage (coverlet, merged across all six suites, line rate)

| Assembly | Lines covered | Rate |
| --- | --- | --- |
| ArchScada.ControlBoundary | 1704/1872 | 91.0% |
| ArchScada.CoreIntegration | 762/865 | 88.1% |
| ArchScada.PlcSimulator | 471/632 | 74.5% |
| ArchScada.Desktop | 5347/11556 | 46.3% (dominated by UI/3D rendering paths) |
| ScadaCommon | 723/6984 | 10.4% (upstream Rapid SCADA) |
| ScadaReport | 50/684 | 7.3% |
| ScadaCommon.Log | 0/72 | 0.0% |

Safety-critical classes: `CauseAndEffectMatrixLoader` 98.2%, `SimulatedTelemetryService` 99.0%,
`CoupledPlantProcessModel` 98.0%, `OperatorAuthService` 92.2%, `ControlBoundaryEngine` 88.6%,
`ControlAuditLogger` 84.5%, `DeploymentReadinessService` 81.7%, `AuditVerificationCli` 100%,
`Isa182AlarmEngine` 73.1%, `RealControlAdapter` 66.7%.

Reproduce: `dotnet test Plant.sln -c Release --collect:"XPlat Code Coverage" --results-directory ./TestResults`
(collectors are referenced by all six ArchScada/Scada test projects as of this cycle).

## 5. Security audit results

- **Dependencies**: `dotnet list Plant.sln package --vulnerable --include-transitive` across 13 projects —
  no vulnerable packages.
- **Secrets**: `gitleaks detect` over full history — 5,254 commits, 2.54 GB, 3m0s, **0 findings** under the
  content-exact allowlist. Pre-commit `scripts/check-staged-secrets.sh` is live through the global lefthook
  dispatcher (`core.hooksPath=/home/tim/.git-hooks`).
- **Control safety**: real control requires RBAC + a matching C&E rule + telemetry younger than 5 s, and
  fails closed on any missing evidence. `Success` is only reachable through the read-back-verifying
  tele-command dispatcher. No operator-initiated device-control path exists in Desktop or Web today
  (`IsRealControlAuthorized = false`), so the boundary is not yet exercised in production.
- **Audit trail**: SHA-256 chained from `GENESIS`, anchor-checked count/head. Explicitly **not** guaranteed:
  linkage checks alone do not detect a field edited inside a still-linked entry (verified — such a log passes
  shell checks and fails only `--verify-audit`), and neither check resists a coordinated rewrite of log and
  anchor by someone with write access. Off-host write-once copies remain necessary for non-repudiation.
- **Backup**: a zero exit from `create-backup.sh` now means data is in the archive; `verify-backup.sh`
  refuses archives missing checksum evidence, broken chains, or an anchor disagreement.

## 6. Performance

From this cycle (measured): readiness verification 8 checks in 206 ms; PLC simulator self-test 170 ms;
audit self-test appends plus anchor writes in tens of ms; gitleaks history scan 3m0s over 2.54 GB.

Gate 6 re-run 2026-12-04 (X11, `DISPLAY=:0`, Release build of `b4475db45`): `PNGs=8, IsHardwareAccelerated=True,
ColdGlbLoadMs=46.68, FlowAndPoseMicrosPerFrame=9.78, LastFrameDrawCalls=80` — gate PASS. The 2026-12-01 run
(cold parse of 22 GLBs 100.08 ms, static GPU buffers 6.44 MiB, per-frame simulation cost 36.22 µs, managed
mesh-cache heap 32.73 MiB, zero per-frame VBO re-uploads) remains as prior deeper-trace evidence.

Unity semantic-compile status: the `ProjectVersion.txt` revision was a fabricated hash (`f2a0f6a0b1c2`);
corrected 2026-12-04 to the real `2022.3.40f1` revision `cbdda657d2f0` (verified against Unity's release API).
Unity 2022.3.40f1 was installed from the official tarball (MD5 `7e0f5ea8009ec38fb80b7d43f311656c`, matches the
API integrity field) to `~/Unity/Hub/Editor/2022.3.40f1`. The batchmode compile cannot run until the editor is
activated — see the gate table.

## 7. Remaining non-blocking items

| Priority | Item | Location | Recommendation |
| --- | --- | --- | --- |
| P2 | Live mode presents random-walked simulated values as non-stale `GOOD` for tags with no live snapshot (21 of 45) | `ArchScada/ArchScada.Desktop/Services/SimulatedTelemetryService.cs:970-979` | Mark those tags `SIMULATED`/uncertain instead of clearing staleness; needs a product decision because it changes what operators see |
| P2 | `TelemetryUpdated` raised on a thread-pool thread after `ConfigureAwait(false)`, so subscribers mutate UI-bound collections off the UI thread | `ArchScada/ArchScada.Desktop/Services/SimulatedTelemetryService.cs:1078` | Marshal to the dispatcher in the handler; add a threading assertion test |
| P2 | Silo mass balance omits the seconds-per-hour factor, over-driving level change ~36× per 2.5 s tick | `ArchScada/ArchScada.Desktop/Services/CoupledPlantProcessModel.cs:148` | Fix the units with a bounded-level regression test |
| P3 | Synchronous historian write reads stdout fully before stderr and relies on a `WaitForExit(5000)` that can be reached only after both reads | `ArchScada/ArchScada.CoreIntegration/SqliteHistorianStore.cs:378-386` | Read both streams concurrently (as the async path at :334 does) to avoid pipe-buffer deadlock |
| P3 | `ReadOnlyHardeningMiddleware` has no unit coverage: ScadaWeb is not in `Plant.sln`, so the collector never sees it | `ScadaWeb/ScadaWeb/` | Add a ScadaWeb test project, or accept HTTP-gate-only evidence and say so in `docs/scada/04-…` |
| P3 | Two gate invocations are conditional on binaries existing and silently no-op otherwise; Gate 6 is always skipped in CI (it passes when run with a display, as on 2026-12-04) | `verify-quality-gates.sh:220-227` | Fail when the binary is expected but absent; record GPU evidence separately |
| P3 | `deploy/systemd/*` reference `/opt/archscada`, which `install-local.sh` never creates (it installs to `~/.local/share/archscada`) | `deploy/systemd/`, `deploy/scripts/install-local.sh:8` | Either ship a system-wide install mode or drop the system units |
| P3 | `install-local.sh:126-128` installs `provision-postgres.sh` whose `REPO_ROOT` derivation is invalid outside the repo | `deploy/scripts/provision-postgres.sh` | Resolve paths relative to the installed prefix |
| P1 (ops) | GitHub Actions jobs never allocate a runner: 4 consecutive runs failed in ~2 s with 0 steps | account-level, not repo | Restore hosted minutes, then re-run CI on the release commit |
| P2 (ops) | `master` is unprotected — no required reviews or status checks | `gh api repos/…/branches/master/protection` → 404 | Enable protection before tagging a release |

## 8. Environment observations needing owner decision

- The working tree contained a coherent, unrelated Python subsystem created during this session that I did
  not author and did not commit: `billing_resilience/`, `tests/billing_resilience/`,
  `benchmarks/benchmark_billing_resilience.py`, `runbooks/billing-resilience.md`, `pyproject.toml`,
  `deploy/Dockerfile`, `deploy/migrations/`, `deploy/policy/audit_immutable.sql`. They are left in place and
  excluded from this branch's commit; an unrelated subsystem should not ride into a SCADA release. Their own
  benchmark output (SQLite WAL, `synchronous=FULL`) reported 1,335,471 classifications/s and
  10,000-step workflows in 0.63 s — unverified by me, and out of scope here.
- Two containers unrelated to this repository publish on all interfaces on this workstation:
  `scada-postgres` (`0.0.0.0:5432->5432`) and `supabase_db_database` (`0.0.0.0:54322->5432`). The Arch SCADA
  historian is correctly bound to `127.0.0.1:55432`.

## 9. Recommended path to a tagged release

1. Restore CI runner capacity (or record `./verify-quality-gates.sh` output on the release host as the
   evidence artifact) and get one green run on the release commit.
2. ~~Run Gate 6 with the GUI enabled on target hardware~~ — done 2026-12-04 on this host, gate PASS (§6).
3. Protect `master` and require the CI check before merge.
4. Decide the disposition of the `billing_resilience` tree and the two `0.0.0.0` containers.
5. Fix the P2 items in §7 or record them as accepted for `v6.2.0` with owner and date.
6. Tag from the release branch; `CHANGELOG.md` already carries the accumulated unreleased entries.
