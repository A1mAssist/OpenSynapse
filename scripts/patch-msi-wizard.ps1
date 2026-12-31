# Run via patch-msi-service.ps1 -Wizard, before signing. Reopen read-only to check the committed MSI.
[CmdletBinding()]
param([Parameter(Mandatory)][string]$MsiPath)

$ErrorActionPreference = 'Stop'
$path = (Resolve-Path -LiteralPath $MsiPath).Path
$installer = New-Object -ComObject WindowsInstaller.Installer
$arp = 'Software\Microsoft\Windows\CurrentVersion\Uninstall\MSI:OpenSynapse'
$uninstall = '"[INSTALLFOLDER]current\OpenSynapseUninstall.exe"'
$shortcut = 'DESKTOPSHORTCUT="1"'

function Release-Com($value) {
    if ($null -ne $value) { [void][Runtime.InteropServices.Marshal]::ReleaseComObject($value) }
}

function Invoke-Query([string]$sql) {
    $query = $db.OpenView($sql)
    try {
        $null = $query.Execute()
        if (!$sql.StartsWith('SELECT')) { return }
        while ($row = $query.Fetch()) {
            try {
                $row.GetType().InvokeMember('StringData', 'GetProperty', $null, $row, @(1))
            } finally { Release-Com $row }
        }
    } finally {
        $null = $query.Close()
        Release-Com $query
    }
}

function One([string]$sql) {
    $rows = @(Invoke-Query $sql)
    if ($rows.Count -ne 1) { throw "Expected one result for $sql, got $($rows.Count): $rows" }
    return $rows[0]
}

function Property([string]$name) { One "SELECT ``Value`` FROM ``Property`` WHERE ``Property`` = '$name'" }

function Verify([string]$sql, [string]$expected) {
    $actual = One $sql
    if ($actual -cne $expected) { throw "$sql returned '$actual', expected '$expected'." }
}

