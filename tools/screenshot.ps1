# Renders the app's own windows to PNGs, in each language. It NEVER captures the screen: the app renders
# its window off-screen from its own visual tree (--dev-screenshot) and the tray icon + tooltip
# (--dev-tray-preview) and a preview of a toast's content (--dev-toast-preview; Windows draws real toasts),
# so nothing else on the desktop can end up in an image, and no window takes focus.
#   powershell -ExecutionPolicy Bypass -File tools\screenshot.ps1 -OutDir docs\screenshots\02-monitoring-core [-Suffix service-down]
param([string]$OutDir = "docs\screenshots\latest", [string[]]$Languages = @('en', 'es'), [string]$Suffix = '', [switch]$NoTray, [int]$DashboardWait = 6, [switch]$NotificationsOn, [switch]$SmallScreens)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
if (Test-Path "$env:USERPROFILE\.dotnet\dotnet.exe") { $env:DOTNET_ROOT = "$env:USERPROFILE\.dotnet" }
$exe = Join-Path $root 'src\Monitor.App\bin\Release\net10.0-windows10.0.17763.0\PcHeatMonitor.exe'
if (-not (Test-Path $exe)) { throw "Build first: dotnet build PcHeatMonitor.slnx -c Release" }
# Render runs skip the single-instance lock, so an installed copy can keep running.
$OutDir = Join-Path $root $OutDir
New-Item -ItemType Directory -Force $OutDir | Out-Null
$tag = if ($Suffix) { "-$Suffix" } else { '' }

function Invoke-Render([string[]]$appArgs, [string]$file) {
    if ($NotificationsOn) { $appArgs += '--dev-notifications-on' }   # public screenshots: hide this PC's "notifications off" banner
    $p = Start-Process -FilePath $exe -ArgumentList $appArgs -PassThru
    if (-not $p.WaitForExit(($DashboardWait + 30) * 1000)) { Stop-Process $p -Force; throw "Timed out rendering $file" }
    if (-not (Test-Path $file)) { throw "No image produced: $file (see the app log)" }
    Write-Host "Saved $file"
}

# -SmallScreens: dashboard + dialogs at 800x600 and 1024x768, at 100 % and 150 % scaling (work area = screen
# minus a 40 px taskbar, in WPF units), to catch clipping and overlap (task 07, bug 6).
if ($SmallScreens) {
    $cases = @(
        @{ Name = '800x600-100'; Size = '800x560'; Scale = '1' },
        @{ Name = '1024x768-100'; Size = '1024x728'; Scale = '1' },
        @{ Name = '800x600-150'; Size = '533x373'; Scale = '1.5' },
        @{ Name = '1024x768-150'; Size = '683x485'; Scale = '1.5' })
    foreach ($lang in $Languages) {
        foreach ($c in $cases) {
            foreach ($w in 'dashboard', 'settings', 'about', 'welcome') {
                $file = Join-Path $OutDir "$w-$($c.Name)-$lang.png"
                Invoke-Render @('--tray', '--lang', $lang, '--dev-screenshot', "`"$file`"", '--dev-window', $w, '--dev-size', $c.Size, '--dev-scale', $c.Scale, '--dev-wait', $DashboardWait) $file
            }
        }
    }
    return
}

foreach ($lang in $Languages) {
    $file = Join-Path $OutDir "dashboard$tag-$lang.png"
    Invoke-Render @('--tray', '--lang', $lang, '--dev-screenshot', "`"$file`"", '--dev-wait', $DashboardWait) $file
    $file = Join-Path $OutDir "dashboard-tips$tag-$lang.png"
    Invoke-Render @('--tray', '--lang', $lang, '--dev-screenshot', "`"$file`"", '--dev-scroll-tips', '--dev-wait', $DashboardWait) $file
    $file = Join-Path $OutDir "dashboard-bottom$tag-$lang.png"
    Invoke-Render @('--tray', '--lang', $lang, '--dev-screenshot', "`"$file`"", '--dev-scroll-end', '--dev-wait', $DashboardWait) $file
    if (-not $NoTray) {
        $file = Join-Path $OutDir "tray$tag-$lang.png"
        Invoke-Render @('--tray', '--lang', $lang, '--dev-tray-preview', "`"$file`"") $file
        $file = Join-Path $OutDir "toast-$lang.png"
        Invoke-Render @('--tray', '--lang', $lang, '--dev-toast-preview', "`"$file`"") $file
        foreach ($w in 'settings', 'about', 'welcome') {
            $file = Join-Path $OutDir "$w-$lang.png"
            Invoke-Render @('--tray', '--lang', $lang, '--dev-screenshot', "`"$file`"", '--dev-window', $w) $file
        }
    }
}
