#requires -Version 7.4
# Local builds run straight through. CI pauses at each signing boundary and consumes only the signed result.
[CmdletBinding()]
param(
    [string]$Vpk = (Join-Path $PSScriptRoot '../artifacts/tools/vpk.exe'),
    [string]$OutputDirectory = (Join-Path $PSScriptRoot "../artifacts/test-packages/wizard-$(Get-Date -Format yyyyMMdd-HHmmss)"),
    [ValidateSet('Local','Payload','Msi','Setup','Finalize')][string]$Stage = 'Local',
    [switch]$IncludeReleaseAssets
)

$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
$ci = $Stage -ne 'Local'
if ($ci -and (!$PSBoundParameters.ContainsKey('OutputDirectory') -or $env:SIGNPATH_POLICY -notin 'test-signing','release-signing')) {
    throw 'Signing stages need a shared output directory and a valid SIGNPATH_POLICY.'
}
if ($Stage -in 'Local','Msi') { $vpk = (Resolve-Path -LiteralPath $Vpk).Path }
$out = if ($Stage -in 'Local','Payload') { (New-Item -ItemType Directory -Path $OutputDirectory).FullName }
       else { (Resolve-Path -LiteralPath $OutputDirectory).Path }
$work = Join-Path $out 'build'
$preview = Join-Path $out 'preview'
$packages = Join-Path $work 'packages'
$inputs = if ($ci) { Join-Path $out 'signed' } else { $work }

function Assert-Signed([string]$path) {
    $sig = Get-AuthenticodeSignature -LiteralPath $path
    if (!$sig.SignerCertificate -or $sig.SignerCertificate.Subject -notmatch '(OpenSynapse \[OSS\]|SignPath Foundation)' -or
        $sig.Status -notin 'Valid','NotTrusted','UnknownError') {
        throw "Missing or unexpected signature: $path ($($sig.Status))."
    }
    if ($env:SIGNPATH_POLICY -eq 'release-signing' -and ($sig.Status -ne 'Valid' -or !$sig.TimeStamperCertificate -or
        $sig.SignerCertificate.Subject -notmatch '(^|,\s*)CN=SignPath Foundation(,|$)')) {
        throw "$path needs a trusted SignPath Foundation signature and timestamp."
    }
}

function Assert-Payload([string]$folder, [switch]$Signed) {
    foreach ($name in 'OpenSynapse.App.exe','OpenSynapse.App.dll','OpenSynapse.Core.dll','OpenSynapse.Windows.dll',
        'OpenSynapse.ChromaSdk.Protocol.dll','OpenSynapse.ChromaBroker.exe','OpenSynapse.ChromaBroker.dll',
        'OpenSynapse.RecoveryHost.exe','OpenSynapse.RecoveryHost.dll','OpenSynapse.ThxHelper.exe',
        'OpenSynapse.ThxHelper.dll','OpenSynapse.XtuHelper.exe','OpenSynapseUninstall.exe') {
        $file = Get-Item -LiteralPath (Join-Path $folder $name)
        if ($file.VersionInfo.FileVersion -ne $props.FileVersion) { throw "Unexpected $name version: $($file.VersionInfo.FileVersion)" }
        if ($Signed) { Assert-Signed $file.FullName }
    }
    $slim = [Reflection.Assembly]::Load([IO.File]::ReadAllBytes("$folder/OpenSynapseUninstall.exe"))
    if ($slim.GetName().Name -ne 'OpenSynapseUninstall' -or $slim.GetManifestResourceNames() -contains 'Payload.setup') {
        throw 'The payload needs the slim, non-preview uninstaller.'
    }
}

function Copy-ReleaseAssets([string]$destination) {
    $feed = Get-Content -LiteralPath "$packages/releases.win.json" -Raw | ConvertFrom-Json
    $full = @($feed.Assets | Where-Object Type -eq 'Full')
    if ($full.Count -ne 1 -or $full[0].FileName -cne "OpenSynapse-$version-full.nupkg") { throw 'Unexpected full update package.' }
    $nupkg = Join-Path $packages $full[0].FileName
    if ((Get-FileHash -LiteralPath $nupkg -Algorithm SHA256).Hash -ne $full[0].SHA256) { throw 'Update feed hash mismatch.' }
    $archive = [IO.Compression.ZipFile]::OpenRead($nupkg)
    try {
        foreach ($name in 'OpenSynapse.App.exe','OpenSynapseUninstall.exe') {
            $entry = $archive.GetEntry("lib/app/$name")
            if (!$entry) { throw "The update would remove $name." }
            $file = Join-Path $work $name
            [IO.Compression.ZipFileExtensions]::ExtractToFile($entry, $file)
            if ($ci) { Assert-Signed $file }
        }
    } finally { $archive.Dispose() }
    Copy-Item -LiteralPath "$packages/OpenSynapse-win-Portable.zip" -Destination "$destination/OpenSynapse-$version-win-Portable.zip"
    foreach ($name in 'RELEASES','releases.win.json','assets.win.json',$full[0].FileName) {
        Copy-Item -LiteralPath (Join-Path $packages $name) -Destination $destination
    }
}

