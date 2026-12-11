# Task 09: renders the dashboard's Simple and Detailed views, EN and ES, against a SYNTHETIC dev service on the
# dev-only pipe, so screenshots show made-up programs (never this PC's) while the installed service keeps running.
# It renders the app's own visual tree off-screen (--dev-screenshot): the screen is never captured.
#   powershell -ExecutionPolicy Bypass -File tools\render-views.ps1 [-Scenario HealthyIdle] [-OutDir docs\screenshots\09-views-top-apps] [-Wait 30] [-Tag idle]
param([string]$Scenario = 'HealthyIdle', [string]$OutDir = 'docs\screenshots\09-views-top-apps', [int]$Wait = 30, [string]$Tag = '',
      [string[]]$Languages = @('en', 'es'), [string[]]$Views = @('simple', 'detailed'), [string]$Size = '1040x900',
      # Task 11: the Internet card always shows a synthetic connection in renders (Good unless given here).
      [ValidateSet('Good', 'WeakWifi', 'InternetDown', 'Flapping', 'Ethernet', 'Offline')][string]$Network = 'Good', [switch]$InternetCheck,
      # Task 12: render with a part's Details pop-up open (cpu, gpu, storage, memory, motherboard, network); -Advanced opens its Advanced section.
      [string]$Details = '', [switch]$Advanced,
      # Task 12: render with the assistant panel open. -Ask '*' opens it empty (chips only); any other text is asked offline.
      # -AskPreview shows "What will be sent" for that question (Smarter answers on in memory, placeholder key, nothing sent).
      # -Window settings renders Settings instead (with -Ask, scrolled to Settings → Assistant).
      # Task 13: 'q1|q2' asks both (a conversation); -AskMore opens the last answer's "More ▸".
      [string]$Ask = '', [switch]$AskPreview, [switch]$AskMore, [switch]$AskSelect, [switch]$AskReal, [string]$Window = '',
      # Task 14: -Window connect -Connect 'Paste,Groq,invalid' renders one setup step; -ConnectAdvanced opens "Advanced".
      [string]$Connect = '', [switch]$ConnectAdvanced)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
if (Test-Path "$env:USERPROFILE\.dotnet\dotnet.exe") { $env:DOTNET_ROOT = "$env:USERPROFILE\.dotnet" }
$app = Join-Path $root 'src\Monitor.App\bin\Release\net10.0-windows10.0.17763.0\PcHeatMonitor.exe'
$svc = Join-Path $root 'src\Monitor.Service\bin\Release\net10.0-windows\PcHeatMonitor.Service.exe'
foreach ($f in $app, $svc) { if (-not (Test-Path $f)) { throw "Build first: dotnet build PcHeatMonitor.slnx -c Release ($f missing)" } }
$OutDir = Join-Path $root $OutDir
New-Item -ItemType Directory -Force $OutDir | Out-Null
$suffix = if ($Tag) { "-$Tag" } else { '' }

$service = Start-Process -FilePath $svc -ArgumentList @('--synthetic', $Scenario, '--dev-pipe') -PassThru -WindowStyle Hidden
try {
    # The program list is a 20 s average and per-program tips need 60 s Heavy: give the app that long to watch.
    foreach ($lang in $Languages) {
        foreach ($view in $Views) {
            $file = Join-Path $OutDir "$view$suffix-$lang.png"
            $args = @('--tray', '--lang', $lang, '--dev-pipe', '--dev-screenshot', "`"$file`"", '--dev-wait', $Wait, '--dev-size', $Size, '--dev-notifications-on')
            if ($view -eq 'detailed') { $args += '--dev-detailed' }
            $args += @('--dev-network', $Network)
            if ($InternetCheck) { $args += '--dev-internet-check' }
            if ($Details) { $args += @('--dev-details', $Details) }
            if ($Advanced) { $args += '--dev-details-advanced' }
            if ($Ask) { $args += '--dev-ask'; if ($Ask -ne '*') { $args += "`"$Ask`"" } }
            if ($AskPreview) { $args += '--dev-ask-preview' }
            if ($AskMore) { $args += '--dev-ask-more' }
            if ($AskSelect) { $args += '--dev-ask-select' }
            # Real check (task 15): asks the provider whose key the user stored. Only when asked for explicitly.
            if ($AskReal) { $args += '--dev-ask-real' }
            if ($Window) { $args += @('--dev-window', $Window) }
            if ($Connect) { $args += @('--dev-connect', $Connect) }
            if ($ConnectAdvanced) { $args += '--dev-connect-advanced' }
            $p = Start-Process -FilePath $app -ArgumentList $args -PassThru
            if (-not $p.WaitForExit(($Wait + 40) * 1000)) { Stop-Process $p -Force; throw "Timed out rendering $file" }
            if (-not (Test-Path $file)) { throw "No image produced: $file (see the app log)" }
            Write-Host "Saved $file"
        }
    }
}
finally { if (-not $service.HasExited) { Stop-Process $service -Force } }
