# Structure check. Reports by default and fails on budget violations; -UpdateBudget rewrites .structure-budget.json.
param(
    [switch]$UpdateBudget,
    [string]$Root = (Split-Path -Parent $PSScriptRoot),
    [int]$NewFileLineLimit = 600,
    [int]$NewFilePublicMemberLimit = 100
)

$ErrorActionPreference = 'Stop'
$root = [IO.Path]::TrimEndingDirectorySeparator([IO.Path]::GetFullPath($Root))
$budgetPath = Join-Path $root '.structure-budget.json'
$DefaultGroupPatterns = @(
    'src/OpenSynapse.App/ViewModels/Shell/MainViewModel*.cs',
    'src/OpenSynapse.App/Workspaces/Telemetry/RefreshWorkspace*.cs',
    'src/OpenSynapse.App/Workspaces/Devices/RazerHidWorkspace*.cs',
    'src/OpenSynapse.App/ViewModels/Devices/Hid/RazerHidDeviceViewModel*.cs',
    'src/OpenSynapse.App/ViewModels/Devices/Audio/RazerHeadsetAudioViewModel*.cs',
    'src/OpenSynapse.App/ViewModels/Devices/Ble/RazerBleDeviceViewModel*.cs',
    'src/OpenSynapse.App/ViewModels/Devices/Gamepad/RazerGamepadViewModel*.cs',
    'src/OpenSynapse.App/Workspaces/Devices/UsbAccessoriesWorkspace*.cs',
    'src/OpenSynapse.App/Workspaces/Blade/BladeWorkspace*.cs',
    'src/OpenSynapse.App/ViewModels/Studio/LightingStudioViewModel*.cs',
    'src/OpenSynapse.App/Workspaces/Macros/MacroWorkspace*.cs',
    'src/OpenSynapse.App/Views/DevicesPage*.cs',
    'src/OpenSynapse.Windows/Devices/RazerHidDeviceService*.cs',
    'src/OpenSynapse.Windows/Devices/RazerHeadsetAudioService*.cs',
    'src/OpenSynapse.Windows/Devices/RazerHidProfileApplier*.cs',
    'src/OpenSynapse.Windows/Devices/RazerGamepadService*.cs'
)

