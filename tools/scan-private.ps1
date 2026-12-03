# "Nothing personal" scan (task 06): checks every file that would be published for user paths, personal
# names, emails, machine identifiers, secrets and large binaries. Prints findings; exit 1 if any.
#   powershell -ExecutionPolicy Bypass -File tools\scan-private.ps1 [-Files <list>] [-Exclude <regex>] [-History]
# -History also scans every committed version of every file (to decide whether a fresh history is needed).
# Patterns use \u escapes, never literal accents: Windows PowerShell 5.1 reads this file as ANSI.
# Allowed on purpose (author attribution): the public GitHub handle and portfolio address anywhere, and the
# author name "Tomas Ibanez" (no accents) only in files matching -AuthorFiles.
param([string[]]$Files, [string]$Exclude, [switch]$History,
      [string]$AuthorFiles = '^(LICENSE|README\.md|site/.*\.html|installer/.*\.iss)$')

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
Set-Location $root
if (-not $Files) { $Files = git ls-files }
if ($Exclude) { $Files = @($Files | Where-Object { $_ -notmatch $Exclude }) }

$patterns = [ordered]@{
    'user path'        = '(?i)C:\\Users\\(?!Public\b|Default\b)[A-Za-z0-9._-]+|/c/Users/(?!Public\b)[A-Za-z0-9._-]+'
    'personal name'    = '(?i)Tom[a\u00E1]s|Iba[n\u00F1]ez'
    # The Windows account name of whoever runs the scan (it's in their user folder paths and logs).
    'account name'     = '(?i)\b' + [regex]::Escape($env:USERNAME) + '\b'
    'email'            = '(?i)[A-Z0-9._%+-]+@(?!example\.|users\.noreply\.github\.com|anthropic\.com|pc-heat-monitor\.invalid)[A-Z0-9.-]+\.[A-Z]{2,}'
    'serial / MAC'     = '(?i)\b(serial|SerialNumber)\b\s*[:=]\s*\S{6,}|\b([0-9A-F]{2}[:-]){5}[0-9A-F]{2}\b'
    'secret / token'   = '(?i)(gh[pousr]_[A-Za-z0-9]{20,}|github_pat_[A-Za-z0-9_]{20,}|xox[abp]-|AKIA[0-9A-Z]{16}|-----BEGIN (RSA |EC )?PRIVATE KEY|api[_-]?key\s*[:=]\s*["''][^"'']{12,})'
    'machine name'     = [regex]::Escape($env:COMPUTERNAME)
}
$findings = New-Object System.Collections.Generic.List[string]
function Remove-Allowed([string]$text, [string]$file) {
    $text = $text -replace '(?i)tomasibanezlabs|tomas-ibanez-portfolio', '<public>'
    $file = $file -replace '\\', '/'
    if ($file -match $AuthorFiles) { $text = $text -creplace 'Tomas Ibanez', '<author>' }
    # This script has to spell out the name it looks for.
    if ($file -eq 'tools/scan-private.ps1') { $text = $text -replace '(?i)Tom[aá]s|Iba[nñ]ez', '<pattern>' }
    return $text
}

foreach ($f in $Files) {
    if (-not (Test-Path $f)) { continue }
    $size = (Get-Item $f).Length
    if ($size -gt 2MB) { $findings.Add(("{0,-15}  {1}  ({2:N1} MB)" -f 'large file', $f, ($size / 1MB))) }
    if ($f -match '\.(png|jpg|ico|exe|dll|db)$') { continue }
    $text = Remove-Allowed ([IO.File]::ReadAllText((Resolve-Path $f), [Text.Encoding]::UTF8)) $f
    foreach ($k in $patterns.Keys) {
        foreach ($m in [regex]::Matches($text, $patterns[$k])) {
            $line = ($text.Substring(0, $m.Index) -split "`n").Count
            $findings.Add(("{0,-15}  {1}:{2}  ""{3}""" -f $k, $f, $line, $m.Value))
        }
    }
}
if ($History) {
    foreach ($commit in git rev-list --all) {
        foreach ($f in (git ls-tree -r --name-only $commit | Where-Object { $_ -notmatch '\.(png|jpg|ico|exe|dll|db)$' })) {
            $text = Remove-Allowed ((git show "${commit}:$f" 2>$null) -join "`n") $f
            foreach ($k in $patterns.Keys) {
                if ([regex]::IsMatch($text, $patterns[$k])) { $findings.Add(("{0,-15}  history {1}  {2}" -f $k, $commit.Substring(0, 7), $f)) }
            }
        }
    }
}
$unique = @($findings | Sort-Object -Unique)
if ($unique.Count -eq 0) { Write-Host "Scan clean: $($Files.Count) files." -ForegroundColor Green; exit 0 }
$unique | ForEach-Object { Write-Host $_ }
Write-Host "$($unique.Count) finding(s) in $($Files.Count) files." -ForegroundColor Yellow
exit 1
