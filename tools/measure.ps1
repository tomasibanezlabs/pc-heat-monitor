# Measures the monitor's own cost: CPU (% of the whole machine) and memory of the service and the app.
#   powershell -ExecutionPolicy Bypass -File tools\measure.ps1 -Minutes 30
# Finds the processes by name: PcHeatMonitor (app), PcHeatMonitor.Service (installed service) or a
# "dotnet PcHeatMonitor.Service.dll" development run.
param([int]$Minutes = 30, [int]$IntervalSeconds = 10)

$ErrorActionPreference = 'Stop'
function Find-Targets {
    $t = @{}
    $app = Get-Process PcHeatMonitor -ErrorAction SilentlyContinue | Select-Object -First 1
    if ($app) { $t['app'] = $app.Id }
    $svc = Get-Process PcHeatMonitor.Service -ErrorAction SilentlyContinue | Select-Object -First 1
    if ($svc) { $t['service'] = $svc.Id }
    else {
        $dev = Get-CimInstance Win32_Process -Filter "Name='dotnet.exe'" | Where-Object { $_.CommandLine -match 'PcHeatMonitor\.Service' } | Select-Object -First 1
        if ($dev) { $t['service'] = [int]$dev.ProcessId }
    }
    return $t
}

$targets = Find-Targets
if ($targets.Count -eq 0) { throw 'Neither the app nor the service is running.' }
$cores = [Environment]::ProcessorCount
$start = @{}; $peak = @{}; $samples = @{}
foreach ($k in $targets.Keys) {
    $p = Get-Process -Id $targets[$k]
    $start[$k] = $p.TotalProcessorTime; $peak[$k] = 0; $samples[$k] = New-Object System.Collections.Generic.List[double]
}
$sw = [Diagnostics.Stopwatch]::StartNew()
while ($sw.Elapsed.TotalMinutes -lt $Minutes) {
    Start-Sleep -Seconds $IntervalSeconds
    foreach ($k in $targets.Keys) {
        $p = Get-Process -Id $targets[$k] -ErrorAction SilentlyContinue
        if (-not $p) { continue }
        $mb = $p.WorkingSet64 / 1MB
        $samples[$k].Add($mb); if ($mb -gt $peak[$k]) { $peak[$k] = $mb }
    }
}
"Measured $([math]::Round($sw.Elapsed.TotalMinutes,1)) min on $cores logical CPUs ($(Get-Date -Format 'yyyy-MM-dd HH:mm'))"
foreach ($k in $targets.Keys) {
    $p = Get-Process -Id $targets[$k] -ErrorAction SilentlyContinue
    if (-not $p) { "${k}: exited during the measurement"; continue }
    $cpu = ($p.TotalProcessorTime - $start[$k]).TotalMilliseconds / $sw.Elapsed.TotalMilliseconds / $cores * 100
    $avg = ($samples[$k] | Measure-Object -Average).Average
    "{0,-8} CPU {1:N2} % of machine | working set avg {2:N1} MB, peak {3:N1} MB, private now {4:N1} MB" -f $k, $cpu, $avg, $peak[$k], ($p.PrivateMemorySize64 / 1MB)
}