Push-Location (Join-Path $PSScriptRoot '..')
try {
    $props = ([xml](Get-Content 'src/Directory.Build.props' -Raw)).Project.PropertyGroup
    $version = $props.Version
    if ($version -notmatch '^\d+\.\d+\.\d+(-[\w.-]+)?$' -or ([version]$props.AssemblyVersion).ToString(3) -ne ($version -split '-')[0]) {
        throw 'Version and AssemblyVersion must identify the same release.'
    }
    $setup = 'src/OpenSynapse.Setup/OpenSynapse.Setup.csproj'
    $uninstall = 'src/OpenSynapse.Setup/Uninstall/OpenSynapseUninstall.csproj'
    $icon = 'src/OpenSynapse.App/Assets/OpenSynapse.ico'
    $payload = Join-Path $inputs 'payload'
    $base = "OpenSynapse-$version-win-x64-Setup"
    $msi = Join-Path $inputs "msi/$base.msi"
    $exe = Join-Path $inputs "setup/$base.exe"

    function Build-Wizard([string]$project, [string]$kind, [string[]]$extra = @()) {
        $name = [IO.Path]::GetFileNameWithoutExtension($project)
        $build = Join-Path $work "$name-$kind"
        dotnet build $project -c Release -t:Rebuild -o $build "-p:WizardBuild=$kind" `
            "-p:BaseIntermediateOutputPath=$build/obj/" -v quiet @extra
        if ($kind -eq 'Preview') { Copy-Item -LiteralPath "$build/$name.Preview.exe" -Destination $preview }
    }

    if ($Stage -in 'Local','Payload') {
        dotnet restore src/OpenSynapse.ChromaBroker/OpenSynapse.ChromaBroker.csproj -p:Platform=x64 -r win-x64 -v quiet
        dotnet publish src/OpenSynapse.App/OpenSynapse.App.csproj -c Release -p:Platform=x64 -r win-x64 `
            --self-contained true -o "$work/payload" -v quiet
        Build-Wizard $uninstall Machine
        Copy-Item -LiteralPath "$work/OpenSynapseUninstall-Machine/OpenSynapseUninstall.exe" -Destination "$work/payload"
        Assert-Payload "$work/payload"
        if ($ci) { return }
    }
    if ($Stage -in 'Local','Msi') {
        if ($ci) { Assert-Payload $payload -Signed }
        & $vpk pack --packId OpenSynapse --packVersion $version --packDir $payload --mainExe OpenSynapse.App.exe `
            --packTitle OpenSynapse --packAuthors A1mAssist --icon $icon --outputDir $packages `
            --channel win --runtime win-x64 --msi --instLocation PerMachine
        $null = New-Item -ItemType Directory -Path "$work/msi"
        $patched = "$work/msi/$base.msi"
        Copy-Item -LiteralPath "$packages/OpenSynapse-win.msi" -Destination $patched
        $patch = & "$PSScriptRoot/patch-msi-service.ps1" -MsiPath $patched -Wizard
        $product = $patch[-1].ProductCode
        if (!$product) { throw 'MSI patch verification did not return a ProductCode.' }
        Set-Content -LiteralPath "$work/product-code.txt" -Value $product -NoNewline
        if ($ci) { return }
    }
    $product = Get-Content -LiteralPath "$work/product-code.txt" -Raw
    if ($Stage -in 'Local','Setup') {
        if ($ci) { Assert-Signed $msi }
        Build-Wizard $setup Machine @("-p:PayloadFile=$msi", "-p:PayloadProductCode=$product")
        $null = New-Item -ItemType Directory -Path "$work/setup"
        Copy-Item -LiteralPath "$work/OpenSynapse.Setup-Machine/OpenSynapse.Setup.exe" -Destination "$work/setup/$base.exe"
        if ($ci) { return }
    }

    # Check the actual outer executable after signing, not a parallel, unsigned rebuild.
    if ($ci) { Assert-Signed $exe }
    $outer = [Reflection.Assembly]::Load([IO.File]::ReadAllBytes($exe))
    $metadata = $outer.GetCustomAttributesData() | Where-Object {
        $_.AttributeType.Name -eq 'AssemblyMetadataAttribute' -and $_.ConstructorArguments[0].Value -eq 'ProductCode'
    }
    if ($outer.GetName().Name -ne 'OpenSynapse.Setup' -or $metadata.ConstructorArguments[1].Value -ne $product) {
        throw 'Installer does not identify this MSI.'
    }
    $stream = $outer.GetManifestResourceStream('Payload.setup')
    if (!$stream) { throw 'Installer is missing the MSI.' }
    try {
        $bytes = [byte[]]::new($stream.Length)
        $stream.ReadExactly($bytes, 0, $bytes.Length)
        if (![Linq.Enumerable]::SequenceEqual[byte]($bytes, [IO.File]::ReadAllBytes($msi))) {
            throw 'Installer does not contain the exact verified MSI.'
        }
    } finally { $stream.Dispose() }

    $null = New-Item -ItemType Directory -Path $preview
    $privateReview = !$ci -and (Test-Path 'tests/PrivateQa/OpenSynapse.Setup/Wizard.Review.cs')
    Build-Wizard $setup Preview @("-p:OpenSynapsePrivateQa=$privateReview")
    Build-Wizard $uninstall Preview
    $arguments = if ($privateReview) { '--qa', ('"' + $preview + '"') } else { '--verify-msi' }
    $review = Start-Process -FilePath "$preview/OpenSynapse.Setup.Preview.exe" -WindowStyle Hidden -PassThru -Wait `
        -ArgumentList (@($arguments) + @(('"' + $msi + '"'), $product))
    if ($review.ExitCode -ne 0 -or ($privateReview -and (Get-Content "$preview/wizard.status" -Raw) -ne 'PASS')) {
        throw "Installer verification failed (exit $($review.ExitCode))."
    }
    $destination = if ($ci) { "$out/final" } else { "$out/unsigned" }
    $null = New-Item -ItemType Directory -Path $destination
    if ($ci -or $IncludeReleaseAssets) { Copy-ReleaseAssets $destination }
    Copy-Item -LiteralPath $exe -Destination $destination
    Write-Host "Interactive previews (no system changes): $preview"
    Write-Host "Machine installer: $destination/$base.exe"
} finally { Pop-Location }
