# Runs the task 01 sensor spike as administrator (one UAC prompt).
# Writes docs/internal/sensor-dump.txt (gitignored).
#   powershell -ExecutionPolicy Bypass -File tools\run-spike.ps1            # 30 s dump + 5 min cost measurement
#   powershell -ExecutionPolicy Bypass -File tools\run-spike.ps1 -MeasureMinutes 0
param([int]$Seconds = 30, [int]$MeasureMinutes = 5)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$dotnet = (Get-Command dotnet -ErrorAction SilentlyContinue).Source
if (Test-Path "$env:USERPROFILE\.dotnet\dotnet.exe") { $dotnet = "$env:USERPROFILE\.dotnet\dotnet.exe" }

& $dotnet build "$root\tools\SensorSpike\SensorSpike.csproj" -c Release -v quiet
if ($LASTEXITCODE -ne 0) { throw "Build failed" }
# Run the .dll through the same dotnet that built it (the SDK may live in the user profile).
$dll = "$root\tools\SensorSpike\bin\Release\net10.0-windows\SensorSpike.dll"
$out = "$root\docs\internal\sensor-dump.txt"

$isAdmin = ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
if ($isAdmin) {
    & $dotnet $dll --seconds $Seconds --measure-minutes $MeasureMinutes --out $out
} else {
    Write-Host "Asking for administrator rights (UAC) to read CPU temperatures..."
    $argList = "`"$dll`" --seconds $Seconds --measure-minutes $MeasureMinutes --out `"$out`""
    Start-Process -FilePath $dotnet -ArgumentList $argList -Verb RunAs -Wait
}
Write-Host "Done. Results: $out"
