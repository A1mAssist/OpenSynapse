function Test-OpenSynapseUpdater {
    try {
        return @(Get-CimInstance Win32_Process -Filter "Name = 'Update.exe'" -OperationTimeoutSec 5 -ErrorAction Stop |
            Where-Object { $_.CommandLine -like '*OpenSynapse*' }).Count -gt 0
    } catch {
        # A failed WMI query is not evidence of an updater; the MSI re-checks the
        # real state after this helper returns.
        return $false
    }
}

function Wait-OpenSynapseProcesses([object[]]$Processes, [int]$TimeoutMs) {
    $clock = [Diagnostics.Stopwatch]::StartNew()
    foreach ($process in $Processes) {
        $remaining = [Math]::Max(0, $TimeoutMs - [int]$clock.ElapsedMilliseconds)
        try {
            if (-not $process.WaitForExit($remaining)) { return $false }
        } catch {
            # A service may deny a wait handle while its PID is still queryable.
            while ($true) {
                try {
                    $current = Get-Process -Id $process.Id -ErrorAction Stop
                } catch {
                    if ($_.CategoryInfo.Category -eq [Management.Automation.ErrorCategory]::ObjectNotFound) { break }
                    throw
                }
                $current.Dispose()
                if ($clock.ElapsedMilliseconds -ge $TimeoutMs) { return $false }
                Start-Sleep -Milliseconds 100
            }
        }
    }
    return $true
}

function Stop-OpenSynapseProcesses([object[]]$Processes) {
    foreach ($process in $Processes) {
        try {
            if (-not $process.HasExited) { $process.Kill() }
        } catch {
            # The app exited between the check and the kill, or the process is
            # protected. The wait and the MSI's final state check settle it.
        }
    }
}

function Request-OpenSynapseShutdown {
    try {
        $signal = [Threading.EventWaitHandle]::OpenExisting('Local\OpenSynapse.Shutdown')
        try { $null = $signal.Set() } finally { $signal.Dispose() }
    } catch [Threading.WaitHandleCannotBeOpenedException] {
        # Older installs or a different logon session may lack this channel.
    } catch [UnauthorizedAccessException] {
        # The timeout fallback still preserves the recovery process.
    }
}

function Invoke-OpenSynapseMsiShutdown {
    $ErrorActionPreference = 'Stop'
    if (Test-OpenSynapseUpdater) { throw 'The OpenSynapse updater is running.' }
    $apps = @(Get-Process -Name 'OpenSynapse.App' -ErrorAction SilentlyContinue)
    $recovery = @(Get-Process -Name 'OpenSynapse.RecoveryHost' -ErrorAction SilentlyContinue)
    try {
        Request-OpenSynapseShutdown
        # The app bounds its own cleanup at 12 s plus 3 s; leave headroom so the
        # graceful path wins and the kill below stays a last resort.
        if (-not (Wait-OpenSynapseProcesses $apps 25000)) {
            if (Test-OpenSynapseUpdater) { throw 'The OpenSynapse updater started during shutdown.' }
            Stop-OpenSynapseProcesses $apps
            if (-not (Wait-OpenSynapseProcesses $apps 10000)) { throw 'OpenSynapse did not exit.' }
        }
        # Recovery owns the held-key/filter snapshot after its owner exits.
        if (-not (Wait-OpenSynapseProcesses $recovery 30000)) { throw 'Input recovery is still running.' }
        if (Test-OpenSynapseUpdater) { throw 'The OpenSynapse updater started during shutdown.' }
        if (@(Get-Process -Name 'OpenSynapse.App', 'OpenSynapse.RecoveryHost' -ErrorAction SilentlyContinue).Count) {
            throw 'OpenSynapse restarted during shutdown.'
        }
        $helpers = @(Get-Process -Name 'OpenSynapse.ChromaBroker', 'OpenSynapse.ThxHelper' -ErrorAction SilentlyContinue)
        try {
            Stop-OpenSynapseProcesses $helpers
            if (-not (Wait-OpenSynapseProcesses $helpers 5000)) { throw 'OpenSynapse audio or lighting helper did not exit.' }
        } finally {
            foreach ($process in $helpers) { $process.Dispose() }
        }
    } finally {
        foreach ($process in @($apps) + @($recovery)) { $process.Dispose() }
    }
}
