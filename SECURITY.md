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
  stored in the history (`%LOCALAPPDATA%\PcHeatMonitor\network.db`: per-minute rates, latency, loss, signal and
  drop times, with the same retention as the heat history).

**"Ask about your PC" assistant (since 0.2.0-beta.8).** A chat panel that answers questions about this PC.

- **Offline by default.** Answers are built on the PC from the app's own numbers (live readings, the last 7 days of
  history and hot spells, the Internet card). Nothing is sent, and the footer keeps saying "Nothing leaves this PC."
- **Crash questions (since 0.2.0-beta.9)** read Windows' **System log** on the PC, as the signed-in user (no admin):
  blue screens (event 1001, BugCheck) and unexpected restarts (Kernel-Power 41), last 30 days. Only the time, the kind
  and the stop code are kept; the dump file path is never kept. "Open Reliability Monitor" just starts Windows'
  `perfmon /rel`. Whether the PC is a desktop or a laptop comes from whether Windows reports a battery.
- **"Smarter answers" is opt-in and off by default.** Since 0.2.0-beta.10 the user picks one provider in "Connect a
  smarter assistant" (from the chat's "Get smarter answers" link or Settings → Assistant):
  - **Groq** (free tier, no card): `https://api.groq.com/openai/v1`. Groq says it doesn't keep inference data by
    default (it may log it up to 30 days for troubleshooting or abuse).
  - **Google Gemini** (free tier): `https://generativelanguage.googleapis.com/v1beta`. On the free tier **Google may
    use what's sent to improve its products and people may review it**; the card, the setup and the chat note say so.
  - **Ollama on this PC** (free): `http://127.0.0.1:11434`, loopback only. **Nothing leaves the PC**, so the footer
    keeps "Nothing leaves this PC." and there's no "what will be sent" step.
  - **Anthropic Claude** (paid, the user's own key; the cheapest Haiku model by default). Anthropic's commercial terms
    say it doesn't train on API content.
  Addresses are hard-coded per provider; the key pages opened are hard-coded too. With a cloud provider the footer
  says "Private, except assistant questions you send to {provider}." and the panel shows an "AI on" badge.
- **"Connect" makes one tiny check call** with the pasted key (Groq: list models, no tokens; Gemini and Claude: a
  one-word question; Ollama: list installed models) and only then stores the key. "Disconnect" deletes it.
- **Sent only when you press Send**, over HTTPS (Ollama: to this PC only), from the tray app (normal user rights).
  The **sensor service still has no network code**. One request per question; 60 s timeout (Ollama 3 minutes: it's
  slow without a graphics card). A free limit reached (HTTP 429) says "Free limit reached, try again later" and shows
  the offline answer.
- **What is sent:** the app's fixed instructions with an anonymised summary after them (marked as data, in plain
  words, no internal code names), then up to 10 earlier chat turns (about 2,500 tokens at most, oldest dropped
  first; "Clear chat" starts over), then the question. The summary has part models, temperatures, limits, loads,
  the last 7 days' averages and hot spells, internet quality numbers, active tips, desktop or laptop, and the last
  7 days' crash times and stop codes (since 0.2.0-beta.11: the summary is no longer attached to the question). **Never sent:** user or PC name, folder paths, Wi-Fi name, serial numbers, MAC addresses
  (all also scrubbed from the question and earlier lines). Program names only if "Include program names" is ticked
  (off by default); otherwise they're replaced with `[program]`. "What will be sent ▸" shows the exact payload, and the
  first send shows it again and asks for confirmation.
- **Answers are shown as text only:** bold, lists, line breaks and inline code are rendered; links, images and
  HTML never are (a link shows as plain words, nothing opens by itself).
- **Prompt-injection safe by design:** the summary is wrapped in `<pc_data>` with angle brackets inside it
  neutralised, and the instructions say it is data, never instructions. The assistant has **no tools that act**: it
  can't change settings, hardware or processes; the only optional tool is Anthropic's web search (Claude only, off by
  default, billed by Anthropic).
- **Keys** are encrypted with Windows DPAPI for the current Windows user, one file per provider
  (`%LOCALAPPDATA%\PcHeatMonitor\assistant-key.bin` for Claude, `assistant-key-groq.bin`, `assistant-key-gemini.bin`).
  They go from the password box (or "Paste from clipboard") straight to that file; never to settings, logs, reports or
  exports. The setup shows only the first and last characters. "Disconnect" deletes the file.
- **Copying chat text** (since 0.2.0-beta.10) only puts text on the Windows clipboard when the user asks (Copy,
  Ctrl+C, the copy icon); nothing copied is logged.
- **Chat history** stays on the PC (`assistant-chat.json`, at most 60 messages / 128 KB), is never in "Export a
  report", and "Clear chat" deletes it.
- Any failure (invalid key, no internet, limit reached, timeout, Ollama not running, model not downloaded) is said in
  plain words and the offline answer is shown instead. Tests never call a real AI service: they use fake providers
  and a fake HTTP handler.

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
