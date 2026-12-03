# Contributing

Thanks for helping. Bug reports, sensor reports from hardware we haven't seen, translations and code are
all welcome. By taking part you agree to the [Code of Conduct](CODE_OF_CONDUCT.md).

## Reporting a bug or a wrong reading

Open an [issue](https://github.com/tomasibanezlabs/pc-heat-monitor/issues/new/choose). The most useful
thing you can attach is a report from the app: **Settings → Export a report…**. It's anonymised (parts by
type, temperatures, limits, tips; no names, programs or file paths), but read it before you post it.
Logs are in About → Open logs folder; check them for anything you'd rather not share.

Security problems: **don't open an issue**, see [SECURITY.md](SECURITY.md).

## Code

Setup, build, scenarios and layout are in [docs/DEVELOPING.md](docs/DEVELOPING.md). Before a pull request:

```powershell
dotnet test --solution PcHeatMonitor.slnx -c Release
powershell -ExecutionPolicy Bypass -File tools\check-strings.ps1
powershell -ExecutionPolicy Bypass -File tools\scan-private.ps1
```

Ground rules:

- **Read-only hardware.** The app and service never write to hardware (fans, clocks, voltages, power).
  Pull requests that do will be closed.
- **No network in the service**, and nothing new that leaves the PC.
- **Every UI string in both dictionaries** (`src/Monitor.App/Localization/Strings.en.json` and
  `Strings.es.json`); `check-strings.ps1` finds hard-coded text.
- **Tips need evidence and a source** for their thresholds (see `src/Monitor.Core/Tips`).
- **Synthetic or anonymised data only** in tests, screenshots and docs: no real names, paths or serials.
- Keep changes small and add a test for the behaviour you change.

## Translations

Copy `Strings.en.json` to `Strings.<language>.json`, translate the values (not the keys), and add the
language to the list in Settings. Plain words beat technical ones.
