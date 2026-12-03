# Development install of the sensor service as a real Windows Service (LocalSystem).
# The proper installer (task 05) will do the same. One UAC prompt.
#   powershell -ExecutionPolicy Bypass -File tools\install-service.ps1
# What it does:
#   1. (as you) publishes the service self-contained to artifacts\service
#   2. (elevated) stops/removes an existing PcHeatMonitor service, copies the files to
#      %ProgramFiles%\PcHeatMonitor\Service, writes %ProgramData%\PcHeatMonitor\service.json allowing
#      YOUR user to connect to the pipe, locks that folder to Administrators/SYSTEM (others read-only),
#      creates the service (automatic start, restart on failure) and starts it.
param([switch]$Elevated, [string]$UserSid, [string]$Source)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$serviceName = 'PcHeatMonitor'
$displayName = 'PC Heat Monitor sensor service'

if (-not $Elevated) {
    $dotnet = (Get-Command dotnet -ErrorAction SilentlyContinue).Source
    if (Test-Path "$env:USERPROFILE\.dotnet\dotnet.exe") { $dotnet = "$env:USERPROFILE\.dotnet\dotnet.exe" }
    $out = Join-Path $root 'artifacts\service'
    Write-Host "Publishing the service to $out ..."
    & $dotnet publish (Join-Path $root 'src\Monitor.Service\Monitor.Service.csproj') -c Release -r win-x64 --self-contained -o $out -v quiet
    if ($LASTEXITCODE -ne 0) { throw 'Publish failed' }
    $sid = [Security.Principal.WindowsIdentity]::GetCurrent().User.Value
    Write-Host 'Asking for administrator rights (UAC) to install the service...'
    $p = Start-Process powershell -Verb RunAs -Wait -PassThru -ArgumentList @(
        '-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', "`"$PSCommandPath`"", '-Elevated', '-UserSid', $sid, '-Source', "`"$out`"")
    if ($p.ExitCode -ne 0) { throw "Elevated step failed (exit $($p.ExitCode)). See $env:TEMP\PcHeatMonitor-install.log" }
    Get-Service $serviceName | Format-Table Name, Status, StartType -AutoSize
    return
}

# ---------------- elevated part ----------------
Start-Transcript -Path "$env:TEMP\PcHeatMonitor-install.log" -Force | Out-Null
try {
    $installDir = Join-Path $env:ProgramFiles 'PcHeatMonitor\Service'
    $dataDir = Join-Path $env:ProgramData 'PcHeatMonitor'

    if (Get-Service $serviceName -ErrorAction SilentlyContinue) {
        Stop-Service $serviceName -Force -ErrorAction SilentlyContinue
        sc.exe delete $serviceName | Out-Null
        Start-Sleep -Seconds 2
    }

    New-Item -ItemType Directory -Force $installDir | Out-Null
    Copy-Item -Path (Join-Path $Source '*') -Destination $installDir -Recurse -Force

    # Data folder: Administrators + SYSTEM full control, everyone else nothing (history and config are the service's).
    New-Item -ItemType Directory -Force $dataDir | Out-Null
    icacls $dataDir /inheritance:r /grant:r '*S-1-5-32-544:(OI)(CI)F' '*S-1-5-18:(OI)(CI)F' | Out-Null

    $config = @{ allowedUserSids = @($UserSid); limitOverrides = @{} } | ConvertTo-Json
    [IO.File]::WriteAllText((Join-Path $dataDir 'service.json'), $config, (New-Object Text.UTF8Encoding $false))

    $exe = Join-Path $installDir 'PcHeatMonitor.Service.exe'
    sc.exe create $serviceName binPath= "`"$exe`"" start= auto obj= LocalSystem DisplayName= "$displayName" | Out-Null
    sc.exe description $serviceName 'Reads hardware temperature sensors (read-only) for PC Heat Monitor. No network access.' | Out-Null
    sc.exe failure $serviceName reset= 86400 actions= restart/5000/restart/30000/none/0 | Out-Null
    Start-Service $serviceName
    Write-Host "Installed and started $serviceName"
    exit 0
} catch {
    Write-Host "ERROR: $_"
    exit 1
} finally {
    Stop-Transcript | Out-Null
}
