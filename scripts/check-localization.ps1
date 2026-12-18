# Validates resource-key parity across locales and static resource references
# from XAML and AppStrings calls. Fixture strings in QA code and comments are not
# treated as user-facing copy.
param(
    [string]$Root = (Split-Path -Parent $PSScriptRoot)
)

$ErrorActionPreference = 'Stop'
$root = [IO.Path]::TrimEndingDirectorySeparator([IO.Path]::GetFullPath($Root))
$stringsRoot = Join-Path $root 'src/OpenSynapse.App/Strings'
$failures = [Collections.Generic.List[string]]::new()
$rawSets = @{}
$baseSets = @{}

$localeDirs = @(Get-ChildItem -LiteralPath $stringsRoot -Directory | Sort-Object Name)
if ($localeDirs.Count -lt 2) {
    throw "Expected at least two locale directories under $stringsRoot."
}

foreach ($localeDir in $localeDirs) {
    $resourcePath = Join-Path $localeDir.FullName 'Resources.resw'
    if (-not (Test-Path -LiteralPath $resourcePath)) {
        $failures.Add("$($localeDir.Name): missing Resources.resw")
        continue
    }

    [xml]$xml = Get-Content -LiteralPath $resourcePath -Raw
    $raw = [Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
    $bases = [Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
    foreach ($data in @($xml.root.data)) {
        $name = [string]$data.name
        if ([string]::IsNullOrWhiteSpace($name)) { continue }
        $raw.Add($name) | Out-Null
        $split = $name.IndexOfAny([char[]]@('.', '/'))
        $base = if ($split -gt 0) { $name.Substring(0, $split) } else { $name }
        $bases.Add($base) | Out-Null
    }
    $rawSets[$localeDir.Name] = $raw
    $baseSets[$localeDir.Name] = $bases
}

if ($failures.Count -gt 0) {
    $failures | ForEach-Object { $_ }
    exit 1
}

if (-not $rawSets.ContainsKey('en-US') -or -not $rawSets.ContainsKey('zh-CN')) {
    throw 'Both en-US and zh-CN Resources.resw files are required.'
}

# en-US and zh-CN are the complete source locales. Other satellite cultures may
# intentionally cover only a subset and fall back to en-US at runtime.
$sourceCultures = @('en-US', 'zh-CN')
$referenceRaw = $rawSets['en-US']
$zhRaw = $rawSets['zh-CN']
$missing = @($referenceRaw | Where-Object { -not $zhRaw.Contains($_) })
$extra = @($zhRaw | Where-Object { -not $referenceRaw.Contains($_) })
if ($missing.Count -gt 0) {
    $sample = ($missing | Sort-Object | Select-Object -First 5) -join ', '
    $failures.Add("zh-CN: missing $($missing.Count) keys present in en-US ($sample)")
}
if ($extra.Count -gt 0) {
    $sample = ($extra | Sort-Object | Select-Object -First 5) -join ', '
    $failures.Add("zh-CN: has $($extra.Count) keys absent from en-US ($sample)")
}

function Test-XamlResourceKey([string]$key, [string]$site) {
    foreach ($culture in $sourceCultures) {
        if (-not $baseSets[$culture].Contains($key)) {
            $failures.Add("${site}: Localized.Uid '$key' is missing from $culture")
        }
    }
}

function Test-TextResourceKey([string]$key, [string]$site) {
    $base = $key.Split([char[]]@('.', '/'), 2)[0]
    foreach ($culture in $sourceCultures) {
        if (-not $baseSets[$culture].Contains($base)) {
            $failures.Add("${site}: AppStrings key '$key' is missing from $culture")
        }
    }
}

$sourceFiles = @(Get-ChildItem (Join-Path $root 'src') -Recurse -File -Include *.cs, *.xaml |
    Where-Object { $_.FullName -notmatch '\\obj\\|\\bin\\|\\artifacts\\' })

foreach ($file in $sourceFiles) {
    $relative = $file.FullName.Replace("$root\", '').Replace('\', '/')
    $text = Get-Content -LiteralPath $file.FullName -Raw
    if ($file.Extension -ieq '.xaml') {
        foreach ($match in [regex]::Matches($text, 'local:Localized\.Uid="([^"]+)"')) {
            Test-XamlResourceKey $match.Groups[1].Value "${relative}:$(([regex]::Matches($text.Substring(0, $match.Index), "`n")).Count + 1)"
        }
        continue
    }

    foreach ($match in [regex]::Matches(
        $text,
        'AppStrings\.(?:Text|FormatText)\(\s*"([^"]+)"\s*(?:\)|,)',
        [Text.RegularExpressions.RegexOptions]::Singleline)) {
        $line = ([regex]::Matches($text.Substring(0, $match.Index), "`n")).Count + 1
        Test-TextResourceKey $match.Groups[1].Value "${relative}:${line}"
    }
}

if ($failures.Count -gt 0) {
    $failures | ForEach-Object { $_ }
    exit 1
}

"Localization check: passed ($($rawSets.Count) locales, $($referenceRaw.Count) keys)"
exit 0
