# Developing PC Heat Monitor

## From a clean Windows 10/11 x64 machine

1. Install **git**.
2. Install the **.NET 10 SDK** (the exact version is pinned in `global.json`; newer 10.0.x feature
   bands are accepted). Either the official installer from https://dotnet.microsoft.com/download, or,
   without admin rights, into your user profile:
   ```powershell
   Invoke-WebRequest https://dot.net/v1/dotnet-install.ps1 -OutFile dotnet-install.ps1
   .\dotnet-install.ps1 -Channel 10.0 -InstallDir "$env:USERPROFILE\.dotnet"
   ```
   (then use `"$env:USERPROFILE\.dotnet\dotnet.exe"` or put that folder first on `PATH`).
3. For real CPU temperatures: install the **PawnIO** driver from https://pawnio.eu (needs admin, once).
   Without it everything still builds and runs; CPU temperature/power just show as unavailable.

## Build, test, check

```powershell
dotnet build PcHeatMonitor.slnx -c Release
dotnet test --solution PcHeatMonitor.slnx -c Release      # xUnit v3 on Microsoft.Testing.Platform
powershell -ExecutionPolicy Bypass -File tools\check-strings.ps1   # no hard-coded UI text, ES/EN in sync
```

The build needs no downloads other than NuGet package restore.

## Run

| What | Command |
|---|---|
| App (first screen) | `dotnet run --project src\Monitor.App` (add `-- --lang es` for Spanish) |
| Service, synthetic data | `dotnet run --project src\Monitor.Service -- --synthetic ThrottlingGpu` |
| Service, replay a recording | `dotnet run --project src\Monitor.Service -- --replay path\to\file.jsonl` |
| Sensor spike (admin, UAC prompt) | `powershell -ExecutionPolicy Bypass -File tools\run-spike.ps1` |

Synthetic scenarios: `HealthyIdle`, `CpuBoundGame`, `ThrottlingGpu`, `HotIdle`, `HotNvme`, `AiJob`
(see `src/Monitor.Core/Providers/SyntheticProvider.cs`).

## Layout

```
src/Monitor.Core/      sensor model, ISensorProvider, synthetic + replay providers, recorder (no UI, no admin)
src/Monitor.Sensors/   LibreHardwareMonitor provider: the only code touching the driver (read-only)
src/Monitor.Service/   Windows Service (LocalSystem): sampling loop; named pipe server in task 02
src/Monitor.App/       WPF tray app + dashboard (never elevated), ES/EN dictionaries
tests/                 xUnit tests
tools/                 SensorSpike, run-spike.ps1, check-strings.ps1
installer/             Inno Setup script (task 05)
docs/                  this file; docs/internal/ is gitignored (raw sensor dumps)
```

## Rules that keep the project healthy

- **Name, version, repo URL** live only in `Directory.Build.props` (a test enforces it).
- **Package versions** are pinned in `Directory.Packages.props` (central package management).
- **Every UI string** goes in `src/Monitor.App/Localization/Strings.en.json` and `Strings.es.json`;
  use `{l:Tr Key}` in XAML and `Loc.T("Key")` in code.
- **Sensor names** from LibreHardwareMonitor are mapped to roles only in `src/Monitor.Sensors/RoleMapping.cs`.
- **Read-only hardware:** nothing in this repo writes to fans, clocks, voltages, BIOS or power settings.
- **Privacy:** recordings are anonymised by default (`SessionRecorder`); never commit real dumps.

## Installer and installed-app test

```powershell
powershell -ExecutionPolicy Bypass -File tools\build-installer.ps1    # → artifacts\installer\PC-Heat-Monitor-Setup.exe
powershell -ExecutionPolicy Bypass -File tools\test-installed.ps1     # one UAC prompt; installs, tests, uninstalls
```

The installer compiler (Inno Setup) comes from NuGet (`installer/InstallerTools.csproj`), so nothing needs to be
installed. Silent install: `PC-Heat-Monitor-Setup.exe /VERYSILENT /SUPPRESSMSGBOXES`. Silent uninstall:
`"C:\Program Files\PcHeatMonitor\unins000.exe" /VERYSILENT [/DELETEDATA]` (without `/DELETEDATA` history and
settings are kept).

## Running the pieces

```
service (LocalSystem, or your user in dev mode)  ──named pipe "PcHeatMonitor.Sensors.v1"──►  app (tray + dashboard, never elevated)
  sampling 1/s → limits → status → history (SQLite) + episodes                                 polls GetSnapshot 1/s
```

