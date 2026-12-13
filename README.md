<p align="center"><img src="assets/brand/pc-heat-monitor-logo.svg" alt="PC Heat Monitor logo" width="96" height="96"></p>

# PC Heat Monitor

**Know how your PC is doing, why, and what to do about it.** A small, free Windows app for the tray: the
temperature of your CPU, graphics card and drives with alerts before something overheats, the programs using
your PC, how your internet is doing, and Kelvin, an assistant that answers your questions in plain words.
In English and Spanish.

![PC Heat Monitor in Simple view: every part fine except a warm graphics card, and the programs using the PC](docs/screenshots/public/dashboard-en.png)

**[Download for Windows (1.0.0)](https://github.com/tomasibanezlabs/pc-heat-monitor/releases/latest/download/PC-Heat-Monitor-Setup.exe)**
· [All releases](https://github.com/tomasibanezlabs/pc-heat-monitor/releases)
· [Website](https://pcheatmonitor.netlify.app/)
· [Verify your download](docs/VERIFY.md)
· [What's new](CHANGELOG.md)

## What it does

- **Simple or Detailed:** Simple shows a few friendly cards and one sentence about what matters; Detailed shows
  every sensor and number. Every part has a **Details** pop-up with its last hour's chart, clocks, fans and limits.
- **"What's using your PC":** the programs using the most processor, graphics and memory right now, grouped with
  everything they started.
- **Tray icon with the hottest part's temperature**, coloured by status: Fine, Warm, Hot, Throttling,
  Critical (always with a word too, never colour alone).
- **Alerts that don't nag:** only after the heat lasts, once per hot spell, with a cooldown and an hourly
  cap; non-critical alerts wait while you play fullscreen. Critical heat always gets through.
- **"Who heated it up":** the programs that used the CPU or GPU most while it was hot.
- **Tips with evidence:** each tip says what was measured (for how long, how hot, against which limit)
  and what to do, from "nothing to fix" to "clean the dust filters". Mark tips useful or wrong.
- **What limits your game:** GPU-bound (normal), CPU-bound, or held back by heat.
- **History:** 1 hour, 24 hours and 7 days per part, with its limit drawn on the chart.
- **Internet card:** Good, Fair, Poor or Offline in plain words, Wi-Fi signal, what you're using now, and one
  sentence when something's wrong ("Weak Wi-Fi signal (32 %): move closer to the router or use a cable"). One
  notification when the connection drops for real, and one when it's back. "Run a speed test" opens a website.
- **Ask Kelvin ("Ask about your PC"):** a chat (the mascot button bottom right, or the tray menu) that answers
  "why is my PC hot?", "what's using it?", "is my Wi-Fi OK?", "why did my PC crash?" or "should I upgrade?" from
  this PC's own numbers, and follow-ups like "why?" or "and the CPU?". Crash questions read Windows' own log for
  the last 7 days. Offline, in English and Spanish. Select and copy any message. Optional "Smarter answers" (off by default): connect a free AI (Groq or Google Gemini, no card), a
  private one that runs on this PC (Ollama) or Anthropic's Claude (paid, your own key) in three short steps.
- **Read-only:** it never changes fan speeds, clocks, voltages or power settings.

| Detailed view | Details pop-up |
|---|---|
| ![Detailed view with every number](docs/screenshots/public/detailed-en.png) | ![The graphics card's Details pop-up](docs/screenshots/public/details-en.png) |
| **Kelvin, the assistant** | **Internet monitor** |
| ![Kelvin answering why the PC is hot](docs/screenshots/public/chat-en.png) | ![The Internet Details pop-up with a weak Wi-Fi signal](docs/screenshots/public/internet-en.png) |

| Tray | Notification |
|---|---|
| ![Tray icon and tooltip](docs/screenshots/public/tray-en.png) | ![Notification](docs/screenshots/public/toast-en.png) |

Screenshots use synthetic data (made-up parts and programs).

## Install

1. Download `PC-Heat-Monitor-Setup.exe` from the
   [latest release](https://github.com/tomasibanezlabs/pc-heat-monitor/releases/latest)
   (optional: [check its SHA-256](docs/VERIFY.md)).
2. Run it and accept the administrator prompt (see below why).
3. **For CPU temperatures**, Windows needs the free **PawnIO** driver. The installer offers to install it
   (ticked by default) and the dashboard has an **Install driver** button. Restart if asked. Without it, everything else works and the CPU
   temperature shows as unavailable.

Uninstall from Windows Settings → Apps. The uninstaller removes the service, the app, its startup entry
and, if you choose, your history.

**Requirements:** Windows 10 (version 1809 or later) or Windows 11, 64-bit. Nothing else: .NET is included.
About 53 MB to download, 186 MB installed.

## How it works

```
 ┌──────────────────────────────┐   named pipe, read-only    ┌──────────────────────────────┐
 │ Sensor service (LocalSystem) │ ─────────────────────────▶ │ Tray app (your user account) │
 │ reads sensors every second   │  only you + SYSTEM allowed │ status, alerts, tips, charts │
 │ keeps 30 days of history     │                            │ settings, notifications      │
 └──────────────────────────────┘                            └──────────────────────────────┘
```

- **Why a service and an administrator prompt:** Windows only lets administrator-level code read CPU,
  motherboard and drive sensors. A small background service does just that, and nothing else, so the app
  you see runs as you, with no special rights. The service reads sensors through
  [LibreHardwareMonitor](https://github.com/LibreHardwareMonitor/LibreHardwareMonitor).
- **The service is read-only and has no network code.** It answers one named pipe that only your account
  and Windows itself can open (network access is denied), sends only sensor readings, and never runs
  anything it receives. The app checks that the pipe really belongs to the installed service.
- **Why a driver (PawnIO):** CPU temperature sensors are only readable from kernel mode. PawnIO is a signed,
  open-source driver used by LibreHardwareMonitor and other tools; it replaces the old WinRing0 driver.
  PC Heat Monitor doesn't bundle it. When you tick the installer's checkbox or press **Install driver**, it
  downloads the official release from GitHub, checks it against a pinned SHA-256 fingerprint and installs it
  silently. That download is the only time PC Heat Monitor itself connects for the driver
  ([SECURITY.md](SECURITY.md)). Uninstalling PC Heat Monitor leaves PawnIO in place unless you choose to
  remove it, because other tools may use it.
- **Anti-cheat note:** some anti-cheat systems in online games flag kernel drivers that can read hardware,
  PawnIO included. If a game complains, uninstall PawnIO from Windows Settings → Apps (PC Heat Monitor keeps
  working, without CPU temperature) and reinstall it later from the dashboard.

## Privacy

No account, no telemetry, no ads. **Nothing leaves your PC unless you turn on Smarter answers** (and then only
when you press Send). Sensor data and history stay on your PC
(`%ProgramData%\PcHeatMonitor` for the service, `%LOCALAPPDATA%\PcHeatMonitor` for the app). The only
other network requests are "Check for updates" in About and the PawnIO download, which **run only when you click
them**. The Internet card uses what Windows already knows plus a tiny ping to your own router, which stays in
your home network; pinging the internet itself (`1.1.1.1` by default) is an option, **off by default**. Wi-Fi names
are never logged or exported ([SECURITY.md](SECURITY.md)). The assistant answers offline; "Smarter answers" (off by
default) sends your question and an anonymised summary to the provider you connected (Groq, Google or Anthropic)
only when you press Send, after showing you exactly what will be sent, and the footer says so while it's on. With
the AI on this PC (Ollama) nothing leaves the PC. "Export a report" makes an anonymised summary (parts by type, temperatures, limits, tips;
no names, programs or file paths) that you can share if you want help.

## The assistant and AI providers

Kelvin answers **offline** by default, from the numbers this app measured. "Smarter answers" is optional and off
until you connect a provider in three short steps:

| Provider | Cost | Where it runs |
|---|---|---|
| Groq | Free (no card, daily limits) | Groq's servers |
| Google Gemini | Free (no card; Google may use free-tier questions to improve its products) | Google's servers |
| Ollama | Free | On your own PC: nothing leaves it |
| Anthropic Claude | Paid, your own key (well under one US cent per question with Haiku) | Anthropic's servers |

When it's on, each question you send goes with an anonymised summary (temperatures, limits, loads, internet
numbers, crash times; no user or PC name, paths, Wi-Fi name, serials or MAC addresses; program names only if
you allow them). "What will be sent ▸" shows the exact text, the first send asks you to confirm, and the app's
footer says it's on. Keys are stored encrypted for your Windows account only. Details: [SECURITY.md](SECURITY.md).

## Antivirus and SmartScreen

Tools that read hardware sensors use low-level drivers, so some antivirus products flag them; and a new
installer that isn't code-signed shows a SmartScreen warning ("Windows protected your PC" → More info →
Run anyway). PC Heat Monitor is built from this public source code by a
[public GitHub workflow](.github/workflows/release.yml), every release lists its SHA-256 checksums, and
[docs/VERIFY.md](docs/VERIFY.md) shows how to check them or build it yourself. If your antivirus flags it,
please report a false positive to the vendor and [open an issue](https://github.com/tomasibanezlabs/pc-heat-monitor/issues).

## Build from source

Windows 10/11 x64, git and the .NET 10 SDK (version pinned in `global.json`):

```powershell
git clone https://github.com/tomasibanezlabs/pc-heat-monitor.git
cd pc-heat-monitor
dotnet test --solution PcHeatMonitor.slnx -c Release
powershell -ExecutionPolicy Bypass -File tools\build-installer.ps1   # → artifacts\installer\PC-Heat-Monitor-Setup.exe
```

The build downloads nothing but NuGet packages. Without real sensors you can run everything on synthetic
data (`dotnet run --project src\Monitor.Service -- --synthetic ThrottlingGpu`). See
[docs/DEVELOPING.md](docs/DEVELOPING.md) for the layout, scenarios and scripts.

## Contributing, security, licence

- Bugs and ideas: [issues](https://github.com/tomasibanezlabs/pc-heat-monitor/issues); code: [CONTRIBUTING.md](CONTRIBUTING.md).
- Security problems: please report them privately, see [SECURITY.md](SECURITY.md).
- [MIT licence](LICENSE). Third-party components and their licences: [THIRD_PARTY.md](THIRD_PARTY.md).

Made by [Tomas Ibanez](https://tomas-ibanez-portfolio.netlify.app/).
