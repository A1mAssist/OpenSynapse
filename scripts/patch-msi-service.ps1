[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)]
    [string]$MsiPath,
    [switch]$Wizard
)

$ErrorActionPreference = 'Stop'
$resolved = (Resolve-Path -LiteralPath $MsiPath).Path
# Keep closed COM views local so they release their file handles before the next patch or check.
& {
$installer = New-Object -ComObject WindowsInstaller.Installer
$database = $installer.GetType().InvokeMember(
    'OpenDatabase', 'InvokeMethod', $null, $installer, @($resolved, 1))

function Open-View([string]$sql) {
    $view = $database.GetType().InvokeMember(
        'OpenView', 'InvokeMethod', $null, $database, @($sql))
    $null = $view.GetType().InvokeMember('Execute', 'InvokeMethod', $null, $view, $null)
    return ,$view
}

try {
    $view = Open-View 'SELECT `File`, `FileName`, `Version` FROM `File`'
    $fileKey = $null
    $appVersion = $null
    $dllVersions = @{}
    while ($null -ne ($record = $view.GetType().InvokeMember('Fetch', 'InvokeMethod', $null, $view, $null))) {
        $fileName = $record.GetType().InvokeMember('StringData', 'GetProperty', $null, $record, @(2))
        $version = $record.GetType().InvokeMember('StringData', 'GetProperty', $null, $record, @(3))
        $name = ($fileName -split '\|')[-1]
        if ($name -eq 'OpenSynapse.App.exe') {
            $fileKey = $record.GetType().InvokeMember('StringData', 'GetProperty', $null, $record, @(1))
            $appVersion = $version
        } elseif ($name -like 'OpenSynapse.*.dll') {
            $dllVersions[$name] = $version
        }
    }
    $view.GetType().InvokeMember('Close', 'InvokeMethod', $null, $view, $null)
    if ($null -eq $fileKey) {
        throw 'OpenSynapse.App.exe is missing from the MSI File table.'
    }
    if ([string]::IsNullOrWhiteSpace($appVersion)) {
        throw 'OpenSynapse.App.exe has no FileVersion in the MSI File table.'
    }
    foreach ($required in @('OpenSynapse.Windows.dll', 'OpenSynapse.Core.dll')) {
        if (-not $dllVersions.ContainsKey($required)) {
            throw "$required is missing from the MSI File table."
        }
    }
    foreach ($entry in $dllVersions.GetEnumerator()) {
        if ($entry.Value -ne $appVersion) {
            throw "$($entry.Key) has version '$($entry.Value)' but OpenSynapse.App.exe has '$appVersion'."
        }
    }

    $upgradeRows = @()
    $view = Open-View 'SELECT `UpgradeCode`, `VersionMin`, `VersionMax`, `Language`, `Attributes`, `Remove`, `ActionProperty` FROM `Upgrade`'
    while ($null -ne ($record = $view.GetType().InvokeMember('Fetch', 'InvokeMethod', $null, $view, $null))) {
        $upgradeRows += [pscustomobject]@{
            UpgradeCode = $record.GetType().InvokeMember('StringData', 'GetProperty', $null, $record, @(1))
            VersionMin = $record.GetType().InvokeMember('StringData', 'GetProperty', $null, $record, @(2))
            VersionMax = $record.GetType().InvokeMember('StringData', 'GetProperty', $null, $record, @(3))
            Language = $record.GetType().InvokeMember('StringData', 'GetProperty', $null, $record, @(4))
            Attributes = $record.GetType().InvokeMember('IntegerData', 'GetProperty', $null, $record, @(5))
            Remove = $record.GetType().InvokeMember('StringData', 'GetProperty', $null, $record, @(6))
            ActionProperty = $record.GetType().InvokeMember('StringData', 'GetProperty', $null, $record, @(7))
        }
    }
    $view.GetType().InvokeMember('Close', 'InvokeMethod', $null, $view, $null)

    foreach ($row in $upgradeRows) {
        if ($row.ActionProperty -ne 'WIX_UPGRADE_DETECTED' -or [string]::IsNullOrWhiteSpace($row.VersionMax)) {
            continue
        }
        # 512 = VersionMaxInclusive; clear 2 (OnlyDetect), which suppresses removal.
        $attributes = ([int]$row.Attributes -band (-bnot 2)) -bor 512
        $deleteSql = "DELETE FROM ``Upgrade`` WHERE ``UpgradeCode`` = '$($row.UpgradeCode)' " +
            "AND ``VersionMin`` = '$($row.VersionMin)' AND ``VersionMax`` = '$($row.VersionMax)' " +
            "AND ``Language`` = '$($row.Language)' AND ``Attributes`` = $($row.Attributes) " +
            "AND ``Remove`` = '$($row.Remove)' AND ``ActionProperty`` = 'WIX_UPGRADE_DETECTED'"
        $view = Open-View $deleteSql
        $view.GetType().InvokeMember('Close', 'InvokeMethod', $null, $view, $null)

        $insertSql = "INSERT INTO ``Upgrade`` (``UpgradeCode``, ``VersionMin``, ``VersionMax``, ``Language``, ``Attributes``, ``Remove``, ``ActionProperty``) " +
            "VALUES ('$($row.UpgradeCode)', '$($row.VersionMin)', '$($row.VersionMax)', '$($row.Language)', $attributes, '$($row.Remove)', 'WIX_UPGRADE_DETECTED')"
        $view = Open-View $insertSql
        $view.GetType().InvokeMember('Close', 'InvokeMethod', $null, $view, $null)
    }

    # RemoveExistingProducts must run early (1401), before InstallInitialize, so
    # the old product is removed before the new files are laid down. This is what
    # lets same-version beta MSIs replace each other instead of overlaying stale
    # files. Suppressing it also leaves two Add/Remove entries.
    $view = Open-View "SELECT ``Condition`` FROM ``InstallExecuteSequence`` WHERE ``Action`` = 'RemoveExistingProducts'"
    $removeRecord = $view.GetType().InvokeMember('Fetch', 'InvokeMethod', $null, $view, $null)
    $removeCondition = if ($null -eq $removeRecord) { '' } else {
        $removeRecord.GetType().InvokeMember('StringData', 'GetProperty', $null, $removeRecord, @(1))
    }
    $view.GetType().InvokeMember('Close', 'InvokeMethod', $null, $view, $null)
    if ($removeCondition -eq 'NOT Installed') {
        throw 'RemoveExistingProducts is suppressed; the old product would remain registered.'
    }
    $view = Open-View "SELECT ``Sequence`` FROM ``InstallExecuteSequence`` WHERE ``Action`` = 'RemoveExistingProducts'"
    $removeSequenceRecord = $view.GetType().InvokeMember('Fetch', 'InvokeMethod', $null, $view, $null)
    $removeSequence = if ($null -eq $removeSequenceRecord) { 0 } else {
        [int]$removeSequenceRecord.GetType().InvokeMember('IntegerData', 'GetProperty', $null, $removeSequenceRecord, @(1))
    }
    $view.GetType().InvokeMember('Close', 'InvokeMethod', $null, $view, $null)
    if ($removeSequence -ne 1401) {
        throw "RemoveExistingProducts is scheduled at $removeSequence; expected the early 1401 sequence."
    }

    # Early RemoveExistingProducts already removes the old product. Keep
    # REINSTALLMODE=amus as a second guard for same-version files so a partially
    # failed removal cannot make InstallFiles skip the new DLLs.
    $view = Open-View "DELETE FROM ``Property`` WHERE ``Property`` = 'REINSTALLMODE'"
    $view.GetType().InvokeMember('Close', 'InvokeMethod', $null, $view, $null)
    $view = Open-View "INSERT INTO ``Property`` (``Property``, ``Value``) VALUES ('REINSTALLMODE', 'amus')"
    $view.GetType().InvokeMember('Close', 'InvokeMethod', $null, $view, $null)

    $verified = $false
    $view = Open-View "SELECT ``Attributes``, ``VersionMax`` FROM ``Upgrade`` WHERE ``ActionProperty`` = 'WIX_UPGRADE_DETECTED'"
    while ($null -ne ($record = $view.GetType().InvokeMember('Fetch', 'InvokeMethod', $null, $view, $null))) {
        $versionMax = $record.GetType().InvokeMember('StringData', 'GetProperty', $null, $record, @(2))
        $attributesValue = [int]$record.GetType().InvokeMember('IntegerData', 'GetProperty', $null, $record, @(1))
        if (-not [string]::IsNullOrWhiteSpace($versionMax) -and
            ($attributesValue -band 512) -ne 0 -and
            ($attributesValue -band 2) -eq 0) {
            $verified = $true
        }
    }
    $view.GetType().InvokeMember('Close', 'InvokeMethod', $null, $view, $null)
    if (-not $verified) {
        throw 'The MSI Upgrade table still excludes same-version products or keeps OnlyDetect.'
    }

    $view = Open-View "SELECT ``Value`` FROM ``Property`` WHERE ``Property`` = 'REINSTALLMODE'"
    $reinstallRecord = $view.GetType().InvokeMember('Fetch', 'InvokeMethod', $null, $view, $null)
    $reinstallMode = if ($null -eq $reinstallRecord) { '' } else {
        $reinstallRecord.GetType().InvokeMember('StringData', 'GetProperty', $null, $reinstallRecord, @(1))
    }
    $view.GetType().InvokeMember('Close', 'InvokeMethod', $null, $view, $null)
    if ($reinstallMode -ne 'amus') {
        throw 'The MSI does not force file replacement on an in-place upgrade.'
    }

    # The machine service only accepts a protected Program Files path. Ignore any
    # bootstrapper or UI install directory and always use the default. Newer Velopack
    # templates split the folder action into per-machine and per-user variants.
    foreach ($sql in @(
        "UPDATE ``InstallExecuteSequence`` SET ``Condition`` = '0' WHERE ``Action`` = 'SetINSTALLFOLDER'",
        "UPDATE ``InstallExecuteSequence`` SET ``Condition`` = '0' WHERE ``Action`` = 'SetQuietDefaultInstallFolderPerUser'",
        "UPDATE ``InstallExecuteSequence`` SET ``Condition`` = '1' WHERE ``Action`` = 'SetQuietDefaultInstallFolder'",
        "UPDATE ``InstallExecuteSequence`` SET ``Condition`` = '1' WHERE ``Action`` = 'SetQuietDefaultInstallFolderPerMachine'"
    )) {
        $view = Open-View $sql
        $view.GetType().InvokeMember('Close', 'InvokeMethod', $null, $view, $null)
    }

    # WQL in Windows Installer rejects IN(...), so probe the two template generations
    # one at a time and keep whichever the package actually carries.
    $fixedCondition = ''
    foreach ($action in 'SetQuietDefaultInstallFolder', 'SetQuietDefaultInstallFolderPerMachine') {
        $view = Open-View "SELECT ``Condition`` FROM ``InstallExecuteSequence`` WHERE ``Action`` = '$action'"
        $fixedRecord = $view.GetType().InvokeMember('Fetch', 'InvokeMethod', $null, $view, $null)
        if ($null -ne $fixedRecord) {
            $fixedCondition = $fixedRecord.GetType().InvokeMember('StringData', 'GetProperty', $null, $fixedRecord, @(1))
        }
        $view.GetType().InvokeMember('Close', 'InvokeMethod', $null, $view, $null)
    }
    if ($fixedCondition -ne '1') {
        throw 'The MSI still allows a custom install folder.'
    }

    foreach ($sql in @(
        "DELETE FROM ``CustomAction`` WHERE ``Action`` = 'InstallOpenSynapseService'",
        "DELETE FROM ``InstallExecuteSequence`` WHERE ``Action`` = 'InstallOpenSynapseService'"
    )) {
        $view = Open-View $sql
        $view.GetType().InvokeMember('Close', 'InvokeMethod', $null, $view, $null)
    }

    $insertAction = "INSERT INTO ``CustomAction`` (``Action``, ``Type``, ``Source``, ``Target``) " +
        "VALUES ('InstallOpenSynapseService', 3090, '$fileKey', '--install-service [UserSID] --optional')"
    $view = Open-View $insertAction
    $view.GetType().InvokeMember('Close', 'InvokeMethod', $null, $view, $null)

    $insertSequence = "INSERT INTO ``InstallExecuteSequence`` (``Action``, ``Condition``, ``Sequence``) " +
        "VALUES ('InstallOpenSynapseService', 'NOT REMOVE', 4005)"
    $view = Open-View $insertSequence
    $view.GetType().InvokeMember('Close', 'InvokeMethod', $null, $view, $null)

    $view = Open-View 'SELECT `Action`, `Type`, `Source`, `Target` FROM `CustomAction` WHERE `Action` = ''InstallOpenSynapseService'''
    $record = $view.GetType().InvokeMember('Fetch', 'InvokeMethod', $null, $view, $null)
    if ($null -eq $record) {
        throw 'The service custom action was not written.'
    }
    $values = foreach ($index in 1..4) {
        $record.GetType().InvokeMember('StringData', 'GetProperty', $null, $record, @([int]$index))
    }
    $view.GetType().InvokeMember('Close', 'InvokeMethod', $null, $view, $null)
    if ($values[1] -ne '3090' -or -not ([string]$values[3]).Contains('--optional')) {
        throw "The service custom action is not optional: $($values -join ' | ')"
    }

    $view = Open-View "SELECT ``Sequence``, ``Condition`` FROM ``InstallExecuteSequence`` WHERE ``Action`` = 'InstallOpenSynapseService'"
    $serviceSequenceRecord = $view.GetType().InvokeMember('Fetch', 'InvokeMethod', $null, $view, $null)
    $serviceSequence = if ($null -eq $serviceSequenceRecord) { 0 } else {
        [int]$serviceSequenceRecord.GetType().InvokeMember('IntegerData', 'GetProperty', $null, $serviceSequenceRecord, @(1))
    }
    $serviceCondition = if ($null -eq $serviceSequenceRecord) { '' } else {
        $serviceSequenceRecord.GetType().InvokeMember('StringData', 'GetProperty', $null, $serviceSequenceRecord, @(2))
    }
    $view.GetType().InvokeMember('Close', 'InvokeMethod', $null, $view, $null)
    if ($serviceSequence -ne 4005 -or $serviceCondition -ne 'NOT REMOVE') {
        throw "The service custom action is scheduled at $serviceSequence with condition '$serviceCondition'."
    }

    foreach ($sql in @(
        "DELETE FROM ``CustomAction`` WHERE ``Action`` = 'CloseOpenSynapseApp'",
        "DELETE FROM ``InstallExecuteSequence`` WHERE ``Action`` = 'CloseOpenSynapseApp'"
    )) {
        $view = Open-View $sql
        $view.GetType().InvokeMember('Close', 'InvokeMethod', $null, $view, $null)
    }

    # 38 = VBScript text stored in the CustomAction.Target column. It runs inside
    # msiexec, so the action itself has no console. It must not launch cmd.exe
    # either: even Run(..., 0) lets conhost flash a window during an install.
    # Launch PowerShell directly with SW_HIDE. WMI process creation can reject the
    # installer's impersonated token with Access Denied even when local launch works.
    # Type 6 is the Binary-table form and needs Source to name a stream, so an
    # empty Source failed the whole install with 2721 before the script ever ran.
    #
    # The service can restart the macro agent. Stop it first, but never interrupt
    # a pending Velopack update. Recovery must outlive the app.
    $shutdownSource = Get-Content -LiteralPath (Join-Path $PSScriptRoot 'close-msi-app.ps1') -Raw
    if ($Wizard) {
        # The wizard has already requested a graceful exit. Wait for the service,
        # task and their children without broadcasting a second shutdown request.
        $shutdownSource = @'
function Invoke-OpenSynapseMsiShutdown {
    $root = [IO.Path]::Combine([Environment]::GetFolderPath('ProgramFiles'), 'OpenSynapse') + '\'
    $names = 'OpenSynapse.App', 'OpenSynapse.ChromaBroker', 'OpenSynapse.RecoveryHost', 'OpenSynapse.ThxHelper', 'OpenSynapse.XtuHelper'
    $pending = @(Get-Process -Name $names -ErrorAction SilentlyContinue |
        Where-Object { !$_.Path -or $_.Path.StartsWith($root, [StringComparison]::OrdinalIgnoreCase) })
    if ($pending.Count) { $pending | Wait-Process -Timeout 10 -ErrorAction SilentlyContinue }
}
'@
    }
    $shutdownCommand = [Convert]::ToBase64String([Text.Encoding]::Unicode.GetBytes(
        $shutdownSource +
        "`ntry { Invoke-OpenSynapseMsiShutdown } catch { Write-Output ('OpenSynapse shutdown helper: ' + " +
        '$_.Exception.Message' +
        ") }`nexit 0"))
    $closeScript = @'
Dim shutdownError
shutdownError = ""

Function IsProcessRunning(condition)
  On Error Resume Next
  Err.Clear
  Set matches = wmi.ExecQuery("SELECT ProcessId FROM Win32_Process WHERE " & condition)
  If Err.Number = 0 Then IsProcessRunning = matches.Count > 0
  If Err.Number <> 0 Then
    shutdownError = "Could not check OpenSynapse processes (" & Err.Number & "): " & Err.Description
    IsProcessRunning = True
  End If
End Function

On Error Resume Next
Set wmi = GetObject("winmgmts:\\.\root\cimv2")
Set scheduler = CreateObject("Schedule.Service")
scheduler.Connect
Set taskRoot = scheduler.GetFolder("\")

Dim appStillRunning
appStillRunning = False
Dim recoveryStillRunning
recoveryStillRunning = False
Dim helperStillRunning
helperStillRunning = False
Dim updaterRunning
updaterRunning = IsProcessRunning("Name='Update.exe' AND CommandLine LIKE '%OpenSynapse%'")
Rem The update task can be queued before Update.exe starts. Never kill it or its restart task.
Set task = Nothing
Set task = taskRoot.GetTask("OpenSynapseUpdate")
If Not task Is Nothing Then
  If task.State = 2 Or task.State = 4 Then updaterRunning = True
End If

Rem Never kill the app while a Velopack update is already applying or waiting.
If Not updaterRunning And shutdownError = "" Then
  For Each serviceName In Array("OpenSynapseService", "OpenSynapseGpuMode")
    Set service = Nothing
    Set service = wmi.Get("Win32_Service.Name=" & Chr(39) & serviceName & Chr(39))
    If Not service Is Nothing Then
      If service.State <> "Stopped" Then service.StopService
    End If
  Next
  Set task = Nothing
  Set task = taskRoot.GetTask("OpenSynapseMacroAgent")
  If Not task Is Nothing Then task.Stop 0
  Err.Clear
  powershellPath = ""
  Set systems = wmi.ExecQuery("SELECT WindowsDirectory FROM Win32_OperatingSystem")
  For Each system In systems
    powershellPath = system.WindowsDirectory & "\System32\WindowsPowerShell\v1.0\powershell.exe"
  Next
  Set shell = CreateObject("WScript.Shell")
  If Err.Number <> 0 Or powershellPath = "" Then
    shutdownError = "Could not prepare the OpenSynapse shutdown helper (" & Err.Number & "): " & Err.Description
  Else
    Rem Run directly, hidden and synchronous; the helper bounds its queries and waits.
    result = shell.Run(Chr(34) & powershellPath & Chr(34) & " -NoProfile -NonInteractive -EncodedCommand __SHUTDOWN_COMMAND__", 0, True)
    If Err.Number <> 0 Or result <> 0 Then
      shutdownError = "The OpenSynapse shutdown helper failed. Exit code=" & result & "; error=" & Err.Number & ": " & Err.Description
    End If
  End If
End If

Rem Read actual state even when launching the helper failed.
appStillRunning = IsProcessRunning("Name='OpenSynapse.App.exe'")
recoveryStillRunning = IsProcessRunning("Name='OpenSynapse.RecoveryHost.exe'")
helperStillRunning = IsProcessRunning("Name='OpenSynapse.ChromaBroker.exe' OR Name='OpenSynapse.ThxHelper.exe' OR Name='OpenSynapse.XtuHelper.exe'")
Rem A late updater start must also block the MSI instead of racing it.
updaterRunning = IsProcessRunning("Name='Update.exe' AND CommandLine LIKE '%OpenSynapse%'") Or updaterRunning

Rem A helper error alone must not abort the install: the state check below is the
Rem real requirement, and the graceful path can finish while the helper reports
Rem a timeout.
If appStillRunning Or recoveryStillRunning Or updaterRunning Or helperStillRunning Then
  On Error GoTo 0
  Set record = Session.Installer.CreateRecord(1)
  record.StringData(0) = "[1]"
  If shutdownError <> "" Then
    record.StringData(1) = shutdownError
  ElseIf updaterRunning Then
    record.StringData(1) = "The OpenSynapse updater is running. Wait for it to finish and retry the installation."
  ElseIf recoveryStillRunning Then
    record.StringData(1) = "OpenSynapse input recovery is still running. Wait for it to finish and retry the installation."
  ElseIf helperStillRunning Then
    record.StringData(1) = "OpenSynapse shutdown is still running. Wait for it to finish and retry the installation."
  Else
    record.StringData(1) = "OpenSynapse.App.exe is still running. Close OpenSynapse and retry the installation."
  End If
  Rem Name the survivors so the user gets a PID, not just "still running".
  runningNames = ""
  On Error Resume Next
  Set survivors = wmi.ExecQuery("SELECT Name, ProcessId FROM Win32_Process WHERE Name='OpenSynapse.App.exe' OR Name='OpenSynapse.RecoveryHost.exe' OR Name='OpenSynapse.ChromaBroker.exe' OR Name='OpenSynapse.ThxHelper.exe' OR Name='OpenSynapse.XtuHelper.exe'")
  If Err.Number = 0 Then
    For Each survivor In survivors
      runningNames = runningNames & survivor.Name & "(" & survivor.ProcessId & ") "
    Next
  End If
  Err.Clear
  On Error GoTo 0
  If runningNames <> "" Then record.StringData(1) = record.StringData(1) & " Still running: " & runningNames
  Session.Message &H01000000, record
  Err.Raise 1603, "CloseOpenSynapseApp", "OpenSynapse could not be closed before the install."
ElseIf shutdownError <> "" Then
  Rem Log only: everything stopped, so the install can continue.
  Set record = Session.Installer.CreateRecord(1)
  record.StringData(0) = "[1]"
  record.StringData(1) = shutdownError & " All OpenSynapse processes are stopped; the installation continues."
  Session.Message &H04000000, record
End If

'@
    $closeScript = $closeScript.Replace('__SHUTDOWN_COMMAND__', $shutdownCommand)
    if ($Wizard) {
        $closeScript = $closeScript.Replace('"SELECT ProcessId FROM Win32_Process WHERE " & condition',
            '"SELECT ProcessId FROM Win32_Process WHERE (" & condition & ") AND (ExecutablePath IS NULL OR ExecutablePath LIKE ''" & Replace(Session.Property("ProgramFiles64Folder"), "\", "\\") & "OpenSynapse\\%'')"')
    }
    # MSI SQL cannot escape the WQL quotes in the embedded script; insert a record.
    $view = Open-View 'SELECT `Action`, `Type`, `Source`, `Target` FROM `CustomAction`'
    $closeInsertRecord = $installer.GetType().InvokeMember('CreateRecord', 'InvokeMethod', $null, $installer, @(4))
    try {
        $closeInsertRecord.GetType().InvokeMember('StringData', 'SetProperty', $null, $closeInsertRecord, @(1, 'CloseOpenSynapseApp'))
        $closeInsertRecord.GetType().InvokeMember('IntegerData', 'SetProperty', $null, $closeInsertRecord, @(2, 38))
        $closeInsertRecord.GetType().InvokeMember('StringData', 'SetProperty', $null, $closeInsertRecord, @(3, ''))
        $closeInsertRecord.GetType().InvokeMember('StringData', 'SetProperty', $null, $closeInsertRecord, @(4, $closeScript))
        $view.GetType().InvokeMember('Modify', 'InvokeMethod', $null, $view, @(1, $closeInsertRecord))
    }
    finally {
        [void][Runtime.InteropServices.Marshal]::ReleaseComObject($closeInsertRecord)
        $view.GetType().InvokeMember('Close', 'InvokeMethod', $null, $view, $null)
    }

    # A fresh install has no OpenSynapse process to close. Running the VBScript
    # there only adds a dependency on the script engine and WMI; on machines where
    # that is unavailable the MSI fails with 1723 before InstallValidate.
    $insertCloseSequence = "INSERT INTO ``InstallExecuteSequence`` (``Action``, ``Condition``, ``Sequence``) " +
        "VALUES ('CloseOpenSynapseApp', 'Installed OR WIX_UPGRADE_DETECTED', 1399)"
    $view = Open-View $insertCloseSequence
    $view.GetType().InvokeMember('Close', 'InvokeMethod', $null, $view, $null)

    $view = Open-View 'SELECT `Sequence`, `Condition` FROM `InstallExecuteSequence` WHERE `Action` = ''CloseOpenSynapseApp'''
    $closeRecord = $view.GetType().InvokeMember('Fetch', 'InvokeMethod', $null, $view, $null)
    $closeSequence = if ($null -eq $closeRecord) { 0 } else {
        [int]$closeRecord.GetType().InvokeMember('IntegerData', 'GetProperty', $null, $closeRecord, @(1))
    }
    $closeCondition = if ($null -eq $closeRecord) { '' } else {
        $closeRecord.GetType().InvokeMember('StringData', 'GetProperty', $null, $closeRecord, @(2))
    }
    $view.GetType().InvokeMember('Close', 'InvokeMethod', $null, $view, $null)
    if ($closeSequence -ne 1399 -or $closeCondition -ne 'Installed OR WIX_UPGRADE_DETECTED') {
        throw "The close-application custom action is scheduled at $closeSequence with condition '$closeCondition'."
    }

    # Type 38 carries the script in Target; type 6 would need a Binary stream in
    # Source and fails the whole install with 2721 when Source is empty.
    $view = Open-View 'SELECT `Type`, `Source`, `Target` FROM `CustomAction` WHERE `Action` = ''CloseOpenSynapseApp'''
    $closeAction = $view.GetType().InvokeMember('Fetch', 'InvokeMethod', $null, $view, $null)
    if ($null -eq $closeAction) {
        throw 'The close-application custom action was not written.'
    }
    $closeType = [int]$closeAction.GetType().InvokeMember('IntegerData', 'GetProperty', $null, $closeAction, @(1))
    $closeTarget = $closeAction.GetType().InvokeMember('StringData', 'GetProperty', $null, $closeAction, @(3))
    $view.GetType().InvokeMember('Close', 'InvokeMethod', $null, $view, $null)
    if ($closeType -ne 38 -or $closeTarget -cne $closeScript) {
        throw 'The close-application custom action did not retain its type and complete script.'
    }

    # The opt-in wizard patch sets its own package identity after editing the MSI.
    if (-not $Wizard) {
        $summary = $database.GetType().InvokeMember('SummaryInformation', 'GetProperty', $null, $database, @(20))
        try {
            $packageCode = '{' + [Guid]::NewGuid().ToString().ToUpperInvariant() + '}'
            $summary.GetType().InvokeMember('Property', 'SetProperty', $null, $summary, @(9, $packageCode))
            $summary.GetType().InvokeMember('Persist', 'InvokeMethod', $null, $summary, $null)
        } finally {
            [void][Runtime.InteropServices.Marshal]::ReleaseComObject($summary)
        }
    }

    Write-Output ("Patched {0}: {1}" -f $resolved, ($values -join ' | '))
    Write-Output 'Scheduled CloseOpenSynapseApp (type 38) at 1399 for upgrades/repairs; fresh installs skip it.'
    $database.GetType().InvokeMember('Commit', 'InvokeMethod', $null, $database, $null)
}
finally {
    # Closing the database without Commit discards a partially written transaction.
    if ($null -ne $record) {
        [void][Runtime.InteropServices.Marshal]::ReleaseComObject($record)
    }
    if ($null -ne $view) {
        [void][Runtime.InteropServices.Marshal]::ReleaseComObject($view)
    }
    if ($null -ne $database) {
        [void][Runtime.InteropServices.Marshal]::ReleaseComObject($database)
    }
    if ($null -ne $installer) {
        [void][Runtime.InteropServices.Marshal]::ReleaseComObject($installer)
    }
}
}
[GC]::Collect()
[GC]::WaitForPendingFinalizers()
if ($Wizard) {
    & (Join-Path $PSScriptRoot 'patch-msi-wizard.ps1') -MsiPath $resolved
}
