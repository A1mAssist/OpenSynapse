#requires -Version 7.4
# Bootstrap clean clones from the last public catalog. Never update an existing data checkout.
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $false
$root = Split-Path -Parent $PSScriptRoot
$target = Join-Path $root 'device-data'
if (Test-Path -LiteralPath $target) {
    if (!(Test-Path -LiteralPath "$target/src/OpenSynapse.Windows/Protocols/RazerFeatureReport.cs")) {
        throw 'Existing device-data is incomplete. Move it aside or update the trusted source checkout.'
    }
    return
}

$baseline = 'f4be0a6f82635ff819a19af6fffd89f059d534c9'
$paths = @(
    'LICENSE',
    'src/OpenSynapse.Windows/Devices/RazerCalibrationCatalogData.cs',
    'src/OpenSynapse.Windows/Lighting/RazerIot/RazerIotProtocol.cs',
    'src/OpenSynapse.Windows/Macros/RazerOnboardMacroProtocol.cs',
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
    [IO.Directory]::Move($staging, $target)
} finally { Remove-Item -LiteralPath $zip }
