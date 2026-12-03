# Verify your download

Every release is built from this repository by the public
[release workflow](../.github/workflows/release.yml) on GitHub's own Windows machines, and comes with
`SHA256SUMS.txt`. The installer isn't code-signed yet, so checking the checksum is how you know the file
you have is the one the workflow built.

## 1. Check the SHA-256

In PowerShell, in the folder where you downloaded it:

```powershell
Get-FileHash .\PC-Heat-Monitor-Setup.exe -Algorithm SHA256
```

Compare the `Hash` with the line for `PC-Heat-Monitor-Setup.exe` in the release's `SHA256SUMS.txt`
(also shown on the website). They must match exactly (case doesn't matter). If they don't, don't run it:
delete it and download again from the
[releases page](https://github.com/tomasibanezlabs/pc-heat-monitor/releases).

## 2. Check where it was built

Each release links to the workflow run that built it (Actions tab → "Release" → the run for that tag). The
run's log shows the commit, the tests that passed, and the same checksums it uploaded.

## 3. Or build it yourself

Windows 10/11 x64, git and the .NET 10 SDK (exact version in `global.json`):

```powershell
git clone https://github.com/tomasibanezlabs/pc-heat-monitor.git
cd pc-heat-monitor
git checkout v0.1.0          # the release tag you want
dotnet test --solution PcHeatMonitor.slnx -c Release
powershell -ExecutionPolicy Bypass -File tools\build-installer.ps1
```

The installer is written to `artifacts\installer\PC-Heat-Monitor-Setup.exe`. Your own build won't be
byte-identical to the release (installers carry timestamps), but the source is the same and you can read
every line of it.

## Antivirus warnings

Sensor tools use low-level access, so some antivirus products flag them, and Windows SmartScreen warns
about new unsigned installers. If the checksum matches, the file is the one built from this source. Please
report false positives to your antivirus vendor and let us know in an
[issue](https://github.com/tomasibanezlabs/pc-heat-monitor/issues).
