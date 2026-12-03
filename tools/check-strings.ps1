# Finds hard-coded UI text in the WPF app and checks the ES/EN dictionaries.
# Fails (exit 1) when:
#   - a XAML attribute that shows text (Text, Content, Header, Title, ToolTip…) holds a literal with letters
#   - C# code assigns a literal with letters to a text property or MessageBox / toast text
#   - a key used in XAML ({l:Tr Key}) or code (Loc.T("Key") / Loc.Instance["Key"]) is missing from a dictionary
#   - the dictionaries don't have the same keys
# Allowed exceptions: put "i18n-ignore" in a comment on the same line.
#   powershell -ExecutionPolicy Bypass -File tools\check-strings.ps1

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$app = Join-Path $root 'src\Monitor.App'
$problems = New-Object System.Collections.Generic.List[string]

function Read-Dictionary([string]$lang) {
    $path = Join-Path $app "Localization\Strings.$lang.json"
    $json = Get-Content -Raw -Encoding UTF8 $path | ConvertFrom-Json
    return @($json.PSObject.Properties.Name)
}

$en = Read-Dictionary 'en'
$es = Read-Dictionary 'es'
foreach ($k in $en) { if ($es -notcontains $k) { $problems.Add("Strings.es.json is missing key '$k'") } }
foreach ($k in $es) { if ($en -notcontains $k) { $problems.Add("Strings.en.json is missing key '$k'") } }

$usedKeys = New-Object System.Collections.Generic.HashSet[string]
$textAttr = '\b(Text|Content|Header|Title|ToolTip|ToolTipText|Placeholder|Description)\s*=\s*"([^"{][^"]*)"'
$csLiteral = '(\.(Text|Content|Header|Title|ToolTip|ToolTipText)\s*=\s*\$?"[^"]*[A-Za-z][^"]*")|(MessageBox\.Show\(\s*\$?"[^"]*[A-Za-z])|(AddText\(\s*\$?"[^"]*[A-Za-z])'

Get-ChildItem $app -Recurse -Include *.xaml, *.cs | Where-Object { $_.FullName -notmatch '\\(bin|obj)\\' } | ForEach-Object {
    $file = $_
    $rel = $file.FullName.Substring($root.Length + 1)
    $lineNo = 0
    foreach ($line in Get-Content -Encoding UTF8 $file.FullName) {
        $lineNo++
        if ($line -match '^\s*(//|<!--)') { continue }   # comments and doc comments (examples live there)
        foreach ($m in [regex]::Matches($line, '\{l:Tr\s+([A-Za-z0-9_.]+)\}')) { [void]$usedKeys.Add($m.Groups[1].Value) }
        foreach ($m in [regex]::Matches($line, 'Loc\.(T\(|Instance\[)\s*"([A-Za-z0-9_.]+)"')) { [void]$usedKeys.Add($m.Groups[2].Value) }
        if ($line -match 'i18n-ignore') { continue }
        # Run.Text binds TwoWay by default: a binding to the (read-only) dictionary or a computed value must say
        # Mode=OneWay, or WPF throws at runtime (found in the installed-app test).
        if ($file.Extension -eq '.xaml' -and $line -match '(<Run[^>]*Text|Property="Text")[^>]*\{Binding' -and $line -notmatch 'Mode=OneWay') {
            $problems.Add("${rel}:${lineNo}: Run/Text binding without Mode=OneWay")
        }
        if ($file.Extension -eq '.xaml') {
            foreach ($m in [regex]::Matches($line, $textAttr)) {
                # Icon glyphs written as character codes (e.g. &#xE8E1;) aren't text.
                if ($m.Groups[2].Value -match '[A-Za-z]' -and $m.Groups[2].Value -notmatch '^(&#x?[0-9A-Fa-f]+;)+$') { $problems.Add("${rel}:${lineNo}: hard-coded $($m.Groups[1].Value)=""$($m.Groups[2].Value)""") }
            }
        } elseif ($line -match $csLiteral -and $line -notmatch '^\s*//') {
            $problems.Add("${rel}:${lineNo}: hard-coded UI text: $($line.Trim())")
        }
    }
}

foreach ($k in $usedKeys) {
    if ($en -notcontains $k) { $problems.Add("Key '$k' is used but missing from Strings.en.json") }
}
# Keys built at runtime (e.g. "Language.{lang}") are listed here so they don't look unused.
$dynamicPrefixes = @('Language.')
foreach ($k in $en) {
    if (-not $usedKeys.Contains($k) -and -not ($dynamicPrefixes | Where-Object { $k.StartsWith($_) })) {
        Write-Host "note: key '$k' is not used yet" -ForegroundColor DarkGray
    }
}

if ($problems.Count -gt 0) {
    $problems | ForEach-Object { Write-Host "ERROR $_" -ForegroundColor Red }
    Write-Host "$($problems.Count) problem(s)." -ForegroundColor Red
    exit 1
}
Write-Host "Strings OK: $($en.Count) keys in EN and ES, $($usedKeys.Count) used, no hard-coded UI text." -ForegroundColor Green
