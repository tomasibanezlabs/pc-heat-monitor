# Installed-app test (task 05): drives the REAL installer and the installed app on this PC.
#   powershell -ExecutionPolicy Bypass -File tools\test-installed.ps1 [-Setup <installer.exe>] [-UpgradeFrom <older installer.exe>] [-NoPawnIO]
#   (one UAC prompt; -Setup tests e.g. a release download; -UpgradeFrom installs that version first, then upgrades over it)
# PawnIO (task 07): the installer's PawnIO checkbox is on by default, so a silent install downloads and installs the
# real driver (pinned + SHA-256 checked) unless -NoPawnIO. Uninstall must leave PawnIO installed.
# Steps: silent install → service running + tray app running → service switched to a synthetic "hot NVMe"
# scenario (designed to give exactly one alert) → exactly one new notification → dashboard opens →
# silent uninstall with /DELETEDATA → nothing left behind. Results: artifacts\test-installed.log
param([switch]$Elevated, [string]$Setup, [string]$UpgradeFrom, [switch]$NoPawnIO)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$log = Join-Path $root 'artifacts\test-installed.log'
$setup = if ($Setup) { (Resolve-Path $Setup).Path } else { Join-Path $root 'artifacts\installer\PC-Heat-Monitor-Setup.exe' }

