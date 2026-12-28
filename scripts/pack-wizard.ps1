#requires -Version 7.4
# Builds a local, unsigned machine installer. No installs, signing requests or uploads.
[CmdletBinding()]
param(
    [string]$Vpk = (Join-Path $PSScriptRoot '../artifacts/tools/vpk.exe'),
    [string]$OutputDirectory = (Join-Path $PSScriptRoot "../artifacts/wizard-$(Get-Date -Format yyyyMMdd-HHmmss)")
)

$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
$vpk = (Resolve-Path -LiteralPath $Vpk).Path
$out = (New-Item -ItemType Directory -Path $OutputDirectory).FullName
$work = Join-Path $out 'build'
$preview = Join-Path $out 'preview'
$unsigned = Join-Path $out 'unsigned'
$null = New-Item -ItemType Directory -Path $work,$preview,$unsigned

Push-Location (Join-Path $PSScriptRoot '..')
try {
    $version = ([xml](Get-Content 'src/Directory.Build.props' -Raw)).Project.PropertyGroup.Version
    $setup = 'src/OpenSynapse.Setup/OpenSynapse.Setup.csproj'
    $uninstall = 'src/OpenSynapse.Setup/Uninstall/OpenSynapseUninstall.csproj'
    $icon = 'src/OpenSynapse.App/Assets/OpenSynapse.ico'
    $payload = Join-Path $work 'payload'
    $packages = Join-Path $work 'packages'
    $msi = Join-Path $unsigned "OpenSynapse-$version-win-x64-unsigned.msi"
    $exe = Join-Path $unsigned "OpenSynapse-$version-win-x64-Setup-unsigned.exe"

    function Build-Wizard([string]$project, [string]$kind, [string[]]$extra = @()) {
        $name = [IO.Path]::GetFileNameWithoutExtension($project)
        $build = Join-Path $work "$name-$kind"
        dotnet build $project -c Release -t:Rebuild -o $build "-p:WizardBuild=$kind" `
            "-p:BaseIntermediateOutputPath=$build/obj/" -v quiet @extra
        if ($kind -eq 'Preview') { Copy-Item -LiteralPath "$build/$name.Preview.exe" -Destination $preview }
    }

    dotnet restore src/OpenSynapse.ChromaBroker/OpenSynapse.ChromaBroker.csproj -p:Platform=x64 -r win-x64 -v quiet
    dotnet publish src/OpenSynapse.App/OpenSynapse.App.csproj -c Release -p:Platform=x64 -r win-x64 `
        --self-contained true -o $payload -v quiet
    Build-Wizard $uninstall Machine
    Copy-Item -LiteralPath "$work/OpenSynapseUninstall-Machine/OpenSynapseUninstall.exe" -Destination $payload
    & $vpk pack --packId OpenSynapse --packVersion $version --packDir $payload --mainExe OpenSynapse.App.exe `
        --packTitle OpenSynapse --packAuthors A1mAssist --icon $icon --outputDir $packages `
        --channel win --runtime win-x64 --msi --instLocation PerMachine
    Copy-Item -LiteralPath "$packages/OpenSynapse-win.msi" -Destination $msi
    $patch = & "$PSScriptRoot/patch-msi-service.ps1" -MsiPath $msi -Wizard
    $product = $patch[-1].ProductCode
    if (!$product) { throw 'MSI patch verification did not return a ProductCode.' }

    Build-Wizard $setup Machine @("-p:PayloadFile=$msi", "-p:PayloadProductCode=$product")
    Copy-Item -LiteralPath "$work/OpenSynapse.Setup-Machine/OpenSynapse.Setup.exe" -Destination $exe
    $outer = [Reflection.Assembly]::Load([IO.File]::ReadAllBytes($exe))
    $inner = [Reflection.Assembly]::Load([IO.File]::ReadAllBytes("$payload/OpenSynapseUninstall.exe"))
    $stream = $outer.GetManifestResourceStream('Payload.setup')
    try {
        if ($inner.GetManifestResourceNames() -contains 'Payload.setup' -or !$stream -or $stream.Length -ne (Get-Item $msi).Length) {
            throw 'MSI payload missing from setup or present in slim uninstaller.'
        }
        $embedded = Join-Path $work 'embedded.msi'
        $file = [IO.File]::Create($embedded)
        try { $stream.CopyTo($file) } finally { $file.Dispose() }
    } finally { if ($stream) { $stream.Dispose() } }

    Build-Wizard $setup Preview
    Build-Wizard $uninstall Preview
    $review = Start-Process -FilePath "$preview/OpenSynapse.Setup.Preview.exe" -WindowStyle Hidden -PassThru -Wait `
        -ArgumentList '--qa', ('"' + $preview + '"'), ('"' + $embedded + '"'), $product
    if ($review.ExitCode -ne 0 -or (Get-Content "$preview/wizard.status" -Raw) -ne 'PASS') {
        throw "Wizard checks failed. See $preview/wizard.status."
    }
    Write-Host "Interactive previews (no system changes): $preview"
    Write-Host "Unsigned machine candidate (replaces the installed product): $exe"
} finally { Pop-Location }
