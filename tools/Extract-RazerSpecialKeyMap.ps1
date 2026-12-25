param(
    [string]$Root = (Join-Path $PSScriptRoot '..\artifacts\razer-mw-full-cdn'),
    [string]$Output = (Join-Path $PSScriptRoot '..\src\OpenSynapse.Windows\Devices\RazerHid\mapping-private-keys.json')
)

$ErrorActionPreference = 'Stop'
$Root = (Resolve-Path -LiteralPath $Root).Path

# Only labels whose mapping-page id is known. Anything else is left out on purpose.
$labelToMappingId = @{
    SensitivityStageUp         = 0x0B
    SensitivityStageDown       = 0x0C
    CycleUpProfile             = 0x0E
    SensitivityClutch          = 0x0F
    CycleUpSensitivityStages   = 0x60
    CycleDownSensitivityStages = 0x61
    ScrollModeSwitch           = 0x6A
}

# Bundles that carry only the DKM id and the private key code, without a
# buttonKey label, still pin these semantic and firmware mapping-page ids.
$inputIdToMapping = @{
    DKM_SB_01      = @{ Ids = @(0x0E, 0x50); Label = 'CycleUpProfile' }
    DKM_SB_02      = @{ Ids = @(0x0F, 0x51); Label = 'SensitivityClutch' }
    DKM_SB_03      = @{ Ids = @(0x60, 0x52); Label = 'CycleUpSensitivityStages' }
    DKM_M_106      = @{ Ids = @(0x6A, 0x54); Label = 'ScrollModeSwitch' }
    DKM_HYPERSHIFT = @{ Ids = @(0x59); Label = 'HyperShift' }
    DKM_AI_PROMPT  = @{ Ids = @(0xD2); Label = 'AI_Launcher' }
    DKM_FN         = @{ Ids = @(); Label = 'HyperShift' }
    DKM_SB_210     = @{ Ids = @(); Label = 'AI_Launcher' }
}

$definitions = Get-Content (Join-Path $Root 'device-definitions.json') -Raw | ConvertFrom-Json
$bundleDirs = @{}
Get-ChildItem (Join-Path $Root 'bundles') -Directory | ForEach-Object { $bundleDirs[$_.Name] = $_.FullName }
$bundleFiles = @{}
Get-ChildItem (Join-Path $Root 'bundles') -File -Recurse -Filter 'main.*.js' |
    ForEach-Object { $bundleFiles[$_.Name] = $_.FullName }

# Older bundles may lack the capability block used by device-definitions.json.
# The download catalog still identifies their PID/category and the actual bundle.
$catalogPath = Join-Path $Root 'catalog.json'
if (Test-Path -LiteralPath $catalogPath) {
    $known = @($definitions.productId)
    $catalog = Get-Content -LiteralPath $catalogPath -Raw | ConvertFrom-Json
    foreach ($device in $catalog.Results | Where-Object {
        $_.Status -eq 200 -and $_.Categories -contains 'mice' -and $_.Pid -notin $known
    }) {
        if (-not $bundleDirs.ContainsKey($device.Pid)) { continue }
        $bundles = @(Get-ChildItem -LiteralPath $bundleDirs[$device.Pid] -File -Filter 'main.*.js')
        if ($bundles.Count -ne 1) {
            throw "Expected one evidenced bundle for $($device.Pid), found $($bundles.Count)"
        }
        $definitions += [pscustomobject]@{
            productId = $device.Pid
            deviceName = $device.DeviceName
            category = 'mouse'
            bundle = $bundles[0].Name
            usb = @{ productPid = [Convert]::ToInt32($device.Pid, 16); donglePid = 0; blePid = 0 }
        }
    }
}

function Resolve-Bundle([object]$definition) {
    $productHex = $definition.productId.ToUpperInvariant()
    $productDec = [Convert]::ToInt32($definition.productId, 16)
    $usbHex = '{0:X4}' -f [int]$definition.usb.productPid
    foreach ($name in @($productHex, $usbHex, [string]$productDec, [string][int]$definition.usb.productPid)) {
        if ($name -and $bundleDirs.ContainsKey($name)) {
            $path = Join-Path $bundleDirs[$name] $definition.bundle
            if (Test-Path -LiteralPath $path) { return $path }
        }
    }

    if ($bundleFiles.ContainsKey($definition.bundle)) { return $bundleFiles[$definition.bundle] }
    return $null
}

