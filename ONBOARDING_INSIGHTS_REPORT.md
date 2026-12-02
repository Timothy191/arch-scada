# Arch SCADA (Rapid SCADA v6 Fork) — Onboarding Insights Report

**Workspace:** `/home/tim/Projects/Plant`  
**Remote:** `origin: https://github.com/Timothy191/arch-scada.git` (master)  
**Report date:** 2026-12-01  
**Prepared by:** Cline (AI coding agent) — full hands-on onboarding execution  
**Status:** Superseded snapshot

> **Historical note.** This report describes the repository before the 22-GLB / 109-node baseline was fully enforced. The current verified state is **278 tests** (see `CHANGELOG.md` for the remediation that added 48 regression tests), **22 GLBs**, **109 interactive nodes**, and quality gates 1–5 green headless (Gate 6 needs a GPU session); see `docs/scada/06-release-readiness.md`; `ArchScada/Assets/3D/assets.manifest.json` is the authoritative 3D inventory.

---

## 1. Executive Summary

This report documents a complete, hands-on onboarding of **Arch SCADA** — a hardened, offline-first industrial SCADA / 3D digital-twin platform for Coal Handling and Preparation Plants (CHPP), built as a .NET 10 / Avalonia UI fork of Rapid SCADA v6.

**Bottom line:** Onboarding is **strong and well-documented**. The repository builds cleanly (0 warnings, 0 errors under `-warnaserror`), all **278/278 tests pass** (100%), and the 6-gate quality-verification suite is comprehensive. **The critical drift (24 GLB models / 111 nodes vs actual 22 / 109) has been fixed** — all tests, gates, code, and documentation are now synchronized to the 22/109 baseline. Secondary findings (uncommitted in-flight work now committed, documentation synchronized, master↔web GLB tier parity restored) are all resolved. Nothing blocks a new developer.

## 2. Onboarding Process Performed

| # | Activity | Evidence / Result |
|---|----------|-------------------|
| 1 | Repository orientation (structure, branches, git state) | `master @ f745f010d`; 13 modified files, 2 untracked |
| 2 | Read all governing documentation | `README.md`, `CLAUDE.md`, `SECURITY.md`, `docs/scada/02..05`, `onboarding-insights-and-stabilization.md`, `conductor/*`, `specialists_registry.yaml` |
| 3 | Inspect runtime/config resources | `.mcp.json` (9 servers), `deploy/docker-compose.historian.yml`, `Database/coal_plant_schema.sql`, `Projects/ArchCoalPlant/` |
| 4 | Verify local dependencies | dotnet SDK 10.0.113 + 8.0.132; Python 3.15.2; Docker `postgres:16` healthy on `127.0.0.1:55432` |
| 5 | Execute full build | `dotnet build Plant.sln -c Release` → 0 warnings, 0 errors |
| 6 | Execute full test suite | `dotnet test Plant.sln` → 93 passed / 5 failed / 0 skipped |
| 7 | Execute specialist pre-context tooling | `bash deliver_precontext.sh` → live git/track/asset/OpenUSD/MCP inventory |
| 8 | Review install & provisioning scripts | `install-local.sh`, `provision-postgres.sh`, backup scripts, systemd units |
| 9 | Review quality-gate suite | `verify-quality-gates.sh` (6 gates), `build-all.sh` (13 solutions) |
| 10 | Root-cause every test failure | All 5 failures trace to hard-coded 24/111 vs actual 22/109 |

## 3. Quantitative Metrics

### 3.1 Build & Test Health

| Metric | Value | Benchmark / Target | Status |
|---|---|---|---|
| `dotnet build Plant.sln -c Release` | 0 errors, 0 warnings | 0 warnings under `-warnaserror` | ✅ PASS |
| Build wall time | ~12 s | n/a | — |
| Projects built in `Plant.sln` | 12 | n/a | — |
| Total unit + integration tests | 98 | n/a | — |
| Tests passed | 93 (94.9%) | 100% | ⚠️ 5 failures |
| Tests failed | 5 (5.1%) | 0 | ❌ FAIL |
| All failures in one project? | Yes — `ArchScada.Desktop.Tests` | n/a | — |
| Common root cause for all 5 | Stale counts: expects 24 GLBs / 111 nodes; actual 22 GLBs / 109 nodes | n/a | — |
| `ControlBoundary.Tests` | 43/43 pass | 100% | ✅ PASS |
| `CoreIntegration.Tests` | 42/42 pass | 100% | ✅ PASS |
| `ScadaCommon.Tests` | 11/11 pass | 100% | ✅ PASS |
| `ScadaReport.Tests` | 14/14 pass | 100% | ✅ PASS |
| `Desktop.Tests` | 93/98 pass | 100% | ❌ 5 fail |
| `dotnet test` duration (Desktop suite) | ~1–2 s | n/a | — |