| What | Command |
|---|---|
| Service, development (console; your user may connect; data in `%LOCALAPPDATA%\PcHeatMonitor\dev-service`) | `dotnet src\Monitor.Service\bin\Release\net10.0-windows\PcHeatMonitor.Service.dll [--synthetic ThrottlingGpu \| --replay file.jsonl]` |
| Service as a real Windows Service (admin, UAC) | `powershell -ExecutionPolicy Bypass -File tools\install-service.ps1` (remove: `tools\uninstall-service.ps1 [-RemoveData]`) |
| App | `src\Monitor.App\bin\Release\net10.0-windows10.0.17763.0\PcHeatMonitor.exe [--tray] [--lang es]` (set `DOTNET_ROOT` if the SDK is in your profile) |
| Screenshots (rendered by the app itself, never a screen capture) | `powershell -ExecutionPolicy Bypass -File tools\screenshot.ps1 -OutDir docs\screenshots\<task> [-Suffix name]` |
| Own resource use | `powershell -ExecutionPolicy Bypass -File tools\measure.ps1 -Minutes 30` |

Without arguments the service reads real sensors. Real CPU temperatures need it to run as
administrator/LocalSystem **and** the PawnIO driver.

Data locations: service history `%ProgramData%\PcHeatMonitor\history.db` (dev: `%LOCALAPPDATA%\PcHeatMonitor\dev-service\`),
service config `%ProgramData%\PcHeatMonitor\service.json` (admin-only), app settings and logs `%LOCALAPPDATA%\PcHeatMonitor\`.

### service.json

```json
{ "allowedUserSids": ["S-1-5-21-…-1001"], "limitOverrides": { "CpuPackageTemp": 90 } }
```

Written by the installer. `allowedUserSids` are the only accounts (besides SYSTEM) allowed to open the pipe;
only real account SIDs (`S-1-5-21-…`) are accepted, never groups like Everyone or Users. `limitOverrides`
replaces *default* limits only (never limits the hardware reports). Values: °C, 20–150.

## Pipe protocol (v1)

The only way into the elevated service. Read-only by design: no request changes anything, executes anything,
or accepts a file path.

- **Name:** `\\.\pipe\PcHeatMonitor.Sensors.v1`, byte mode, up to 4 simultaneous clients.
- **ACL:** SYSTEM full control; the SIDs in `service.json` read/write (cannot create instances);
  `NETWORK` denied (no remote clients). Inheritance disabled.
- **Framing:** 4-byte little-endian length, then UTF-8 JSON. Request max **4 KB**, response max **16 MB**.
  A bad length or truncated frame closes the connection. Idle connections close after 30 s.
- **Request** (camelCase, unknown fields rejected, enums by name only):

  | Field | Type | Notes |
  |---|---|---|
  | `v` | int | must be `1` |
  | `id` | int ≥ 0 | echoed in the response |
  | `type` | string | `GetSnapshot`, `GetHistory`, `GetEvents`, `GetHardwareInfo` |
  | `component` | string | `GetHistory` only; ≤ 200 chars of `[A-Za-z0-9/_\-.]` (e.g. `/amdcpu/0`) |
  | `range` | string | `GetHistory` only: `Hour` (1 s points), `Day` (1 min min/avg/max), `Week` (10 min) |
  | `days` | int | `GetEvents` only, 1–30 (default 7) |

- **Response:** `{ "v": 1, "id": n, "ok": true|false, "error"?: "…", "snapshot"?: …, "history"?: […], "events"?: […], "hardware"?: … }`
  - `snapshot`: `{ snapshot: { timestamp, components: [{ id, name, kind, sensors: [{ id, name, kind, value, role, limit? }] }] },
    statuses: [{ componentId, name, kind, status, reason, temperature, temperatureSensor, temperatureRole, limit, load, clock, power, fan, headroom }],
    openEpisodes: [...], service: { version, provider, startedAt, elevated, warnings: [...] } }`
  - `history`: `[{ time, min, avg, max, load, worst }]`
  - `events`: `[{ componentId, componentName, kind, start, end, peakTemperature, peakStatus, throttledSeconds, criticalSeconds, open }]`
  - Errors: `malformed request`, `unsupported protocol version N`, `invalid component`, `invalid range`,
    `invalid days`, `unexpected field…`, `starting` (no sample yet), `internal error`.
- **Versioning:** a breaking change gets a new pipe name (`…v2`) and `v: 2`; the service may serve both during a transition.
