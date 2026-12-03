# Security policy

PC Heat Monitor installs a service that runs as LocalSystem and works with a kernel driver installed
separately (PawnIO), so security reports are taken seriously.

## Reporting a vulnerability

Please report it **privately** through GitHub:
[Security → Report a vulnerability](https://github.com/tomasibanezlabs/pc-heat-monitor/security/advisories/new).
Don't open a public issue. Include the version (About screen), Windows version, and steps to reproduce.

You'll get an answer within 7 days. Once a fix is released, the advisory is published with credit to you,
unless you'd rather stay anonymous.

## Supported versions

Only the latest release gets security fixes.

## What's in scope

- The sensor service and its named pipe (`PcHeatMonitor.Sensors.v1`): who can connect, what it accepts,
  anything that lets another user or a web page read or influence it.
- The installer and uninstaller: permissions on `%ProgramData%\PcHeatMonitor` and the service setup.
- The app: the update check, the report export, anything that runs or opens files.

Bugs in LibreHardwareMonitor or PawnIO themselves belong to those projects, but tell us too if PC Heat
Monitor is affected.

## Design notes

The service is read-only, has no network code, answers only one pipe that only the installing user and
SYSTEM can open (network logons denied), validates every message, and never runs anything it receives.
The app verifies the pipe belongs to the installed service before trusting it. Releases are built by a
public workflow and list SHA-256 checksums: see [docs/VERIFY.md](docs/VERIFY.md).