if (-not $Elevated) {
    if (-not (Test-Path $setup)) { throw 'Build the installer first: tools\build-installer.ps1' }
    if (Get-Process PcHeatMonitor -ErrorAction SilentlyContinue) { Write-Host 'Note: a running PC Heat Monitor will be closed by the test.' }
    Write-Host 'Asking for administrator rights (UAC) to install, test and uninstall...'
    # WaitForExit, not -Wait: -Wait also waits for every program the child starts (the app never exits).
    $argList = @('-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', "`"$PSCommandPath`"", '-Elevated', '-Setup', "`"$setup`"")
    if ($UpgradeFrom) { $argList += @('-UpgradeFrom', "`"$((Resolve-Path $UpgradeFrom).Path)`"") }
    if ($NoPawnIO) { $argList += '-NoPawnIO' }
    $p = Start-Process powershell -Verb RunAs -PassThru -ArgumentList $argList
    $p.WaitForExit()
    Get-Content $log
    if ($p.ExitCode -ne 0) { throw "Installed-app test FAILED (exit $($p.ExitCode))" }
    Write-Host 'Installed-app test PASSED'
    return
}

$results = New-Object System.Collections.Generic.List[string]
$failed = $false
function Step([string]$name, [scriptblock]$check) {
    try { $ok = & $check } catch { $ok = $false; $name += " ($($_.Exception.Message))" }
    $results.Add(("{0} {1}" -f ($(if ($ok) { 'PASS' } else { 'FAIL' })), $name))
    if (-not $ok) { $script:failed = $true }
}
function Wait-Until([scriptblock]$cond, [int]$seconds) {
    $deadline = (Get-Date).AddSeconds($seconds)
    while ((Get-Date) -lt $deadline) { if (& $cond) { return $true }; Start-Sleep -Seconds 2 }
    return $false
}

$app = Join-Path $env:ProgramFiles 'PcHeatMonitor'
$data = Join-Path $env:ProgramData 'PcHeatMonitor'
$userData = Join-Path $env:LOCALAPPDATA 'PcHeatMonitor'
$alertsFile = Join-Path $userData 'alerts.json'
$pawnKey = 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\PawnIO'
# Extra parentheses: in Windows PowerShell 5.1, @(... | ConvertFrom-Json) wraps a whole JSON array as ONE item, so an
# existing alerts file always counted as 1 (found in the 1.0.0 upgrade test: "new alerts: 0" although the toast was sent).
function Count-Alerts { if (Test-Path $alertsFile) { @((Get-Content -Raw $alertsFile | ConvertFrom-Json)).Count } else { 0 } }

try {
    # Leftovers from a previous, interrupted run (may be elevated): stop a stuck earlier test run and the app;
    # the install below repairs/upgrades whatever is there.
    Get-CimInstance Win32_Process -Filter "Name='powershell.exe'" | Where-Object { $_.ProcessId -ne $PID -and $_.CommandLine -match 'test-installed\.ps1.*-Elevated' } | ForEach-Object { Stop-Process -Id $_.ProcessId -Force -ErrorAction SilentlyContinue }
    Get-Process PcHeatMonitor -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
    $results.Add("INFO installer: $setup, SHA-256 $((Get-FileHash $setup -Algorithm SHA256).Hash.ToLower())")
    $results.Add("INFO existing install before test: $(Test-Path $app)")
    # Deterministic alerts: no welcome dialog, and don't hold alerts if a fullscreen video/game happens to be in front
    # (game mode would correctly hold a non-critical alert until it closes).
    New-Item -ItemType Directory -Force $userData | Out-Null
    '{ "welcomeSeen": true, "alerts": { "onlyCriticalWhenFullscreen": false } }' | Set-Content -Encoding UTF8 (Join-Path $userData 'settings.json')
    $pawnBefore = Test-Path $pawnKey
    $results.Add("INFO PawnIO installed before test: $pawnBefore")
    if ($UpgradeFrom) {
        $results.Add("INFO upgrade from: $UpgradeFrom, SHA-256 $((Get-FileHash $UpgradeFrom -Algorithm SHA256).Hash.ToLower())")
        $o = Start-Process $UpgradeFrom -ArgumentList '/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART' -PassThru
        $o.WaitForExit()
        Step 'older version installed first' { $o.ExitCode -eq 0 -and (Get-Service PcHeatMonitor).Status -eq 'Running' }
        $oldVersion = (Get-Item "$app\PcHeatMonitor.exe").VersionInfo.ProductVersion
        $results.Add("INFO older version: $oldVersion")
        Get-Process PcHeatMonitor -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
    }
    $setupArgs = @('/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART', "/LOG=`"$root\artifacts\setup.log`"")
    if ($NoPawnIO) { $setupArgs += '/MERGETASKS="!pawnio"' }
    $sw = [Diagnostics.Stopwatch]::StartNew()
    $p = Start-Process $setup -ArgumentList $setupArgs -PassThru
    $p.WaitForExit()   # not -Wait: the installer starts the app, which keeps running
    $results.Add("INFO install took $([int]$sw.Elapsed.TotalSeconds) s, exit $($p.ExitCode)")
    Step 'installer exit code 0' { $p.ExitCode -eq 0 }
    if ($UpgradeFrom) {
        Step 'upgraded: newer app version installed, one service' {
            $v = (Get-Item "$app\PcHeatMonitor.exe").VersionInfo.ProductVersion
            $results.Add("INFO version after upgrade: $v")
            $v -ne $oldVersion -and @(Get-CimInstance Win32_Service -Filter "Name='PcHeatMonitor'").Count -eq 1
        }
    }
    $pawnLine = Select-String -Path "$root\artifacts\setup.log" -Pattern 'PawnIO helper exit code: (-?\d+)' -ErrorAction SilentlyContinue | Select-Object -First 1
    $results.Add("INFO PawnIO: $(if ($pawnLine) { $pawnLine.Line.Trim() } elseif ($pawnBefore) { 'already installed, task hidden' } else { 'not attempted' })")
    if (-not $NoPawnIO -and -not $pawnBefore) {
        Step 'PawnIO installed by the installer (0 or 3010)' { $pawnLine -and $pawnLine.Matches[0].Groups[1].Value -in '0', '3010' -and (Test-Path $pawnKey) }
    }
    if ($NoPawnIO -and -not $pawnBefore) { Step 'PawnIO not installed when unticked' { -not (Test-Path $pawnKey) } }
    Step 'files in Program Files' { (Test-Path "$app\PcHeatMonitor.exe") -and (Test-Path "$app\PcHeatMonitor.Service.exe") }
    Step 'service installed, automatic, running' { $s = Get-Service PcHeatMonitor; $s.Status -eq 'Running' -and $s.StartType -eq 'Automatic' }
    Step 'service runs as LocalSystem' { (Get-CimInstance Win32_Service -Filter "Name='PcHeatMonitor'").StartName -eq 'LocalSystem' }
    Step 'service.json lists exactly this user' { $cfg = Get-Content -Raw "$data\service.json" | ConvertFrom-Json; @($cfg.allowedUserSids).Count -eq 1 -and $cfg.allowedUserSids[0] -eq ([Security.Principal.WindowsIdentity]::GetCurrent().User.Value) }
    Step 'data folder: only Administrators + SYSTEM, not inherited' { $a = Get-Acl $data; $ids = $a.Access | ForEach-Object { $_.IdentityReference.Translate([Security.Principal.SecurityIdentifier]).Value }; $a.AreAccessRulesProtected -and -not ($ids | Where-Object { $_ -notin 'S-1-5-32-544', 'S-1-5-18' }) }
    Step 'SID hand-over folder removed' { -not (Test-Path "$data\setup") }
    Step 'tray app started' { Wait-Until { Get-Process PcHeatMonitor -ErrorAction SilentlyContinue } 30 }
    Step 'app registered start with Windows' { Wait-Until { (Get-ItemProperty 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run' -ErrorAction SilentlyContinue).PcHeatMonitor -like "*$app*" } 20 }

    # Synthetic hot NVMe through the REAL installed service (the app only trusts the SCM-registered service).
    $before = Count-Alerts
    sc.exe stop PcHeatMonitor | Out-Null
    Wait-Until { (Get-Service PcHeatMonitor).Status -eq 'Stopped' } 30 | Out-Null
    # Set the command line in the registry: Windows PowerShell 5.1 strips the embedded quotes when passing
    # binPath= "..." to sc.exe, which silently left the service on real sensors (found in a test run).
    Set-ItemProperty 'HKLM:\SYSTEM\CurrentControlSet\Services\PcHeatMonitor' -Name ImagePath -Value "`"$app\PcHeatMonitor.Service.exe`" --synthetic HotNvme"
    sc.exe start PcHeatMonitor | Out-Null
    Step 'service restarted with the synthetic scenario' {
        (Wait-Until { (Get-Service PcHeatMonitor).Status -eq 'Running' } 30) -and
        (Wait-Until { Select-String -Path "$data\logs\service.log" -Pattern 'Sampling with Synthetic: HotNvme' -Quiet } 20)
    }
    Step 'exactly one notification for one hot spell' {
        $got = Wait-Until { (Count-Alerts) -gt $before } 330
        Start-Sleep -Seconds 60   # give it time to (wrongly) alert again
        $n = (Count-Alerts) - $before
        $results.Add("INFO new alerts: $n")
        $got -and $n -eq 1
    }
    Step 'app log shows the toast was sent' { (Select-String -Path "$userData\logs\app.log" -Pattern 'Toast (shown|sent)' | Measure-Object).Count -ge 1 }
    Step 'dashboard opens' {
        Start-Process "$app\PcHeatMonitor.exe"
        Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes
        $nameCond = New-Object Windows.Automation.PropertyCondition([Windows.Automation.AutomationElement]::NameProperty, 'PC Heat Monitor')
        Wait-Until { $pids = @(Get-Process PcHeatMonitor -ErrorAction SilentlyContinue | ForEach-Object Id); @([Windows.Automation.AutomationElement]::RootElement.FindAll([Windows.Automation.TreeScope]::Children, $nameCond) | Where-Object { $_.Current.ProcessId -in $pids }).Count -ge 1 } 20
    }
    $proc = Get-Process PcHeatMonitor -ErrorAction SilentlyContinue | Select-Object -First 1
    if ($proc) { $results.Add(("INFO app working set {0:N0} MB, service working set {1:N0} MB" -f ($proc.WorkingSet64 / 1MB), ((Get-Process PcHeatMonitor.Service).WorkingSet64 / 1MB))) }
}
finally {
    # Keep the logs for diagnosis before /DELETEDATA removes them.
    $diag = Join-Path $root 'artifacts\installed-test-diag'
    New-Item -ItemType Directory -Force $diag | Out-Null
    Copy-Item "$userData\logs\app.log", "$userData\alerts.json", "$userData\settings.json", "$data\logs\service.log", "$data\logs\setup.log" -Destination $diag -ErrorAction SilentlyContinue
    # Uninstall with /DELETEDATA and verify nothing is left.
    $uninst = Get-ChildItem $app -Filter 'unins*.exe' -ErrorAction SilentlyContinue | Select-Object -First 1
    if ($uninst) {
        $u = Start-Process $uninst.FullName -ArgumentList '/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART', '/DELETEDATA' -PassThru
        $u.WaitForExit()
        Wait-Until { -not (Test-Path $app) } 30 | Out-Null
        Step 'uninstaller exit code 0' { $u.ExitCode -eq 0 }
    } else { Step 'uninstaller present' { $false } }
    Step 'service removed' { -not (Get-Service PcHeatMonitor -ErrorAction SilentlyContinue) }
    Step 'app not running' { Wait-Until { -not (Get-Process PcHeatMonitor -ErrorAction SilentlyContinue) } 15 }
    Step 'Program Files folder removed' { -not (Test-Path $app) }
    Step 'ProgramData folder removed' { -not (Test-Path $data) }
    Step 'user data removed (/DELETEDATA)' { -not (Test-Path $userData) }
    Step 'start-with-Windows entry removed' { -not (Get-ItemProperty 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run' -ErrorAction SilentlyContinue).PcHeatMonitor }
    Step 'notification registration removed' { -not (Get-ChildItem 'HKCU:\Software\Classes\AppUserModelId' -ErrorAction SilentlyContinue | Where-Object { $_.PSChildName -like '*Program Files/PcHeatMonitor*' }) }
    if ($pawnBefore -or -not $NoPawnIO) { Step 'PawnIO left installed after uninstall (default)' { Test-Path $pawnKey } }
    Step 'Start menu shortcut removed' { -not (Test-Path "$env:ProgramData\Microsoft\Windows\Start Menu\Programs\PC Heat Monitor.lnk") }
    $results | Set-Content -Encoding UTF8 $log
}
if ($failed) { exit 1 } else { exit 0 }
