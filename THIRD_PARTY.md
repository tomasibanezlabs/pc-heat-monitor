# Third-party components

PC Heat Monitor's own code is MIT-licensed (see `LICENSE`). It uses these components, unmodified.
Versions are pinned in `Directory.Packages.props` (direct) or resolved from them (transitive), listed from
`dotnet list package --include-transitive` for the two shipped programs. Checked 2026-11-25; Anthropic SDK added 2026-12-10; optional AI services listed 2026-12-11.

## Original artwork

| Asset | Licence | Where |
|---|---|---|
| PC Heat Monitor logo (heat gauge on a dark tile: `assets/brand/pc-heat-monitor-logo.svg`, `app.ico`, `icon-*.png`, `site/favicon.svg`) | MIT, same as the code | Original artwork made for this project (2026-12-04) |
| Chat mascot (a friendly robot built from the logo: `assets/brand/mascot/mascot.svg`, `mascot-*.png`) | MIT, same as the code | Original artwork made for this project (2026-12-11) |

## Shipped in the installer

| Component | Version | Licence | Used for | Source |
|---|---|---|---|---|
| .NET runtime and Windows Desktop runtime (WPF), self-contained | 10.0.15 | MIT | Runs both programs; no separate .NET install needed | https://github.com/dotnet/dotnet |
| LibreHardwareMonitorLib | 0.9.6 | MPL-2.0 | Reading sensors (sensor service only) | https://github.com/LibreHardwareMonitor/LibreHardwareMonitor |
| BlackSharp.Core (via LibreHardwareMonitorLib) | 1.0.7 | MPL-2.0 | Helpers for the storage and RAM toolkits | https://github.com/Blacktempel/BlackSharp |
| DiskInfoToolkit (via LibreHardwareMonitorLib) | 1.1.2 | MPL-2.0 | Drive temperatures (SMART / NVMe) | https://github.com/Blacktempel/DiskInfoToolkit |
| RAMSPDToolkit-NDD (via LibreHardwareMonitorLib) | 1.4.2 | MPL-2.0 | Memory module sensors | https://github.com/Blacktempel/RAMSPDToolkit |
| HidSharp (via LibreHardwareMonitorLib) | 2.6.4 | Apache-2.0 | USB controllers (fan hubs, AIO coolers) | https://software.seekye.com/hidsharp |
| Mono.Posix.NETStandard (via LibreHardwareMonitorLib) | 1.0.0 | MIT | Not used on Windows (referenced by the library) | https://github.com/mono/mono |
| H.NotifyIcon.Wpf, H.NotifyIcon, H.GeneratedIcons.System.Drawing | 2.4.1 | MIT | Tray icon | https://github.com/HavenDV/H.NotifyIcon |
| Microsoft.Toolkit.Uwp.Notifications | 7.1.3 | MIT | Windows notifications | https://github.com/CommunityToolkit/WindowsCommunityToolkit |
| Microsoft.Data.Sqlite, Microsoft.Data.Sqlite.Core | 10.0.15 | MIT | History storage | https://github.com/dotnet/dotnet |
| SQLitePCLRaw (bundle_e_sqlite3, core, lib.e_sqlite3, provider.e_sqlite3) | 2.1.13 | Apache-2.0 (SQLite itself: public domain) | Native SQLite | https://github.com/ericsink/SQLitePCL.raw |
| Microsoft.Extensions.Hosting.WindowsServices and the Microsoft.Extensions.* packages it brings (Hosting, Configuration, DependencyInjection, Logging, Options, FileProviders, Diagnostics, Primitives) | 10.0.15 | MIT | Running the sensor service | https://github.com/dotnet/dotnet |
| System.Diagnostics.PerformanceCounter | 10.0.15 | MIT | GPU use per program (sensor service) | https://github.com/dotnet/dotnet |
| System.Management | 10.0.15 | MIT | Hardware information (WMI) | https://github.com/dotnet/dotnet |
| System.CodeDom, System.Configuration.ConfigurationManager, System.Diagnostics.EventLog, System.IO.Ports (+ runtime.native packages), System.Security.Cryptography.ProtectedData, System.ServiceProcess.ServiceController | 10.0.15 (System.IO.Ports 10.0.3) | MIT | Dependencies of the above | https://github.com/dotnet/dotnet |
| System.IO.FileSystem.AccessControl | 5.0.0 | MIT | Dependency of LibreHardwareMonitorLib | https://github.com/dotnet/runtime |
| Anthropic (official C# SDK) | 13.18.0 | Apache-2.0 | Optional "Smarter answers" with Claude in the assistant (tray app only; loaded only when used) | https://github.com/anthropics/anthropic-sdk-csharp |
| Microsoft.Extensions.AI.Abstractions (via Anthropic) | 10.5.1 | MIT | Dependency of the Anthropic SDK | https://github.com/dotnet/extensions |

## Not shipped

| Component | Version | Licence | Used for | Source |
|---|---|---|---|---|
| PawnIO (kernel driver) — **downloaded at install, not redistributed** | 2.2.0 (`PawnIO_setup.exe`, SHA-256 `1f519a22e47187f70a1379a48ca604981c4fcf694f4e65b734aaa74a9fba3032`) | GPL-2.0 (driver) / LGPL-2.1 (modules) | Low-level CPU sensor access used by LibreHardwareMonitorLib. Fetched only when the user ticks the installer's checkbox or presses **Install driver**, from https://github.com/namazso/PawnIO.Setup/releases/download/2.2.0/PawnIO_setup.exe, checked against the SHA-256, then run silently. Not included in our installer or repository. | https://pawnio.eu |
| Inno Setup (via Tools.InnoSetup 7.1.0, build time only) | 7.1.0 | Inno Setup License | Building the installer | https://jrsoftware.org/isinfo.php |
| xunit.v3 (tests only) | 4.0.3 | Apache-2.0 | Unit tests | https://github.com/xunit/xunit |

History graphs are drawn with plain WPF (no charting library). The fonts are the ones Windows already has
(Segoe UI); the website uses the visitor's system fonts, so no font files are bundled.

## Optional AI services (not bundled; the user's own account)

"Smarter answers" in the assistant (off by default) can use one of these, chosen in "Connect a smarter assistant".
No extra package is shipped for them: Groq, Gemini and Ollama are called with .NET's own `HttpClient`, Claude with the
Anthropic SDK above. Each one's terms apply to what the user sends it. Checked 2026-12-11.

| Service | What it is | Terms / data use |
|---|---|---|
| Groq | Cloud AI, free tier without a card | https://console.groq.com/docs/your-data |
| Google Gemini API | Cloud AI, free tier (Google may use free-tier content to improve its products) | https://ai.google.dev/gemini-api/terms |
| Ollama | A separate free app (MIT) the user installs from ollama.com; runs models on this PC | https://github.com/ollama/ollama/blob/main/LICENSE |
| Anthropic Claude API | Cloud AI, paid, with the user's own key | https://www.anthropic.com/legal/commercial-terms |
