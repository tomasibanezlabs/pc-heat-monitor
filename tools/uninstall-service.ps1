# Removes the development install of the sensor service (one UAC prompt).
#   powershell -ExecutionPolicy Bypass -File tools\uninstall-service.ps1 [-RemoveData]
param([switch]$RemoveData, [switch]$Elevated)

$ErrorActionPreference = 'Stop'
$serviceName = 'PcHeatMonitor'

if (-not $Elevated) {
    $args = @('-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', "`"$PSCommandPath`"", '-Elevated')
    if ($RemoveData) { $args += '-RemoveData' }
    $p = Start-Process powershell -Verb RunAs -Wait -PassThru -ArgumentList $args
    if ($p.ExitCode -ne 0) { throw "Uninstall failed (exit $($p.ExitCode))" }
    if (Get-Service $serviceName -ErrorAction SilentlyContinue) { throw 'Service still present' }
    Write-Host 'Service removed.'
    return
}

if (Get-Service $serviceName -ErrorAction SilentlyContinue) {
    Stop-Service $serviceName -Force -ErrorAction SilentlyContinue
    sc.exe delete $serviceName | Out-Null
    Start-Sleep -Seconds 2
}
Remove-Item -Recurse -Force (Join-Path $env:ProgramFiles 'PcHeatMonitor\Service') -ErrorAction SilentlyContinue
if ($RemoveData) { Remove-Item -Recurse -Force (Join-Path $env:ProgramData 'PcHeatMonitor') -ErrorAction SilentlyContinue }
exit 0