$sourceRoots = @(Join-Path $root 'src')
$catalog = Join-Path $root 'device-data'
if (Test-Path "$catalog/src") { $sourceRoots += Join-Path $catalog 'src' }
$files = Get-ChildItem -LiteralPath $sourceRoots -Recurse -File |
    Where-Object { $_.Extension -in '.cs', '.xaml' } |
    Where-Object { $_.FullName -notmatch '[\\/](obj|bin|artifacts|\.work)[\\/]' } |
    ForEach-Object {
        $lines = Get-Content $_.FullName
        [pscustomobject]@{
            Path          = $_.FullName.Replace("$catalog\", '').Replace("$root\", '').Replace('\', '/')
            FullName      = $_.FullName
            Lines         = $lines.Count
            PublicMembers = @($lines | Where-Object { $_ -match '^    public\s' }).Count
        }
    }

$over = $files | Where-Object { $_.Lines -gt $NewFileLineLimit } | Sort-Object Lines -Descending

if ($UpdateBudget) {
    $budgeted = @($files | Where-Object {
        $_.Lines -gt $NewFileLineLimit -or
        ($_.Path.EndsWith('.cs', [StringComparison]::OrdinalIgnoreCase) -and
            $_.PublicMembers -gt $NewFilePublicMemberLimit)
    } | Sort-Object Path)
    $groupPatterns = [Collections.Generic.List[string]]::new()
    foreach ($pattern in $DefaultGroupPatterns) {
        if (-not ($groupPatterns | Where-Object { $_ -ieq $pattern })) {
            $groupPatterns.Add($pattern)
        }
    }
    if (Test-Path $budgetPath) {
        $existing = Get-Content $budgetPath -Raw | ConvertFrom-Json
        foreach ($group in @($existing.groups)) {
            if ($group.pattern -and -not ($groupPatterns | Where-Object { $_ -ieq $group.pattern })) {
                $groupPatterns.Add([string]$group.pattern)
            }
        }
    }
    $groups = @($groupPatterns | ForEach-Object {
        $pattern = $_
        $matched = @($files | Where-Object { $_.Path -clike $pattern })
        if ($matched.Count -eq 0) {
            throw "Group pattern matches no files: $pattern"
        }
        [ordered]@{
            pattern          = $pattern
            maxLines         = [int]($matched | Measure-Object Lines -Sum).Sum
            maxPublicMembers = [int]($matched | Measure-Object PublicMembers -Sum).Sum
        }
    })
    $budget = [ordered]@{
        newFileLineLimit        = $NewFileLineLimit
        newFilePublicMemberLimit = $NewFilePublicMemberLimit
        files                   = @($budgeted | ForEach-Object {
            $entry = [ordered]@{
                path     = $_.Path
                maxLines = [Math]::Max($_.Lines, $NewFileLineLimit)
            }
            if ($_.PublicMembers -gt $NewFilePublicMemberLimit) {
                $entry.maxPublicMembers = $_.PublicMembers
            }
            $entry
        })
        groups                  = $groups
    }
    $budget | ConvertTo-Json -Depth 5 | Set-Content -Path $budgetPath -Encoding utf8
    "Wrote $budgetPath ($($budget.files.Count) file entries, $($groups.Count) groups)"
    exit 0
}

if (-not (Test-Path $budgetPath)) {
    throw 'Missing .structure-budget.json. Run -UpdateBudget once first.'
}

$saved = Get-Content $budgetPath -Raw | ConvertFrom-Json
if (-not $PSBoundParameters.ContainsKey('NewFileLineLimit')) { $NewFileLineLimit = $saved.newFileLineLimit }
if (-not $PSBoundParameters.ContainsKey('NewFilePublicMemberLimit')) { $NewFilePublicMemberLimit = $saved.newFilePublicMemberLimit }
$failures = @()
foreach ($entry in $saved.files) {
    $actual = $files | Where-Object { $_.Path -ceq $entry.path }
    if (-not $actual) { $failures += "Stale budget entry: $($entry.path)"; continue }
    if ($actual.Lines -gt $entry.maxLines) { $failures += "$($entry.path) over budget: $($actual.Lines) > $($entry.maxLines)" }
}
foreach ($file in $files) {
    $entry = $saved.files | Where-Object { $_.path -ceq $file.Path }
    $lineLimit = if ($entry) { $entry.maxLines } else { $NewFileLineLimit }
    $publicLimit = if ($entry -and $null -ne $entry.maxPublicMembers) { $entry.maxPublicMembers } else { $NewFilePublicMemberLimit }
    if (-not $entry -and $file.Lines -gt $lineLimit) {
        $failures += "$($file.Path) new file over budget: $($file.Lines) > $lineLimit"
    }
    if ($file.Path.EndsWith('.cs', [StringComparison]::OrdinalIgnoreCase) -and $file.PublicMembers -gt $publicLimit) {
        $failures += "$($file.Path) public members over budget: $($file.PublicMembers) > $publicLimit"
    }
}
foreach ($group in $saved.groups) {
    $matched = @($files | Where-Object { $_.Path -clike $group.pattern })
    if ($matched.Count -eq 0) { $failures += "Stale group budget: $($group.pattern)"; continue }
    $lines = [int]($matched | Measure-Object Lines -Sum).Sum
    $members = [int]($matched | Measure-Object PublicMembers -Sum).Sum
    if ($null -ne $group.maxLines -and $lines -gt $group.maxLines) {
        $failures += "$($group.pattern) group lines over budget: $lines > $($group.maxLines)"
    }
    if ($null -ne $group.maxPublicMembers -and $members -gt $group.maxPublicMembers) {
        $failures += "$($group.pattern) group public members over budget: $members > $($group.maxPublicMembers)"
    }
}

# Keep the platform-independent Core library independent of Windows and UI code,
# and keep Windows from depending upward on the application layer.
foreach ($rule in @(
    [pscustomobject]@{
        Project = 'src/OpenSynapse.Core/OpenSynapse.Core.csproj'
        Pattern = 'OpenSynapse\.(Windows|App)'
        Label   = 'Core project reference'
    },
    [pscustomobject]@{
        Project = 'src/OpenSynapse.Windows/OpenSynapse.Windows.csproj'
        Pattern = 'OpenSynapse\.App'
        Label   = 'Windows project reference'
    }
)) {
    $projectPath = Join-Path $root $rule.Project
    if (-not (Test-Path $projectPath)) { continue }
    $projectText = Get-Content -LiteralPath $projectPath -Raw
    foreach ($match in [regex]::Matches($projectText, '<ProjectReference\s+Include="([^"]+)"')) {
        if ($match.Groups[1].Value -match $rule.Pattern) {
            $failures += "$($rule.Label) violates dependency direction: $($match.Groups[1].Value)"
        }
    }
}

foreach ($rule in @(
    [pscustomobject]@{
        Prefix  = 'src/OpenSynapse.Core'
        Pattern = '^using\s+(Microsoft\.UI|OpenSynapse\.Windows|OpenSynapse\.App)'
        Label   = 'Core source'
    },
    [pscustomobject]@{
        Prefix  = 'src/OpenSynapse.Windows'
        Pattern = '^using\s+OpenSynapse\.App'
        Label   = 'Windows source'
    }
)) {
    foreach ($file in @($files | Where-Object {
        $_.Path.EndsWith('.cs', [StringComparison]::OrdinalIgnoreCase) -and
        $_.Path -like "$($rule.Prefix)/*.cs"
    })) {
        $lineNumber = 0
        foreach ($line in Get-Content -LiteralPath $file.FullName) {
            $lineNumber++
            if ($line -match $rule.Pattern) {
                $failures += "$($rule.Label) dependency violation at $($file.Path):${lineNumber}: $line"
            }
        }
    }
}

"Files over $NewFileLineLimit lines: $($over.Count)"
$over | Select-Object -First 12 | ForEach-Object { '{0,6}  {1,4} public  {2}' -f $_.Lines, $_.PublicMembers, $_.Path }

if ($failures.Count -gt 0) {
    ''
    'Budget failures:'
    $failures | ForEach-Object { "  $_" }
    exit 1
}

'Structure budget: passed'
exit 0
