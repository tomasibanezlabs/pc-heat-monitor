# Measures the monitor's own cost: CPU (% of the whole machine) and memory of the service and the app.
#   powershell -ExecutionPolicy Bypass -File tools\measure.ps1 -Minutes 30
# Soak (task 07): one CSV row per process every interval, and it keeps going if a process restarts:
#   powershell -ExecutionPolicy Bypass -File tools\measure.ps1 -Minutes 480 -IntervalSeconds 600 -LogCsv artifacts\soak.csv
# Finds the processes by name: PcHeatMonitor (app), PcHeatMonitor.Service (installed service) or a
# "dotnet PcHeatMonitor.Service.dll" development run.
param([int]$Minutes = 30, [int]$IntervalSeconds = 10, [string]$LogCsv)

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
if ($LogCsv) {
    New-Item -ItemType Directory -Force (Split-Path -Parent ([IO.Path]::GetFullPath($LogCsv))) | Out-Null
    'time,process,pid,cpu_percent_of_machine,working_set_mb,private_mb' | Set-Content -Encoding ASCII $LogCsv
}
$lastCpu = @{}; $lastAt = @{}
foreach ($k in $targets.Keys) { $lastCpu[$k] = $start[$k]; $lastAt[$k] = $sw.Elapsed }
while ($sw.Elapsed.TotalMinutes -lt $Minutes) {
    Start-Sleep -Seconds $IntervalSeconds
    # A restarted process (service restart, sleep/resume, app reopened) gets a new id: follow it.
    $now = Find-Targets
    foreach ($k in @($now.Keys)) {
        if ($targets[$k] -ne $now[$k]) {
            $targets[$k] = $now[$k]
            $p = Get-Process -Id $now[$k] -ErrorAction SilentlyContinue
            if ($p) { $start[$k] = $p.TotalProcessorTime; $lastCpu[$k] = $p.TotalProcessorTime; $lastAt[$k] = $sw.Elapsed }
            if (-not $samples.ContainsKey($k)) { $samples[$k] = New-Object System.Collections.Generic.List[double]; $peak[$k] = 0 }
            if ($LogCsv) { "$(Get-Date -Format s),$k,$($now[$k]),restarted,," | Add-Content -Encoding ASCII $LogCsv }
        }
    }
    foreach ($k in @($targets.Keys)) {
        $p = Get-Process -Id $targets[$k] -ErrorAction SilentlyContinue
        if (-not $p) { continue }
        $mb = $p.WorkingSet64 / 1MB
        $samples[$k].Add($mb); if ($mb -gt $peak[$k]) { $peak[$k] = $mb }
        if ($LogCsv) {
            $cpu = ($p.TotalProcessorTime - $lastCpu[$k]).TotalMilliseconds / ($sw.Elapsed - $lastAt[$k]).TotalMilliseconds / $cores * 100
            $lastCpu[$k] = $p.TotalProcessorTime; $lastAt[$k] = $sw.Elapsed
            $row = '{0},{1},{2},{3},{4},{5}' -f (Get-Date -Format s), $k, $p.Id, $cpu.ToString('0.000', [Globalization.CultureInfo]::InvariantCulture),
                ($mb).ToString('0.0', [Globalization.CultureInfo]::InvariantCulture), ($p.PrivateMemorySize64 / 1MB).ToString('0.0', [Globalization.CultureInfo]::InvariantCulture)
            $row | Add-Content -Encoding ASCII $LogCsv
        }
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
