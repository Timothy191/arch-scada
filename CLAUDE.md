# CLAUDE.md

This file provides guidance to Claude Code and AI agents when working with code in this repository.

## Build

Build the core Arch SCADA solution and tests directly:

```bash
dotnet build Plant.sln -c Release
```

Or build all Rapid SCADA + Arch SCADA solutions in dependency order using the provided build script:

```bash
./build-all.sh Release
```

Individual solutions can be built per module:
```bash
dotnet build ScadaCommon/ScadaCommon.sln -c Release
dotnet build ScadaAgent/ScadaAgent/ScadaAgent.sln -c Release
dotnet build ScadaComm/ScadaComm/ScadaComm.sln -c Release
dotnet build ScadaServer/ScadaServer/ScadaServer.sln -c Release
dotnet build ScadaWeb/ScadaWeb/ScadaWeb.sln -c Release -p:AllowMissingPrunePackageData=true
dotnet build ScadaAdmin/ScadaAdmin/ScadaAdmin.sln -c Release
dotnet build ScadaReport/ScadaReport.sln -c Release
dotnet build ArchScada/ArchScada.sln -c Release
```

## Test

Run all unit and integration tests from the root directory:

```bash
dotnet test
```

Or target individual test projects:

```bash
dotnet test tests/ArchScada.ControlBoundary.Tests/ArchScada.ControlBoundary.Tests.csproj
dotnet test tests/ArchScada.CoreIntegration.Tests/ArchScada.CoreIntegration.Tests.csproj
dotnet test tests/ArchScada.Desktop.Tests/ArchScada.Desktop.Tests.csproj
dotnet test tests/ArchScada.Integration.Tests/ArchScada.Integration.Tests.csproj
dotnet test tests/ScadaCommon.Tests/ScadaCommon.Tests.csproj
```

Test conventions:
- Framework: **xUnit** + **Moq**
- Naming: `<Component>.Tests`
- Location: `tests/<Component>.Tests/`

## Quality Gates

Run the full 6-gate build, test, 3D GLB topology, backup audit, `ScadaWeb` read-only HTTP security, and Desktop 3D GPU performance verification suite:

```bash
./verify-quality-gates.sh
```

Useful flags:
- `./verify-quality-gates.sh --skip-gui` — headless CI mode (skips Gate 6 Desktop OpenGL capture).
- `./verify-quality-gates.sh --clean` — wipes `bin/` and `obj/` across the repository before running Gate 1.

Behavioral contracts established during the `fix/remediate-onboarding-gaps` remediation:

- **Control read-back**: `RealControlAdapter` reports `ControlExecutionStatus.Unconfirmed` when a device
  writer is configured without read-back verification. `Success` is only reachable from the
  `ITeleCommandDispatcher` path, which verifies the device actually moved.
- **Cause & Effect matrix**: the deployment readiness gate loads and validates the matrix from disk; it no
  longer certifies the in-memory factory defaults. A file that parses but rejects any rule fails the gate
  (a silently missing interlock is worse than a visible load failure). Resolution order is explicit config →
  `ARCHSCADA_CE_MATRIX_PATH` → repo `ArchScada/Config` → current directory → the user-writable AppData copy
  last, so a stale local copy cannot shadow the tracked matrix.
- **Audit chain**: verified unconditionally by the readiness gate, including against the `*.head` anchor, so
  a deleted audit log fails instead of passing as "no findings". The anchor detects tail truncation and
  deletion; it does not make the chain tamper-evident against a full-file rewrite.
- **Backup producer**: `deploy/scripts/create-backup.sh` resolves the historian port from the running
  container when neither `PGPORT` nor `ARCHSCADA_PGPORT` is set, and exits non-zero when a running historian
  produces no dump. A clean exit means data is in the archive. It also archives the audit chain anchor
  (`*.jsonl.head`); `verify-backup.sh` requires every `.sha256` sidecar and re-derives entry hashes through
  `ArchScada.Desktop --verify-audit` when a supporting build exists (`ARCHSCADA_AUDIT_VERIFIER` overrides,
  `--no-audit-verifier` opts out).
- **MCP configuration**: `.mcp.json` is gitignored; `deploy/scripts/swarm_orchestrator.py` falls back to the
  committed `.mcp.example.json` (env placeholders only). That example file, not `.mcp.json`, is the Security
  department's owned path in `specialists_registry.yaml`.

## Architecture

This is **Arch SCADA** — a fork and specialized adaptation of Rapid SCADA v6 customized for industrial coal handling & preparation plant (CHPP) monitoring and automation.

### Key Components

