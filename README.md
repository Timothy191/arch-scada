# Arch SCADA

Arch SCADA is an offline-first industrial monitoring and 3D digital-twin platform for **coal handling and preparation plants (CHPP)**, built as a specialized fork of [Rapid SCADA v6](https://rapidscada.org/).

It combines a cross-platform **Avalonia UI / .NET 10** operator workstation, an enforced **control safety boundary**, an **ISA-18.2** alarm engine, and a coordinated **desktop + web 3D plant twin**.

> **Safety posture:** read-only monitoring by default. Live control is disabled until a site-approved cause-and-effect matrix, RBAC policy and audit trail are in place. Arch SCADA is **not** a replacement for certified safety PLCs, hardwired E-stops or safety interlocks.

## Components

| Project | Purpose |
|---|---|
| `ArchScada.Desktop` | Cross-platform operator HMI: 2D/3D plant views, trends, alarms, RBAC, offline simulation |
| `ArchScada.ControlBoundary` | Write-command validation, interlocks, read-back verification, SHA-256 audit chain |
| `ArchScada.CoreIntegration` | SCADA IPC/TCP adapters, SQLite/PostgreSQL historian cache, tag synchronisation |
| `ArchScada.PlcSimulator` | Modbus TCP PLC simulator for development and self-tests |
| `ArchScada.Unity` | 3D twin assets and PhysX simulation sources |
| `ScadaCommon`, `ScadaServer`, `ScadaComm`, `ScadaWeb`, `ScadaAdmin` | Rapid SCADA foundation, processing, drivers, optional web UI and configuration tooling |

The 22-model GLB baseline and 108 interactive nodes are defined once in
`ArchScada/Assets/3D/assets.manifest.json` and enforced by the quality gates.

## Requirements

- .NET SDK 10 (the repository also builds the .NET 8 Rapid SCADA solutions)
- Linux is the primary target; the Avalonia desktop also runs on Windows/macOS
- Optional: Docker + PostgreSQL 16 for the historian, Blender/OpenUSD for asset regeneration

## Build and test

```bash
dotnet build Plant.sln -c Release -warnaserror
dotnet test Plant.sln -c Release --no-build
```

Run the full quality suite (Release build, 281 tests, 3D GLB/OpenUSD validation, backup and audit self-tests, read-only web security, headless WebGL, desktop GPU budgets):

```bash
./verify-quality-gates.sh            # includes Gate 6 desktop capture
./verify-quality-gates.sh --skip-gui # headless CI mode
```

Build every Rapid SCADA + Arch SCADA solution in dependency order:

```bash
./build-all.sh Release
```

## Run

```bash
dotnet run --project ArchScada/ArchScada.Desktop/ArchScada.Desktop.csproj
```

If no live SCADA server is reachable, the desktop automatically starts its simulated
telemetry service and coupled plant process model.

Install the complete local suite (desktop, PLC simulator, server, comm, web, project
snapshot, backup units and `archscada*` wrappers):

```bash
./deploy/scripts/install-local.sh
./deploy/scripts/provision-postgres.sh      # optional PostgreSQL 16 historian
./deploy/scripts/setup-systemd-user.sh      # optional user-space services
```

## Documentation

- [Architecture](docs/scada/02-architecture.md)
- [Control safety boundary](docs/scada/03-control-safety-boundary.md)
- [ScadaWeb read-only hardening](docs/scada/04-scadaweb-readonly-hardening.md)
- [3D CHPP process simulation](docs/scada/05-3d-chpp-process-simulation.md)
- [Release readiness assessment](docs/scada/06-release-readiness.md)
- [Agent / contributor guide](CLAUDE.md)
- [Security policy](SECURITY.md)

## Contributing

- Working branch: `master`
- Conventional commits: `feat(...)`, `fix(...)`, `docs(...)`, `chore(...)`
- Install the shared hooks once: `lefthook install`
- Install [gitleaks](https://github.com/gitleaks/gitleaks#installing) to enable the staged-secret pre-commit check
- Run `./verify-quality-gates.sh --skip-gui` before pushing
- Never commit credentials, secrets or `.env*` files

## Upstream and license

Arch SCADA is a derivative work of [Rapid SCADA](https://github.com/RapidScada/scada-v6), which provides the SCADA core, server, communication drivers and web/admin tooling. See [LICENSE.txt](LICENSE.txt) (Apache License 2.0) for the licensing terms that apply to this repository.
