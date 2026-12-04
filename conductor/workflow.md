# Project Workflow (Arch SCADA — .NET 10 / Avalonia / Rapid SCADA v6)

## Guiding Principles

1. **The Plan is the Source of Truth:** All track work is tracked in `conductor/tracks/<track>/plan.md` and `conductor/tracks.md`.
2. **The Tech Stack is Deliberate:** Changes to the tech stack must be documented in `conductor/tech-stack.md` *before* implementation.
3. **Test-Driven Development (xUnit + Moq):** Write unit/integration tests before or alongside implementation; keep all 6 test projects passing.
4. **Zero-Warning Builds:** All solutions must compile cleanly under `dotnet build Plant.sln -c Release -warnaserror`.
5. **Safety-First Industrial Control:** Read-only monitoring by default; all control actions must pass `ControlBoundaryEngine` interlocks, read-back verification, and SHA-256 audit logging.
6. **Non-Interactive & CI-Aware:** Prefer non-interactive commands (`CI=true`, `./verify-quality-gates.sh --skip-gui`).

## Task Workflow

### Standard Task Workflow

1. **Select Task:** Choose the next available task from `plan.md` in sequential order.
2. **Mark In Progress:** Edit `plan.md` and change the task from `[ ]` to `[~]`.
3. **Write Failing Tests (Red Phase):**
   - Add or update xUnit tests in `tests/<Component>.Tests/` using `xUnit` + `Moq`.
   - Run `dotnet test tests/<Component>.Tests/<Component>.Tests.csproj -c Release` and confirm the new test fails as expected.
4. **Implement to Pass Tests (Green Phase):**
   - Implement the minimal C# / Razor / script changes within your owned paths (`specialists_registry.yaml`).
   - Re-run `dotnet test Plant.sln -c Release` and confirm all tests pass.
5. **Refactor:**
   - Clean up duplication, extract constants, and verify `dotnet build Plant.sln -c Release -warnaserror` has 0 warnings and 0 errors.
6. **Verify Quality Gates:**
   - Run `./verify-quality-gates.sh --skip-gui` (and `python3 deploy/scripts/swarm_orchestrator.py --self-test` if specialist/conductor/MCP files changed).
7. **Document Deviations:**
   - If implementation differs from `conductor/tech-stack.md`, update `tech-stack.md` and record a dated entry in `conductor/memory.md`.
8. **Commit Code Changes:**
   - Stage and commit with Conventional Commits (`feat(...)`, `fix(...)`, `docs(...)`, `chore(...)`).
   - Optionally attach a detailed summary with `git notes add -m "<summary>" <commit_hash>`.
9. **Update Plan:**
   - Update `plan.md` from `[~]` to `[x]` (with commit SHA) and commit the plan update.

### Task Correction & Plan Amendment Workflows

1. **In-Flight Refinements:** Fix minor gaps directly in the active stream before committing.
2. **Code Review Corrections (`conductor-review`):** Append a `Review Fixes` phase to `plan.md` for tracked remediation.
3. **Logical State Reversions (`conductor-revert`):** Roll back associated commits and reset `plan.md` tasks back to `[ ]`.

### Phase Completion Verification and Checkpointing Protocol

1. **Announce Protocol Start:** Inform the user/coordinator that the phase is complete and verification has begun.
2. **Verify Coverage & Parity:** Check `git diff --name-only <previous_checkpoint_sha> HEAD` and confirm every modified code component has corresponding xUnit coverage.
3. **Execute Automated Verification:**
   - Run `dotnet build Plant.sln -c Release -warnaserror`
   - Run `dotnet test Plant.sln -c Release`
   - Run `./verify-quality-gates.sh --skip-gui`
   - If any gate fails, debug and fix (at most two attempts before escalating).
4. **Attach Verification Report & Update `plan.md`:** Record `[checkpoint: <sha>]` in `plan.md` and commit.

### Quality Gates (`verify-quality-gates.sh`)

Before marking any task or phase complete, verify all 6 gates:

- [ ] **Gate 1 — Full 18-Solution Release Build & Strict Zero-Warning:** `dotnet build Plant.sln -c Release -warnaserror` and `./build-all.sh Release`
- [ ] **Gate 2 — Complete Unit, Integration & Stability Test Suite:** `dotnet test Plant.sln -c Release` (230+ tests passing)
- [ ] **Gate 3 — 3D GLB Binary Header, Topology & OpenUSD Stage:** `Exported/` and `ExportedWeb/` each match `ArchScada/Assets/3D/assets.manifest.json` (22 GLBs), `ArchCoalPlant.usda` (108 interactive nodes), and `deploy/scripts/shader_polyhaven_mcp.py --self-test`
- [ ] **Gate 4 — Backup, Tamper-Evident Audit & Swarm Self-Test:** `verify-backup.sh` self-test and `python3 deploy/scripts/swarm_orchestrator.py --self-test` (16/16 validation, 12/12 self-test groups)
- [ ] **Gate 5 — `ScadaWeb` Read-Only Security & `/DigitalTwin3D` HTTP:** `403` on write methods, `/models3d/*.glb` HTTP 200, and headless Chromium WebGL render check
- [ ] **Gate 6 — Desktop 3D Engine GPU & Performance Budget:** `< 100` draw calls and `< 500 µs` flow/pose budget (skipped in headless CI via `--skip-gui`)