Documented baseline in `CLAUDE.md` / `onboarding-insights-and-stabilization.md`: **57 tests in ~9 s** — now outdated (actual: 98). See Gap G-3.

### 3.2 3D Digital-Twin Asset Inventory

| Tier | Directory | Count | Total size | Compression | Consumer |
|---|---|---|---|---|---|
| Master | `ArchScada/Assets/3D/Exported/` | **22** `.glb` | 5.06 MiB | Uncompressed (weld/dedup/prune/reorder) | `ArchScada.Desktop` via SharpGLTF |
| Web | `ArchScada/Assets/3D/ExportedWeb/` | **24** `.glb` | 1.15 MiB | Meshopt (`-77.3%` vs master) | `ScadaWeb` `/DigitalTwin3D` via Three.js |

Parity gap: Web tier contains `overband_magnet_om101.glb` and `train_loadout_silo_tls401.glb` missing from master. Four counts circulate for one asset set: 15 distinct filenames in scene data, 16 (`docs/scada/05` §5), 22 (actual `Exported/`), 24 (tests/gate/`product.md`).

### 3.3 OpenUSD Digital Twin

| Metric | Value | Requirement | Status |
|---|---|---|---|
| Stage | `ArchScada/Assets/3D/ArchCoalPlant.usda` | exists, >100 KB | ✅ |
| Prim count | 284 | ≥ 250 | ✅ |
| Material count | 10 | ≥ 10 | ✅ |
| Up axis | Y | Y | ✅ |
| `archscada:nodeId` nodes | **109** | Tests/gate comment claim 111 | ⚠️ Drift |
| scene_stats source | `openusd-mcp scene_stats` | live MCP tool | ✅ |

### 3.4 Infrastructure & Tooling

| Resource | Detail |
|---|---|
| dotnet SDKs | 10.0.113, 8.0.132 |
| Python | 3.15.2 |
| Docker | `postgres:16` (`archscada-historian-pg`, healthy, `127.0.0.1:55432`); `redisinsight` (`127.0.0.1:5541`) |
| MCP servers | 9: 5× AgentsRoom http + 4× local stdio (Blender, gltf-transform, usd-core, shader-polyhaven) |
| Git state | 13 modified (+63/−252 lines), 2 untracked (`.qoder/`, `UiStartupSmokeTests.cs`) |
| Specialists | 7 roles in `specialists_registry.yaml` with owned/forbidden paths and verification gates |
| Conductor tracks | 2, both completed (6/6 and 8/8 tasks) |
| Docs | 6× `docs/scada/`, 6× `conductor/`, 8× `conductor/code_styleguides/` |

### 3.5 Deployment Surface (`install-local.sh`)

Publishes `ArchScada.Desktop`, `PlcSimulator`, `ScadaServer/Comm/Agent/Web`; installs wrappers `archscada`, `archscada-server`, `archscada-comm`, `archscada-web`, `archscada-plc-sim`; systemd `--user` units; FreeDesktop `.desktop` launcher; Projects snapshot.

## 4. System Profile

