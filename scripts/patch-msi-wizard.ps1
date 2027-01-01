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

function Add-Action([string]$name, [int]$type, [string]$target, [int]$sequence, [string]$condition) {
    Invoke-Query "DELETE FROM ``InstallExecuteSequence`` WHERE ``Action`` = '$name'"
    Invoke-Query "DELETE FROM ``CustomAction`` WHERE ``Action`` = '$name'"
    $view = $db.OpenView('SELECT `Action`, `Type`, `Source`, `Target` FROM `CustomAction`')
    $record = $installer.CreateRecord(4)
    try {
        $record.StringData(1) = $name
        $record.IntegerData(2) = $type
        $record.StringData(3) = ''
        $record.StringData(4) = $target
        $null = $view.Execute()
        $null = $view.Modify(1, $record)
    } finally { $null = $view.Close(); Release-Com $record; Release-Com $view }
    Invoke-Query "INSERT INTO ``InstallExecuteSequence`` (``Action``, ``Condition``, ``Sequence``) VALUES ('$name', '$condition', $sequence)"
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

        # Keep definitions until commit. Recreating an arbitrary service at
        # rollback cannot recover its account password.
        $uninstallCondition = 'Installed AND REMOVE="ALL"'
        $closeCondition = '(Installed OR WIX_UPGRADE_DETECTED) AND NOT REMOVE="ALL"'
        $close = One 'SELECT `Target` FROM `CustomAction` WHERE `Action` = ''CloseOpenSynapseApp'''
        $close = $close.Replace('Session.Property("ProgramFiles64Folder")', 'Session.Property("CustomActionData")')
        $snapshot = @'
Set doc = CreateObject("Msxml2.DOMDocument.6.0")
doc.resolveExternals = False
Set root = doc.createElement("state")
doc.appendChild root
Set wmi = GetObject("winmgmts:\\.\root\cimv2")
For Each service In wmi.ExecQuery("SELECT Name,PathName,State FROM Win32_Service WHERE Name='OpenSynapseService' OR Name='OpenSynapseGpuMode'")
  Set node = doc.createElement("service")
  node.setAttribute "name", service.Name
  node.setAttribute "path", service.PathName
  node.setAttribute "running", CStr(service.State = "Running")
  root.appendChild node
Next
Set scheduler = CreateObject("Schedule.Service")
scheduler.Connect
Set taskRoot = scheduler.GetFolder("\")
Set task = Nothing
On Error Resume Next
Set task = taskRoot.GetTask("OpenSynapseMacroAgent")
Err.Clear
On Error GoTo 0
If Not task Is Nothing Then
  Set node = doc.createElement("task")
  Set definition = doc.createElement("definition")
  definition.text = task.Xml
  node.appendChild definition
  node.setAttribute "running", CStr(task.State = 2 Or task.State = 4)
  root.appendChild node
End If
Session.Property("RollbackOpenSynapseObjects") = doc.xml
Session.Property("CommitOpenSynapseObjects") = doc.xml
Session.Property("CloseOpenSynapseForUninstall") = Session.Property("ProgramFiles64Folder")
'@
        $finish = @'
On Error Resume Next
Set doc = CreateObject("Msxml2.DOMDocument.6.0")
doc.resolveExternals = False
If Not doc.loadXML(Session.Property("CustomActionData")) Then Err.Raise 1603, , "Missing uninstall rollback state"
Set wmi = GetObject("winmgmts:\\.\root\cimv2")
For Each node In doc.selectNodes("/state/service")
  Set service = Nothing
  Set service = wmi.Get("Win32_Service.Name='" & node.getAttribute("name") & "'")
  If Not service Is Nothing Then
    If service.PathName = node.getAttribute("path") Then
      If __COMMIT__ Then
        result = service.Delete()
      ElseIf node.getAttribute("running") = "True" Then
        result = service.StartService()
      End If
    End If
  End If
Next
Set scheduler = CreateObject("Schedule.Service")
scheduler.Connect
Set taskRoot = scheduler.GetFolder("\")
For Each node In doc.selectNodes("/state/task")
  Set task = Nothing
  Set task = taskRoot.GetTask("OpenSynapseMacroAgent")
  If Not task Is Nothing Then
    If Replace(task.Xml, vbCrLf, vbLf) = Replace(node.selectSingleNode("definition").text, vbCrLf, vbLf) Then
      If __COMMIT__ Then
        taskRoot.DeleteTask "OpenSynapseMacroAgent", 0
      ElseIf node.getAttribute("running") = "True" Then
        task.Run Null
      End If
    End If
  End If
Next
If Err.Number <> 0 Then
  Set record = Session.Installer.CreateRecord(1)
  record.StringData(0) = "[1]"
  record.StringData(1) = "OpenSynapse uninstall object cleanup/restore: " & Err.Description
  Session.Message &H04000000, record
End If
'@
        Add-Action 'SnapshotOpenSynapseObjects' 38 $snapshot 1501 $uninstallCondition
        Add-Action 'RollbackOpenSynapseObjects' 3366 ($finish.Replace('__COMMIT__', 'False')) 1502 $uninstallCondition
        # Commit + no impersonation + continue: cleanup must not delete the
        # definitions in the forward path while file rollback is still possible.
        Add-Action 'CommitOpenSynapseObjects' 3686 ($finish.Replace('__COMMIT__', 'True')) 1503 $uninstallCondition
        Add-Action 'CloseOpenSynapseForUninstall' 3110 $close 1504 $uninstallCondition
        Invoke-Query "UPDATE ``InstallExecuteSequence`` SET ``Condition`` = '$closeCondition' WHERE ``Action`` = 'CloseOpenSynapseApp'"
        $uninstallHook = @'
Set shell = CreateObject("WScript.Shell")
shell.Run Chr(34) & Session.Property("CustomActionData") & Chr(34) & " --msi-uninstall", 0, True
'@
        # This app callback runs before RemoveFiles, not during rollback.
        # The explicit entry preserves legacy cached-MSI/portable hook behavior.
        Add-Action 'UninstallHookDeferred' 3174 $uninstallHook 3499 $uninstallCondition
        Invoke-Query 'UPDATE `CustomAction` SET `Target` = ''[INSTALLFOLDER]current\OpenSynapse.App.exe'' WHERE `Action` = ''SetUninstallHookData'''

        # Name-based UUID (v5). vpk generates a new ProductCode for each new payload.
        $revision = 'wizard-4'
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
        Verify "SELECT ``Condition`` FROM ``InstallExecuteSequence`` WHERE ``Action`` = 'CloseOpenSynapseApp'" $closeCondition
        foreach ($action in @{'SnapshotOpenSynapseObjects'=38;'RollbackOpenSynapseObjects'=3366;'CommitOpenSynapseObjects'=3686;'CloseOpenSynapseForUninstall'=3110;'UninstallHookDeferred'=3174}.GetEnumerator()) {
            Verify "SELECT ``Type`` FROM ``CustomAction`` WHERE ``Action`` = '$($action.Key)'" $action.Value
            Verify "SELECT ``Condition`` FROM ``InstallExecuteSequence`` WHERE ``Action`` = '$($action.Key)'" $uninstallCondition
        }
        Verify "SELECT ``Target`` FROM ``CustomAction`` WHERE ``Action`` = 'SetOpenSynapseLocation' AND ``Source`` = 'ARPINSTALLLOCATION' AND ``Type`` = 51" '[INSTALLFOLDER]'
        Verify "SELECT ``Condition`` FROM ``InstallExecuteSequence`` WHERE ``Action`` = 'SetOpenSynapseLocation'" 'NOT REMOVE'
        foreach ($item in @{'CostFinalize'=1000;'SetOpenSynapseLocation'=1001;'CloseOpenSynapseApp'=1399;'RemoveExistingProducts'=1401;'InstallInitialize'=1500;
            'SnapshotOpenSynapseObjects'=1501;'RollbackOpenSynapseObjects'=1502;'CommitOpenSynapseObjects'=1503;'CloseOpenSynapseForUninstall'=1504;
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