try {
    $db = $installer.OpenDatabase($path, 1)
    try {
        $code = Property 'ProductCode'
        $version = Property 'ProductVersion'
        $family = Property 'UpgradeCode'
        if ((Property 'ProductName') -cne 'OpenSynapse' -or (Property 'ALLUSERS') -ne '1' -or
            (Property 'ApplicationFolderName') -cne 'OpenSynapse' -or [guid]$code -eq [guid]::Empty -or
            [guid]$family -eq [guid]::Empty -or [version]$version -lt [version]'1.0') { throw 'Unexpected MSI identity.' }
        $key = One "SELECT ``Registry`` FROM ``Registry`` WHERE ``Key`` = '$arp' AND ``Name`` = 'UninstallString'"
        if ($key -notmatch '^[a-zA-Z_][a-zA-Z0-9_.]*$') { throw 'Unexpected ARP registry identifier.' }
        $secure = ((@((Property 'SecureCustomProperties') -split ';') + 'DESKTOPSHORTCUT') |
            Where-Object { $_ } | Select-Object -Unique) -join ';'
        if ($secure -notmatch '^[a-zA-Z0-9_.;]+$') { throw 'Unexpected secure property names.' }
        Invoke-Query "UPDATE ``Component`` SET ``Condition`` = '$shortcut' WHERE ``Component`` = 'ApplicationDesktopShortcut'"
        Invoke-Query "UPDATE ``Property`` SET ``Value`` = '$secure' WHERE ``Property`` = 'SecureCustomProperties'"
        Invoke-Query "DELETE FROM ``Property`` WHERE ``Property`` = 'MSIRMSHUTDOWN'"
        Invoke-Query "INSERT INTO ``Property`` (``Property``, ``Value``) VALUES ('MSIRMSHUTDOWN', '1')"
        Invoke-Query "UPDATE ``Registry`` SET ``Value`` = '$uninstall' WHERE ``Registry`` = '$key'"

        # Register the resolved directory on the MSI product itself, independently of Velopack's ARP entry.
        Invoke-Query "DELETE FROM ``InstallExecuteSequence`` WHERE ``Action`` = 'SetOpenSynapseLocation'"
        Invoke-Query "DELETE FROM ``CustomAction`` WHERE ``Action`` = 'SetOpenSynapseLocation'"
        Invoke-Query "INSERT INTO ``CustomAction`` (``Action``, ``Type``, ``Source``, ``Target``) VALUES ('SetOpenSynapseLocation', 51, 'ARPINSTALLLOCATION', '[INSTALLFOLDER]')"
        Invoke-Query "INSERT INTO ``InstallExecuteSequence`` (``Action``, ``Condition``, ``Sequence``) VALUES ('SetOpenSynapseLocation', 'NOT REMOVE', 1001)"

        # Name-based UUID (v5). vpk generates a new ProductCode for each new payload.
        $revision = 'wizard-3'
        $name = [Text.Encoding]::UTF8.GetBytes("$version|$revision")
        $bytes = [Security.Cryptography.SHA1]::HashData([byte[]](([guid]$code).ToByteArray($true) + $name))
        $bytes[6] = ($bytes[6] -band 15) -bor 80
        $bytes[8] = ($bytes[8] -band 63) -bor 128
        $package = [guid]::new([byte[]]$bytes[0..15], $true).ToString('B').ToUpperInvariant()
        $info = $db.GetType().InvokeMember('SummaryInformation', 'GetProperty', $null, $db, @(1))
        try {
            $null = $info.GetType().InvokeMember('Property', 'SetProperty', $null, $info, @(9, $package))
            $null = $info.Persist()
        } finally { Release-Com $info }
        $null = $db.Commit()
    } finally { Release-Com $db }

    $db = $installer.OpenDatabase($path, 0)
    try {
        $info = $db.GetType().InvokeMember('SummaryInformation', 'GetProperty', $null, $db, @(0))
        try {
            if ($info.GetType().InvokeMember('Property', 'GetProperty', $null, $info, @(9)) -cne $package) {
                throw 'PackageCode was not persisted.'
            }
        } finally { Release-Com $info }
        foreach ($item in @{'ProductName'='OpenSynapse';'ApplicationFolderName'='OpenSynapse';'ProductCode'=$code;
            'ProductVersion'=$version;'ALLUSERS'='1';'ARPSYSTEMCOMPONENT'='1';'MSIRMSHUTDOWN'='1';
            'REINSTALLMODE'='amus';'SecureCustomProperties'=$secure}.GetEnumerator()) {
            if ((Property $item.Key) -cne $item.Value) { throw "Unexpected MSI property: $($item.Key)" }
        }
        foreach ($absent in 'MSIINSTALLPERUSER','DESKTOPSHORTCUT') {
            if (@(Invoke-Query "SELECT ``Property`` FROM ``Property`` WHERE ``Property`` = '$absent'").Count) {
                throw "Unexpected MSI default: $absent"
            }
        }
        Verify "SELECT ``Condition`` FROM ``Component`` WHERE ``Component`` = 'ApplicationDesktopShortcut'" $shortcut
        Verify "SELECT ``Value`` FROM ``Registry`` WHERE ``Key`` = '$arp' AND ``Name`` = 'UninstallString'" $uninstall
        Verify "SELECT ``Value`` FROM ``Registry`` WHERE ``Key`` = '$arp' AND ``Name`` = 'QuietUninstallString'" 'msiexec.exe /x [ProductCode] /qn'
        $files = @(Invoke-Query 'SELECT `FileName` FROM `File`' | Where-Object { ($_ -split '\|')[-1] -eq 'OpenSynapseUninstall.exe' })
        if ($files.Count -ne 1 -or $files[0].Contains("'")) { throw 'Missing or ambiguous uninstaller in payload.' }
        $exe = One "SELECT ``Component_`` FROM ``File`` WHERE ``FileName`` = '$($files[0])'"
        $dir = One "SELECT ``Directory_`` FROM ``Component`` WHERE ``Component`` = '$exe'"
        Verify "SELECT ``DefaultDir`` FROM ``Directory`` WHERE ``Directory`` = '$dir' AND ``Directory_Parent`` = 'INSTALLFOLDER'" 'current'
        Verify "SELECT ``Target`` FROM ``CustomAction`` WHERE ``Action`` = 'SetQuietDefaultInstallFolder'" '[ProgramFiles64Folder][ApplicationFolderName]'
        Verify "SELECT ``Condition`` FROM ``InstallExecuteSequence`` WHERE ``Action`` = 'SetQuietDefaultInstallFolder'" '1'
        Verify "SELECT ``Condition`` FROM ``InstallExecuteSequence`` WHERE ``Action`` = 'CloseOpenSynapseApp'" 'Installed OR WIX_UPGRADE_DETECTED'
        Verify "SELECT ``Target`` FROM ``CustomAction`` WHERE ``Action`` = 'SetOpenSynapseLocation' AND ``Source`` = 'ARPINSTALLLOCATION' AND ``Type`` = 51" '[INSTALLFOLDER]'
        Verify "SELECT ``Condition`` FROM ``InstallExecuteSequence`` WHERE ``Action`` = 'SetOpenSynapseLocation'" 'NOT REMOVE'
        foreach ($item in @{'CostFinalize'=1000;'SetOpenSynapseLocation'=1001;'CloseOpenSynapseApp'=1399;'RemoveExistingProducts'=1401;'InstallInitialize'=1500;
            'RemoveShortcuts'=3200;'SetUninstallHookData'=3498;'UninstallHookDeferred'=3499;
            'SetInstallHookData'=4003;'InstallHookDeferred'=4004;'InstallOpenSynapseService'=4005;'InstallFinalize'=6600}.GetEnumerator()) {
            Verify "SELECT ``Sequence`` FROM ``InstallExecuteSequence`` WHERE ``Action`` = '$($item.Key)'" $item.Value
        }
        $up = "FROM ``Upgrade`` WHERE ``ActionProperty`` = 'WIX_UPGRADE_DETECTED' AND ``UpgradeCode`` = '$family'"
        Verify "SELECT ``VersionMax`` $up" $version
        Verify "SELECT ``VersionMin`` $up" ''
        if (([int](One "SELECT ``Attributes`` $up") -band 514) -ne 512) { throw 'Same-version replacement disabled.' }
        Verify "SELECT ``VersionMin`` FROM ``Upgrade`` WHERE ``ActionProperty`` = 'WIX_DOWNGRADE_DETECTED' AND ``UpgradeCode`` = '$family'" $version
        Verify "SELECT ``Condition`` FROM ``LaunchCondition`` WHERE ``Condition`` = 'NOT WIX_DOWNGRADE_DETECTED'" 'NOT WIX_DOWNGRADE_DETECTED'
        [pscustomobject]@{ProductCode=$code; ProductVersion=$version; PackageCode=$package}
    } finally { Release-Com $db }
} finally { Release-Com $installer }