## Development Commands

### Setup

```bash
dotnet restore Plant.sln
lefthook install
./deploy/scripts/provision-postgres.sh   # optional: local PostgreSQL 16 historian
```

### Daily Development

```bash
dotnet build Plant.sln -c Release
dotnet test Plant.sln -c Release
dotnet run --project ArchScada/ArchScada.Desktop/ArchScada.Desktop.csproj
bash task_start.sh <Specialist>          # brief a specialist role from specialists_registry.yaml
```

### Before Committing

```bash
./verify-quality-gates.sh --skip-gui
python3 deploy/scripts/swarm_orchestrator.py --self-test
```

## Testing Requirements

### Unit & Integration Testing (xUnit + Moq)

- Test projects under `tests/`:
  - `ArchScada.Desktop.Tests`
  - `ArchScada.ControlBoundary.Tests`
  - `ArchScada.CoreIntegration.Tests`
  - `ArchScada.Integration.Tests`
  - `ScadaCommon.Tests`
  - `ScadaReport.Tests`
- Every new module or bug fix must include xUnit tests covering both success and failure/interlock paths.
- Mock external PLC/SCADA/network dependencies with `Moq`.

### 3D Digital Twin & Web3D Verification

- Verify `Exported/` (SharpGLTF master tier) and `ExportedWeb/` (Meshopt web tier) match `ArchScada/Assets/3D/assets.manifest.json` (22 models).
- Verify `ArchScada/Assets/3D/ArchCoalPlant.usda` stays synchronized with `Plant3DSceneData.cs` (108 interactive nodes).
- Verify `ScadaWeb` `/DigitalTwin3D` loads offline-vendored Three.js assets without falling back to the 2D offline canvas.

## Code Review Process

### Self-Review Checklist

1. **Functionality & Safety:** Feature works as specified; `ControlBoundaryEngine` read-only defaults and interlocks are preserved.
2. **Code Quality:** Follows `conductor/code_styleguides/csharp.md` and `general.md`; zero compiler warnings under `-warnaserror`.
3. **Testing:** xUnit + Moq tests pass across `Plant.sln`.
4. **Security:** No hardcoded secrets or bearer tokens (`.mcp.json` uses env placeholders only; `gitleaks` clean).
5. **Performance:** 3D render loop stays `< 100` draw calls and `< 500 µs` per-frame physics/pose cost.

## Commit Guidelines

- **Working branch:** `master`
- **Format:** Conventional Commits (`<type>(<scope>): <description>`)
- **Types:** `feat`, `fix`, `docs`, `style`, `refactor`, `test`, `chore`
- **Hooks:** `lefthook` + `gitleaks` staged-secret check

## Definition of Done

A task is complete when:

1. All code is implemented to specification within the specialist's `owned_paths`.
2. `dotnet build Plant.sln -c Release -warnaserror` and `dotnet test Plant.sln -c Release` pass.
3. `./verify-quality-gates.sh --skip-gui` passes.
4. `conductor/memory.md` and `plan.md` are updated if architecture or track state changed.
5. Changes are committed with Conventional Commits.

## Emergency Procedures

### Critical Bug in Production

1. Create a hotfix branch from `master`.
2. Write a failing xUnit test reproducing the defect.
3. Implement the minimal fix, verify `./verify-quality-gates.sh --skip-gui`, and deploy.

### Data Loss / Historian Recovery

1. Stop write services (`systemctl --user stop archscada-plc-sim archscada-web`).
2. Verify and restore from the latest backup using `deploy/scripts/verify-backup.sh`.
3. Confirm historian integrity and document the incident in `conductor/memory.md`.

### Security Breach

1. Rotate all secrets/session tokens immediately.
2. Inspect `ControlBoundary` SHA-256 audit logs and `gitleaks` scan results.
3. Patch the vulnerability and update `SECURITY.md`.

## Deployment Workflow

1. Run `./verify-quality-gates.sh --skip-gui` on `master`.
2. Install local workstation binaries and wrappers: `./deploy/scripts/install-local.sh`.
3. Provision/verify PostgreSQL 16 historian: `./deploy/scripts/provision-postgres.sh`.
4. Install/start `systemd --user` services: `./deploy/scripts/setup-systemd-user.sh`.
5. Verify backup chain: `./deploy/scripts/create-backup.sh` and `./deploy/scripts/verify-backup.sh`.
