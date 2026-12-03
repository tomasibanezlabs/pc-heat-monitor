# Builds the installer: publishes the app + service (self-contained, win-x64) into ONE folder (one copy of the .NET
# runtime), then compiles installer\PcHeatMonitor.iss with the pinned Inno Setup from NuGet.
# Output: artifacts\installer\PC-Heat-Monitor-Setup-<version>.exe and PC-Heat-Monitor-Setup.exe (stable name).
#   powershell -ExecutionPolicy Bypass -File tools\build-installer.ps1
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$dotnet = (Get-Command dotnet -ErrorAction SilentlyContinue).Source
if (Test-Path "$env:USERPROFILE\.dotnet\dotnet.exe") { $dotnet = "$env:USERPROFILE\.dotnet\dotnet.exe" }

# Single source of truth for name / version / repository URL.
[xml]$props = Get-Content (Join-Path $root 'Directory.Build.props')
$pg = $props.Project.PropertyGroup | Where-Object { $_.Version } | Select-Object -First 1
$version = $pg.Version; $name = $pg.Product; $repo = $pg.RepositoryUrl
$pawn = $props.Project.PropertyGroup | Where-Object { $_.PawnIOVersion } | Select-Object -First 1
if (-not $pawn) { throw 'PawnIOVersion missing from Directory.Build.props' }
Write-Host "Building $name $version"

$publish = Join-Path $root 'artifacts\publish\bin'
if (Test-Path $publish) { Remove-Item $publish -Recurse -Force }
foreach ($proj in 'src\Monitor.Service\Monitor.Service.csproj', 'src\Monitor.App\Monitor.App.csproj') {
    & $dotnet publish (Join-Path $root $proj) -c Release -r win-x64 --self-contained -o $publish -v quiet -p:DebugType=none
    if ($LASTEXITCODE -ne 0) { throw "Publish failed: $proj" }
}

& $dotnet restore (Join-Path $root 'installer\InstallerTools.csproj') -v quiet
$iscc = ((& $dotnet msbuild (Join-Path $root 'installer\InstallerTools.csproj') -t:PrintIscc -nologo) | Select-String 'ISCC=').Line.Trim() -replace '^ISCC=', ''
if (-not (Test-Path $iscc)) { throw "Inno Setup compiler not found: $iscc" }

& $iscc /Q "/DAppVersion=$version" "/DAppVersionNumeric=$($version -replace '-.*$', '')" "/DAppName=$name" "/DRepoUrl=$repo" "/DPawnIOVersion=$($pawn.PawnIOVersion)" "/DPublishDir=$publish" (Join-Path $root 'installer\PcHeatMonitor.iss')
if ($LASTEXITCODE -ne 0) { throw 'Inno Setup failed' }

$out = Join-Path $root 'artifacts\installer'
$versioned = Join-Path $out "PC-Heat-Monitor-Setup-$version.exe"
Copy-Item $versioned (Join-Path $out 'PC-Heat-Monitor-Setup.exe') -Force
$size = (Get-Item $versioned).Length / 1MB
$publishSize = (Get-ChildItem $publish -Recurse | Measure-Object Length -Sum).Sum / 1MB
Write-Host ("Installer: {0} ({1:N1} MB; installed size {2:N0} MB)" -f $versioned, $size, $publishSize)