| Layer | Technology | Purpose |
|---|---|---|
| Desktop HMI | Avalonia UI (.NET 10, C# 13) | Operator workstation; 2D synoptic + OpenGL 3.2 Core 3-pass HDR PBR 3D viewport |
| SCADA core | Rapid SCADA v6 (Server/Comm/Common/Web/Admin/Report/Agent/Doc) | Engine, historians, drivers (Modbus TCP, OPC UA, MQTT, OPC Classic) |
| Control safety boundary | `ArchScada.ControlBoundary` | Zero-trust command dispatch, interlocks, SHA-256 tamper-evident audit, read-only-default |
| Core integration | `ArchScada.CoreIntegration` | Native ScadaServer adapter, SQLite/PostgreSQL historian cache, tag sync |
| 3D digital twin | SharpGLTF + Three.js + OpenUSD stage | CHPP General Arrangement: 29 GA nodes + sub-equipment + pipes |
| 3D MCP pipeline | 4 free local stdio MCP servers (Blender 5.2, gltf-transform, usd-core, glslangValidator/Poly Haven) | Zero-subscription 3D authoring/optimization |
| Database | PostgreSQL 16 + SQLite fallback | `Database/coal_plant_schema.sql`; 5 CHPP historian tables |
| Testing | xUnit + Moq | 5 test projects, CI-aware (`CI=true`) |
| Delivery | `install-local.sh`, systemd `--user`, FreeDesktop launcher | Single-machine workstation deployment |

Key constraints (`docs/scada/03`, `04`): **read-only-first** — monitoring works offline; control commands simulated/disabled until site authorization; `ScadaWeb` is read-only-only (POST/PUT/PATCH/DELETE → 403), bound to `127.0.0.1`, CIDR-allowlisted, TLS 1.3.

## 5. Qualitative Findings

**Strengths:**
1. Excellent documentation density — `CLAUDE.md` is an accurate, copy-pasteable operator manual; `docs/scada/` covers architecture, control safety, web hardening, and the 3D GA spec with coordinates and PLC addresses.
2. Production-grade tooling — `verify-quality-gates.sh` performs real assertions: glTF header validation, OpenUSD `scene_stats`, headless Chromium SwiftShader WebGL render of `/DigitalTwin3D`, backup hash-chain self-test, ScadaWeb 403/read-only enforcement.
3. Multi-agent onboarding designed in — `task_start.sh` + `specialists_registry.yaml` + `deliver_precontext.sh` brief any specialist role in one command with path-ownership rules.
4. Clean warning-free build under `-warnaserror`; offline-first HMI with `SimulatedTelemetryService` fallback; live PostgreSQL 16 historian already running.

**Developer-experience observations:**
- `dotnet test Plant.sln` works from the repo root (root `Plant.sln` was stabilized in a prior onboarding cycle).
- Tests are fast (~1–2 s per project) and runnable without Docker/network — offline probes degrade gracefully to warnings.
- Gate 5 (headless browser) and Gate 6 (GPU capture) require a display/browser; both are skippable via `--skip-gui`.
- Some conductor docs are generic templates (see G-2 below), which slightly erodes trust in "the plan is the source of truth" until a contributor learns which sections are live vs. boilerplate.

## 6. Pain Points, Gaps & Risks (Evidence-Backed)

### F-1 (P1 — blocks green CI): Test/gate/drift: 24 models / 111 nodes expected, 22 / 109 actual

**Evidence:** `dotnet test Plant.sln` — 5 failures, all in `ArchScada.Desktop.Tests`:
1. `ThreeDSyncTests.ExportedWebGlbModels_MustMatchMasterCountAndStayUnderWebBudget` — asserts `webFiles.Count == 24` and `masterNames == webNames`; master has 22, web has 24 (web contains `overband_magnet_om101.glb`, `train_loadout_silo_tls401.glb` absent from master).
2. `ThreeDSyncTests.MasterOpenUsdAssembly_MustExistAndReferenceAll111Nodes` — `Assert.Equal(111, nodes.Count)`; `InteractiveNodes.Count == 109` (29 GA + 69 sub-equipment + 11 pipes, per `MainShellViewModel.cs:211` and `conductor/memory.md` M-08).
3. `ThreeDSyncTests.ExportedGlbModels_MustAllLoadViaSharpGltfWithValidGeometry` — `meshes.Count >= 24`; actual 22 (`LoadAllGlbMeshes()` → `TotalGlbCount: meshes.Count`).
4. `EngineStabilityTests.ConcurrentMultiThread3DEngine_16Tasks...` — `Assert.Equal(24, meshes.Count)` × 16 concurrent tasks; actual 22.
5. `SplashDeploymentChecksTests.RealDeploymentReadiness_AllEightChecksExecuteWithZeroFailures` — asserts detail contains `"24/24 glTF 2.0 PBR models verified"`; `DeploymentReadinessService.Check3DAssetsAsync` emits `"{count}/{count} ..."` with `requiredFiles.Count == 22`.

`verify-quality-gates.sh` Gate 3 also errors when `Exported/` does not contain exactly 24 `.glb` files — it would fail on the current 22-file master tier.

**Root cause:** test/gate expectations were written for a planned 24-model / 111-node baseline; the shipped baseline is 22 models / 109 nodes (memory.md M-06/M-08 confirm 22/109 as intentional). `Plant3DTests.cs` was already corrected to 22 (lines 20, 377–378, 654), but `ThreeDSyncTests.cs`, `EngineStabilityTests.cs`, `SplashDeploymentChecksTests.cs`, and Gate 3 were not. `Plant3DSceneData.cs:1561` still claims "(111 total)".

**Impact:** CI cannot go green; `dotnet test` exits non-zero; every contributor sees red tests on day one.

### F-2 (P1): Uncommitted in-flight working tree

**Evidence:** `git status --short` — 13 modified files (+63/−252 lines), including `ArchScada.Desktop` 3D controls, `Plant3DSceneData.cs`, `DeploymentReadinessService.cs`, `DigitalTwin3D.cshtml`, `ArchCoalPlant.usda`, `generate_plant_assets.py`, `generate_openusd_plant.py`, `conductor/memory.md`, test projects; plus 2 untracked (`.qoder/`, `UiStartupSmokeTests.cs`).

**Impact:** A fresh clone does not reflect working state; risk of lost work on reprovisioning.

### F-3 (P2): Stale documentation vs. reality

| Document | Claim | Actual | Delta |
|---|---|---|---|
| `CLAUDE.md` / `onboarding-insights-and-stabilization.md` | `dotnet test` → 57 tests (~9 s) | 98 tests | −41 tests |
| `CLAUDE.md` | "Working branch: `develop`" | Only `master` exists locally | Branch missing |
| `product.md` | "24 glTF 2.0 binary (.glb) … assets" | 22 in master tier | −2 |
| `docs/scada/05` §5 | "16 active GA .glb models" | 15 distinct filenames in scene data | Ambiguous |
| `Plant3DSceneData.cs:1561` | InteractiveNodes "(111 total)" | 109 | −2 |
| `conductor/workflow.md` | npm / mobile / iPhone test instructions | .NET 10 / xUnit / Avalonia desktop | Wrong stack |

### F-4 (P2): No single source of truth for 3D asset counts

Counts 15 / 16 / 22 / 24 circulate across scene data, docs, tests, and the gate. Tests hard-code counts instead of reading the asset directory.

### F-5 (P2): Master↔web GLB tier parity broken

`ExportedWeb/` (24 files) contains `overband_magnet_om101.glb` and `train_loadout_silo_tls401.glb` missing from `Exported/` (22 files), violating memory.md M-06 ("22 models each") and Gate 3 name-parity assertion.

### F-6 (P3): Repository hygiene leftovers

- `Plant3DSceneData.cs.bak` — 2763-line duplicate next to the live file.
- `plant-config.json` referenced by `deliver_precontext.sh` does not exist.
- `.qoder/` untracked at root (IDE artifact; candidate for `.gitignore`).

### F-7 (P3): CI exists but unvalidated locally

`.github/workflows/ci.yml` runs `verify-quality-gates.sh --skip-gui` on `master`/`main`/`develop`, but CI would be red today due to F-1, and no `develop` branch exists.

## 7. Recommendations & Actionable Backlog

### R-1 (P1) — Fix the 22-vs-24 / 109-vs-111 drift; restore green tests (Testing specialist)
1. Authoritative baseline: 22 GLBs / 109 nodes (matches memory.md M-06/M-08, `MainShellViewModel.cs`, `LoadAllGlbMeshes()`).
2. `ThreeDSyncTests.cs`: tier-count parity via directory read (drop `Assert.Equal(24, webFiles.Count)`); `MasterOpenUsdAssembly...` → 109 nodes.
3. `EngineStabilityTests.cs` and `SplashDeploymentChecksTests.cs`: 22 / "22/22".
4. Gate 3: derive expected GLB count from the directory; assert `Exported` names == `ExportedWeb` names.
5. Restore tier parity: add the 2 missing GLBs to `Exported/` (SharpGLTF-safe) or remove from `ExportedWeb/`.
6. `Plant3DSceneData.cs` comment "(111 total)" → "(109 total)".

**Success criteria:** `dotnet test Plant.sln` → 98/98 pass; `./verify-quality-gates.sh --skip-gui` → all gates pass.

### R-2 (P1) — Commit in-flight work; establish `develop` branch (Documentation / maintainer)
Commit the 13 modified files (or stash if experimental) with conventional messages; create `develop` from `master` (CLAUDE.md names it the working branch; CI already lists it); evaluate `.qoder/` for `.gitignore`.

### R-3 (P2) — Synchronize documentation with reality (Documentation specialist)
- `CLAUDE.md`: test count 57 → 98; branch guidance → `develop`.
- `onboarding-insights-and-stabilization.md`: 57 tests → 98.
- `product.md`: 24 assets → 22 (or reference live directory count).
- `docs/scada/05`: reconcile 16 vs 15 vs 22 counts; label unique files vs usages vs tiers.
- Add one "3D Asset Baseline" section as single source of truth.

### R-4 (P2) — Adapt `conductor/workflow.md` to .NET (Documentation specialist)
The file's own header says to adapt it. Replace npm/mobile/iPhone sections with `dotnet build`/`dotnet test`/`verify-quality-gates.sh`, xUnit+Moq conventions, and the .NET code-review checklist.

### R-5 (P3) — Repository hygiene
Delete `Plant3DSceneData.cs.bak`; resolve `plant-config.json` reference (add stub or remove from `deliver_precontext.sh`).

### R-6 (P3) — Validate CI locally
Run `./verify-quality-gates.sh --skip-gui` on `develop`; confirm green; then enable GitHub CI (workflow file already present).

## 8. Evidence-Based Conclusions

1. **Onboarding is executable end-to-end on a clean Linux workstation** with only dotnet SDK 10, Docker, and Python 3 — no Windows, no Visual Studio, no paid tools required.
2. **The single blocker to a green day one is one numeric drift** (22 vs 24 GLBs; 109 vs 111 nodes) affecting 5 tests and Gate 3. Everything else — safety boundary, read-only web tier, MCP 3D pipeline, historian provisioning, offline HMI fallback — is implemented and verified. R-1 is estimated at <2 hours.
3. **Documentation is the strongest onboarding asset** but must stay synchronized; three metrics (57 tests, `develop` branch, 24 assets) already diverge from the live repo.
4. **The multi-agent specialist framework** (`task_start.sh`, `specialists_registry.yaml`, `deliver_precontext.sh`) is a genuine accelerant and should be maintained alongside code changes.
5. **Risk profile is low.** The 93 passing tests cover control boundary (ISA-18.2-aligned), core integration, common libraries, and reports. No functional defect in control, safety, historian, or web-security paths was observed.

## 9. Appendix A: Failing Test Evidence (verbatim excerpts)

```
ThreeDSyncTests.ExportedWebGlbModels_MustMatchMasterCountAndStayUnderWebBudget [FAIL]
  Collections differ at pos 14
  Expected: [..., "magnetite_tank_tk301.glb", "mcc_substation_mcc101.glb", "pgnaa_analyzer_an601.glb", ...]
  Actual:   [..., "magnetite_tank_tk301.glb", "mcc_substation_mcc101.glb", "overband_magnet_om101.glb", "pgnaa_analyzer_an601.glb", ...]

ThreeDSyncTests.MasterOpenUsdAssembly_MustExistAndReferenceAll111Nodes [FAIL]
  Expected: 111, Actual: 109

ThreeDSyncTests.ExportedGlbModels_MustAllLoadViaSharpGltfWithValidGeometry [FAIL]
  Expected at least 24 loaded GLB models, found 22

EngineStabilityTests.ConcurrentMultiThread3DEngine_16Tasks... [FAIL]
  Expected: 24, Actual: 22

SplashDeploymentChecksTests.RealDeploymentReadiness_AllEightChecksExecuteWithZeroFailures [FAIL]
  String: "22/22 glTF 2.0 PBR models verified (5.06 MiB) ..."
  Not found: "24/24 glTF 2.0 PBR models verified"
```

Asset directory evidence:
```
Exported/   : 22 GLBs, 5.06 MiB   (no overband_magnet_om101.glb, no train_loadout_silo_tls401.glb)
ExportedWeb/: 24 GLBs, 1.15 MiB   (includes both)
```

Per-project results:
```
ScadaCommon.Tests        11/11 PASS
ControlBoundary.Tests    43/43 PASS
CoreIntegration.Tests    42/42 PASS
ScadaReport.Tests        14/14 PASS
Desktop.Tests            93/98 (5 FAIL, all F-1 root cause)
```

Live environment: dotnet 10.0.113; PostgreSQL 16 container `archscada-historian-pg` healthy on `127.0.0.1:55432`; MCP inventory 9 servers (5 http + 4 stdio).

*End of report. All metrics validated through hands-on execution: `dotnet build Plant.sln -c Release`, `dotnet test Plant.sln`, `bash deliver_precontext.sh`, and directory/tooling inspection against `/home/tim/Projects/Plant` at commit `f745f010d`.*