- **ArchScada.Desktop** — Cross-platform operator workstation HMI built on **Avalonia UI** (.NET 10). Features 2D/3D plant visualization, ISA-18.2 alarm management, coupled process simulation, trend charts, and role-based access control (RBAC).
- **ArchScada.ControlBoundary** — Safety boundary engine governing write commands, interlocks, read-back verification, and SHA-256 audit logging.
- **ArchScada.CoreIntegration** — SCADA integration layer providing IPC/TCP adapters (`NativeScadaServerAdapter`, `ScadaServerClient`), local SQLite/PostgreSQL historian cache, and real-time tag synchronization.
- **ArchScada.Unity** — 3D digital twin assets and PhysX simulation for coal preparation plant machinery.
- **ScadaCommon** — Core Rapid SCADA foundation libraries (data models, protocols, crypto, logging).
- **ScadaServer** — Backend processing engine, historical archives, and tag calculations.
- **ScadaComm** — Communication server managing industrial field drivers (Modbus TCP, OPC UA, MQTT).
- **ScadaWeb** — Optional ASP.NET Core web interface hardened for read-only remote access.
- **ScadaAdmin** — Project management and configuration database editor.

### Key Industrial Standards & Constraints
- **Safety First**: Read-only monitoring by default. Control actions require explicit operator privileges and validation through `ControlBoundaryEngine`.
- **ISA-18.2**: Alarm lifecycle management (Unacknowledged, Acknowledged, Suppressed, Shelved).
- **Offline-First**: Desktop client operates autonomously with local historian and cached configuration.
- **Industrial Styling**: Avalonia desktop HMI designed for industrial control rooms with dark/industrial styling.

## Running the Application

To launch the Arch SCADA Desktop HMI:

```bash
dotnet run --project ArchScada/ArchScada.Desktop/ArchScada.Desktop.csproj
```

To run in simulated telemetry mode:
The desktop application automatically initializes `SimulatedTelemetryService` and `CoupledPlantProcessModel` if live SCADA server connectivity is offline.

## Install

Publish and install the Release suite (`ArchScada.Desktop`, `ArchScada.PlcSimulator` if present, `ScadaServer`, `ScadaComm`, `ScadaAgent`, `ScadaWeb`, `Projects/ArchCoalPlant` snapshot, `deploy/scripts/`, `~/.local/bin/archscada*` wrappers including `archscada-plc-sim`, FreeDesktop `.desktop` launcher, and `systemd --user` units) onto the local workstation:

```bash
./deploy/scripts/install-local.sh
```

Custom target directories can be specified with `--prefix <dir>` (default `~/.local/share/archscada`) and `--bin-dir <dir>` (default `~/.local/bin`).

### Local PostgreSQL 16 Historian & User-Space Services

- **Provision PostgreSQL 16 Historian**: Starts `archscada-historian-pg` (`deploy/docker-compose.historian.yml`, bound to `127.0.0.1:${ARCHSCADA_PGPORT:-5432}` or `55432` if `5432` is occupied), applies `Database/coal_plant_schema.sql` and Rapid SCADA storage DDL idempotently, seeds baseline `plant_areas`, and runs an end-to-end backup verification:
  ```bash
  ./deploy/scripts/provision-postgres.sh
  ```
- **User-Space `systemd --user` Suite**: Installs `archscada-plc-sim.service`, `archscada-web.service`, `archscada-desktop.service`, `archscada-backup.service`, and `archscada-backup.timer` into `~/.config/systemd/user/` and enables the daily backup timer:
  ```bash
  ./deploy/scripts/setup-systemd-user.sh
  systemctl --user start archscada-plc-sim archscada-web
  ```
- **PLC Simulator CLI**: Installed at `~/.local/bin/archscada-plc-sim` (supports `--self-test` for automated verification).

## Git Workflow
- Working branch: `master`
- Follow conventional commits: `feat(...)`, `fix(...)`, `docs(...)`, `chore(...)`
- Install the shared hooks once with `lefthook install`; install `gitleaks` to enable the staged-secret pre-commit check
- Never commit credentials, secrets, or `.env*` files
- `.gitleaks.toml` allowlists **exact secret values** of upstream Rapid SCADA literals, never whole paths or
  file types. A rule's `paths` and `regexes` are ANDed, and the global allowlist matches the secret itself, not
  the line — adding a path exemption there would blind the scan to a real credential committed in that file.
- Record user-visible changes in `CHANGELOG.md` under `[Unreleased]`. Git tags continue the upstream Rapid SCADA
  series (latest tag `v6.1.1`); Arch SCADA releases have not been tagged yet.
