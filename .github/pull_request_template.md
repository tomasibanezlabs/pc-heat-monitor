## What and why

<!-- What this changes, and the problem it solves. Link the issue if there is one. -->

## Checklist

- [ ] `dotnet test --solution PcHeatMonitor.slnx -c Release` passes
- [ ] `tools\check-strings.ps1` passes (new UI text is in both Strings.en.json and Strings.es.json)
- [ ] `tools\scan-private.ps1` passes (no personal paths, names, serials or secrets)
- [ ] Still read-only: nothing writes to hardware, nothing new leaves the PC
- [ ] Screenshots for UI changes (synthetic data only)
