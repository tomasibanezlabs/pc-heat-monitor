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
- The PawnIO driver download (installer checkbox and the app's **Install driver** button): the pinned
  URL, the SHA-256 check and how the checked file is run.

Bugs in LibreHardwareMonitor or PawnIO themselves belong to those projects, but tell us too if PC Heat
Monitor is affected.

## Design notes

The service is read-only, has no network code, answers only one pipe that only the installing user and
SYSTEM can open (network logons denied), validates every message, and never runs anything it receives.
The app verifies the pipe belongs to the installed service before trusting it.

**Network use for the PawnIO driver (since 0.2.0).** CPU temperature needs the PawnIO driver, which we may
not redistribute. So the installer (a checkbox, ticked by default) and the app's **Install driver** button
download it, and nothing else, at that moment:

- Only from one pinned URL: the official release asset on `github.com/namazso/PawnIO.Setup` (version and
  URL in `Directory.Build.props`).
- The file's SHA-256 must equal the pinned value, or it is deleted unrun. It is written to a fresh folder
  that only SYSTEM and Administrators can write to, and checked again while held open read-only, so it
  can't be swapped before it runs (`-install -silent`).
- It runs elevated only after the installer's or Windows' own administrator prompt. Nothing is sent: it's a
  plain HTTPS GET with no identifiers.
- It is skipped when PawnIO is already installed. Any failure (no internet, hash mismatch, installer error)
  is reported and never breaks our install.
- The **sensor service still has no network code**; the download is done by the app's elevated helper
  (`PcHeatMonitor.exe --install-pawnio`), which exits when done.

**Website links (since 0.2.0-beta.3).** "Help & FAQ", "Website", "Learn more" and the driver's "More on the
website" open the project site in your default browser; the app itself makes no request. The URLs come only
from a hard-coded list (`WebLinks`, built on `WebsiteUrl` in `Directory.Build.props`): never from settings,
files or the service's pipe. A test fails if any other site address appears in the app's code.

**Internet monitor (since 0.2.0-beta.7).** The Internet card says whether the connection works well. It lives
entirely in the tray app (normal user rights); the **sensor service still has no network code**, and a test fails
if any elevated assembly references `System.Net.Ping` or `System.Net.NetworkInformation`.

- **By default nothing leaves your home network.** The app reads what Windows already knows: the active adapter's
  byte counters and link speed (`System.Net.NetworkInformation`), Windows' own connectivity verdict
  (`NetworkInformation.GetInternetConnectionProfile`), and the Wi-Fi signal (Native Wi-Fi `WlanQueryInterface`; when
  Windows 11 hides it without location permission, Windows' signal bars instead). The app never asks for location
  and never reads the access point's MAC address.
- It sends one ICMP echo (ping) every 2 s to the **default gateway** (your router), which never leaves the local
  network.
- **"Also check the internet itself" is off by default.** When turned on, it sends one ping every 15 s to one
  address (default `1.1.1.1`, changeable). The address must be a plain IP or host name (letters, digits, `.`, `-`,
  `:`); anything else falls back to the default. A ping carries no data about you, but like any packet it shows
  your public IP address to that host.
- **No speed test runs in the app.** "Run a speed test" opens `speed.cloudflare.com` in your browser (address in
  `Directory.Build.props`, like the other links).
- **Network names are private.** The Wi-Fi name is shown on the card only: never logged, exported in reports or
  stored in the history (`%LOCALAPPDATA%\PcHeatMonitor
etwork.db`: per-minute rates, latency, loss, signal and
  drop times, with the same retention as the heat history).

**Program names (since 0.2.0-beta.4).** "What's using your PC" shows which programs use the most CPU, GPU and
memory. The service reads the process list (names, parents, CPU time, private memory; command lines only to
recognise tools like Claude Code, never stored) and sends program names over the same read-only pipe. Names stay
on this PC: they are not written to logs, the exported report or recordings. The app never ends or changes a
process; the only action offered is a link that opens Windows Task Manager.

**Development pipe.** A console development run started with `--dev-pipe` listens on a second, fixed pipe name
(`PcHeatMonitor.Sensors.v1.dev`) with the same ACL and the same read-only handler, so synthetic screenshots can be
taken while the installed service runs. The Windows service never opens it, and an installed app never connects
to it.
 Releases are built by a
public workflow and list SHA-256 checksums: see [docs/VERIFY.md](docs/VERIFY.md).
