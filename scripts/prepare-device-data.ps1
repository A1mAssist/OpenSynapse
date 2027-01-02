#requires -Version 7.4
# Bootstrap the public catalog and repair known legacy policy errors without replacing local sources.
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $false
$root = Split-Path -Parent $PSScriptRoot
$target = Join-Path $root 'device-data'
$sources = @(
    'src/OpenSynapse.Windows/Devices/RazerCalibrationCatalogData.cs',
    'src/OpenSynapse.Windows/Lighting/RazerIot/RazerIotProtocol.cs',
    'src/OpenSynapse.Windows/Macros/RazerOnboardMacroProtocol.cs'
)
function Assert-ProtocolSources([string] $directory) {
    # Resource roots can be overridden. Compiled sources must come from this checkout.
    foreach ($file in ($sources + 'src/OpenSynapse.Windows/Protocols/RazerFeatureReport.cs')) {
        if (!(Test-Path -LiteralPath (Join-Path $directory $file) -PathType Leaf)) {
            throw "Incomplete device-data: missing $file. Supply a complete trusted checkout."
        }
    }
}

function Repair-LightingPolicy([string] $directory) {
    # The frozen baseline wrongly assigned frame-only dimming to hardware-brightness Basilisks.
    $lightingPath = Join-Path $directory 'src/OpenSynapse.Core/DevicePacks/TrustedHid/razer-lighting.json'
    $lighting = Get-Content -LiteralPath $lightingPath -Raw | ConvertFrom-Json
    $changed = $false
    foreach ($product in $lighting.products) {
        if ($product.softwareBrightness -eq $true -and $product.ids.Count -eq 6 -and
            @($product.ids | Where-Object { $_ -notin @('00AA', '00AB', '00CC', '00CD', '00D6', '00D7') }).Count -eq 0) {
            $product.PSObject.Properties.Remove('softwareBrightness')
            $changed = $true
        }
    }
    if ($changed) { $lighting | ConvertTo-Json -Depth 30 | Set-Content -LiteralPath $lightingPath -Encoding utf8 }

    # These model classes inherit get/set_brightness; the frozen export omitted inherited methods.
    foreach ($name in @('mice', 'keyboards', 'accessories')) {
        $path = Join-Path $directory "src/OpenSynapse.Windows/Devices/RazerHid/$name.json"
        $catalog = Get-Content -LiteralPath $path -Raw | ConvertFrom-Json -AsHashtable
        $changed = $false
        foreach ($device in $catalog.devices) {
            if ($device.productId -notin @('0044', '0045', '0215', '022B', '0C00', '0F07')) { continue }
            $methods = @($catalog.capabilitySets[$device.capabilitySet])
            $missing = @('get_brightness', 'set_brightness') | Where-Object { $_ -notin $methods }
            if (!$missing) { continue }
            $key = $device.capabilitySet + '-inherited-brightness'
            $catalog.capabilitySets[$key] = @($methods) + @($missing)
            $device.capabilitySet = $key
            $changed = $true
        }
        if ($changed) { $catalog | ConvertTo-Json -Depth 30 | Set-Content -LiteralPath $path -Encoding utf8 }
    }
}

if (Test-Path -LiteralPath $target) {
    Assert-ProtocolSources $target
    Repair-LightingPolicy $target
    Write-Host 'Device data: existing local sources; legacy lighting policy checked.'
    return
}

$baseline = 'f4be0a6f82635ff819a19af6fffd89f059d534c9'
$paths = $sources + @(
    'LICENSE',
    'src/OpenSynapse.Core/DevicePacks/TrustedHid',
    'src/OpenSynapse.Windows/Devices/Manifests',
    'src/OpenSynapse.Windows/Devices/RazerHid',
    'src/OpenSynapse.Windows/Devices/RazerDriverPackages.json',
    'src/OpenSynapse.Windows/Devices/RazerDualDongleCompatibility.json',
    'src/OpenSynapse.App/Assets/LightingLayouts',
    'src/OpenSynapse.App/Native/Razer/Mappings'
)
$protocols = 'src/OpenSynapse.Windows/Protocols/'
$paths += 'Razer', 'Blade', 'BlackShark', 'Leviathan', 'Viper' | ForEach-Object { "$protocols$_*.cs" }
$paths += 'BladeRecovery*', 'BladeMappingInputRuntime*', '*AudioMute*', 'BladeSoftwareModeCoordinator.cs', '*Qa*.cs' |
    ForEach-Object { ":(exclude)$protocols$_" }
git -C $root cat-file -e $baseline 2>$null
if ($LASTEXITCODE) {
    git -C $root fetch --no-tags --depth=1 origin $baseline
    if ($LASTEXITCODE) { throw 'Cannot fetch the public catalog. Supply a device-data checkout instead.' }
}
$zip = [IO.Path]::GetTempFileName()
try {
    git -C $root archive --format=zip --output=$zip $baseline -- @paths
    if ($LASTEXITCODE) { throw 'Cannot export the public device catalog.' }
    $staging = Join-Path $root ('.work/catalog-' + [guid]::NewGuid().ToString('N'))
    [IO.Compression.ZipFile]::ExtractToDirectory($zip, $staging)
    Assert-ProtocolSources $staging
    Repair-LightingPolicy $staging
    [IO.Directory]::Move($staging, $target)
    Write-Host "Device data: public baseline $baseline."
} finally { Remove-Item -LiteralPath $zip }