$result = [ordered]@{}
foreach ($definition in $definitions | Where-Object { $_.category -eq 'mouse' -and $_.bundle }) {
    $bundlePath = Resolve-Bundle $definition
    if (-not $bundlePath) {
        Write-Warning "NO_EVIDENCE $($definition.productId) $($definition.deviceName): $($definition.bundle)"
        continue
    }

    $text = Get-Content -LiteralPath $bundlePath -Raw
    $keys = [ordered]@{}
    foreach ($match in [regex]::Matches($text, '\{inputID:"([^"]+)",buttonKey:"([^"]+)",key:(\d+)\}')) {
        $label = $match.Groups[2].Value
        if (-not $labelToMappingId.ContainsKey($label)) { continue }
        $id = [int]$labelToMappingId[$label]
        $code = [int]$match.Groups[3].Value
        if ($code -lt 0 -or $code -gt 255) {
            throw "Key code $code is outside one byte for $($definition.productId) $label"
        }
        $keys[('{0:X2}' -f $id)] = [ordered]@{ code = $code; label = $label }
    }
    foreach ($match in [regex]::Matches($text, '\{inputID:"(DKM_[A-Z0-9_]+)"[^}]*key:(\d+)[^}]*\}')) {
        $inputId = $match.Groups[1].Value
        $mapping = $inputIdToMapping[$inputId]
        if (-not $mapping) { continue }
        $code = [int]$match.Groups[2].Value
        if ($code -lt 0 -or $code -gt 255) {
            throw "Key code $code is outside one byte for $($definition.productId) $inputId"
        }
        # Join the physical button to its report code by inputID, not the assigned action.
        $ids = $mapping.Ids
        if ($definition.productId -in '00B9', '00D3', '00E2', '00EB') {
            $firmware = [regex]::Match($text, '\{fwID:(\d+),inputID:"' + $inputId + '",inputType:"DKMInput"')
            if ($firmware.Success) { $ids += [byte]$firmware.Groups[1].Value }
        }
        foreach ($id in $ids) {
            $keyId = '{0:X2}' -f [int]$id
            if ($keys.Contains($keyId)) {
                if ($keys[$keyId].code -ne $code) { throw "Conflicting key $keyId for $($definition.productId)" }
                continue
            }
            $keys[$keyId] = [ordered]@{ code = $code; label = $mapping.Label }
        }
    }
    if ($definition.productId -eq '00B4') {
        # Naga V2 HyperSpeed's tilt is a private-key report (fwID 52/53),
        # not a standard WM_MOUSEHWHEEL once the firmware is in driver mode.
        # RepeatScrollLeft/Right are the same input's turbo ids (104/105).
        $keys['34'] = [ordered]@{ code = 52; label = 'ScrollLeft'; aliases = @(104) }
        $keys['35'] = [ordered]@{ code = 53; label = 'ScrollRight'; aliases = @(105) }
    }

    if ($keys.Count -eq 0) { continue }

    $source = [IO.Path]::GetRelativePath((Join-Path $Root 'bundles'), $bundlePath) -replace '\\', '/'
    $aliases = @($definition.productId, ('{0:X4}' -f [int]$definition.usb.productPid))
    if ([int]$definition.usb.donglePid -ne 0) {
        $aliases += '{0:X4}' -f [int]$definition.usb.donglePid
    }
    if ([int]$definition.usb.blePid -ne 0) {
        $aliases += '{0:X4}' -f [int]$definition.usb.blePid
    }

    $entry = [ordered]@{
        source     = $source
        catalogPid = $definition.productId
        keys       = $keys
    }
    foreach ($alias in ($aliases | Select-Object -Unique)) {
        if ($result.Contains($alias)) {
            if ($alias -ceq $definition.productId) {
                $result[$alias] = $entry
                continue
            }
            $existing = $result[$alias]
            if ($existing.catalogPid -eq $definition.productId) { continue }
            if (($existing.keys | ConvertTo-Json -Compress) -eq ($keys | ConvertTo-Json -Compress)) { continue }
            Write-Warning "Conflicting private-key entry for $alias; keeping $($existing.catalogPid)"
            continue
        }
        $result[$alias] = $entry
    }
}

function Assert-Key([string]$productId, [string]$mappingId, [int]$code) {
    if (-not $result.Contains($productId) -or
        -not $result[$productId].keys.Contains($mappingId) -or
        $result[$productId].keys[$mappingId].code -ne $code) {
        throw "Expected $productId mapping $mappingId -> $code"
    }
}

Assert-Key '009C' '0B' 32
Assert-Key '009C' '0C' 33
Assert-Key '00CD' '0E' 80
Assert-Key '00CD' '0F' 81
Assert-Key '00C1' '60' 82
Assert-Key '00BF' '60' 82
Assert-Key '00AB' '60' 82
Assert-Key '00AB' '6A' 84
Assert-Key '00B4' '34' 52
Assert-Key '00B4' '35' 53
foreach ($basiliskPid in @('0099', '00CB', '00AA', '00AB', '00AC', '00CC', '00CD', '00CE', '00D6', '00D7', '00D8')) {
    Assert-Key $basiliskPid '60' 82
    Assert-Key $basiliskPid '52' 82
    Assert-Key $basiliskPid '6A' 84
    Assert-Key $basiliskPid '54' 84
}
Assert-Key 'B00A' '52' 82
Assert-Key '00B9' '39' 89
Assert-Key '00D3' '80' 210
foreach ($pidAlias in '00E2', '00E3', '00E4', '00EB', '00EA', '00EC') {
    Assert-Key $pidAlias '39' 89
    Assert-Key $pidAlias '59' 89
    Assert-Key $pidAlias '80' 210
    Assert-Key $pidAlias 'D2' 210
}

$json = $result | ConvertTo-Json -Depth 6
Set-Content -LiteralPath $Output -Value $json -Encoding utf8
Write-Host "Wrote $($result.Count) products to $Output"
