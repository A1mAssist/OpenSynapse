using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using System.Text.Json;

namespace OpenSynapse.Windows.Lifecycle;

internal sealed record InstallerProcessResult(int ExitCode, string StandardOutput = "", string StandardError = "");

// The elevated owner, not the asInvoker UI, stops the child and holds the machine lease.
internal static class InstallerProcess
{
    internal const int TimedOut = 20002, Cancelled = 20003, Unconfirmed = 20004;
    internal const string LeaseName = @"Global\OpenSynapse.ComponentInstaller.v1";
    private const string StateKey = @"HKEY_LOCAL_MACHINE\SOFTWARE\OpenSynapse\ComponentInstaller";

    internal static async Task<InstallerProcessResult> RunAsync(ProcessStartInfo command,
        TimeSpan budget, CancellationToken token, bool machineLease = true)
    {
        token.ThrowIfCancellationRequested();
        var folder = Path.Combine(Path.GetTempPath(), "OpenSynapse-install-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        var resultPath = Path.Combine(folder, "result.json");
        var cancelPath = Path.Combine(folder, "cancel");
        // Use Arguments for the .NET Framework supervisor too. ArgumentList callers
        // already pass individual tokens; quote them with the Windows argv rules.
        var arguments = command.ArgumentList.Count == 0 ? command.Arguments
            : string.Join(' ', command.ArgumentList.Select(Quote));
        var script = BuildScript(command.FileName, arguments, command.WorkingDirectory,
            resultPath, cancelPath, budget, command.RedirectStandardOutput,
            leaseName: machineLease ? LeaseName : @"Local\OpenSynapse.PackageExtraction.v1",
            stateKey: machineLease ? StateKey : string.Empty,
            outputCodePage: command.StandardOutputEncoding?.CodePage ?? 0);
        Process? owner = null;
        var confirmed = false;
        try
        {
            owner = Process.Start(new ProcessStartInfo
            {
                FileName = Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe"),
                Arguments = "-NoLogo -NoProfile -NonInteractive -EncodedCommand " +
                    Convert.ToBase64String(Encoding.Unicode.GetBytes(script)),
                UseShellExecute = command.UseShellExecute,
                Verb = command.UseShellExecute ? "runas" : string.Empty,
                CreateNoWindow = true,
                WindowStyle = ProcessWindowStyle.Hidden,
            }) ?? throw new InvalidOperationException("The installation owner did not start.");
            var deadline = Stopwatch.StartNew();
            var cancelSent = false;
            while (true)
            {
                if (File.Exists(resultPath))
                {
                    var result = JsonSerializer.Deserialize<InstallerProcessResult>(
                        await File.ReadAllTextAsync(resultPath).ConfigureAwait(false))
                        ?? throw new InvalidDataException("The installation owner returned no result.");
                    confirmed = result.ExitCode != Unconfirmed;
                    if (confirmed) await owner.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
                    return result;
                }
                if (owner.HasExited)
                    return new(Unconfirmed, StandardError: "Installation owner exited without confirming the child state. Restart Windows before retrying.");
                if (token.IsCancellationRequested && !cancelSent)
                {
                    await File.WriteAllTextAsync(cancelPath, string.Empty).ConfigureAwait(false);
                    cancelSent = true;
                    deadline.Restart();
                }
                if (deadline.Elapsed > (cancelSent ? TimeSpan.FromSeconds(35) : budget + TimeSpan.FromSeconds(35)))
                    return new(Unconfirmed, StandardError: "Installation stop is unconfirmed; its owner retains the installation lease. Restart Windows before retrying.");
                await Task.Delay(100).ConfigureAwait(false);
            }
        }
        finally
        {
            owner?.Dispose();
            // An unconfirmed owner still needs its cancellation/result files.
            if (confirmed || owner is null)
            {
                try { Directory.Delete(folder, recursive: true); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }
    }

    private static string Quote(string value) => "\"" +
        System.Text.RegularExpressions.Regex.Replace(value, @"(\\*)(""|$)", match =>
            match.Groups[1].Value + match.Groups[1].Value +
            (match.Groups[2].Length == 0 ? string.Empty : "\\\"")) + "\"";

    internal static string BuildScript(string file, string arguments, string workingDirectory,
        string result, string cancel, TimeSpan budget, bool capture, string leaseName = LeaseName,
        string stateKey = StateKey, int outputCodePage = 0)
    {
        static string Literal(string value) => "'" + value.Replace("'", "''") + "'";
        return $$$"""
            $ErrorActionPreference = 'Stop'
            $result = {{{Literal(result)}}}
            $cancel = {{{Literal(cancel)}}}
            $stateKey = {{{Literal(stateKey)}}}
            $boot = [Microsoft.Win32.Registry]::GetValue('HKEY_LOCAL_MACHINE\SYSTEM\CurrentControlSet\Control\Session Manager\Memory Management\PrefetchParameters', 'BootId', $null)
            function Publish($code, $outputText, $errorText) {
                $json = @{ ExitCode = [int]$code; StandardOutput = [string]$outputText; StandardError = [string]$errorText } | ConvertTo-Json -Compress
                [IO.File]::WriteAllText($result + '.tmp', $json)
                [IO.File]::Move($result + '.tmp', $result)
            }
            $lease = $null; $owned = $false; $child = $null; $unknown = $false
            try {
                $lease = [Threading.Mutex]::new($false, {{{Literal(leaseName)}}})
                try { $owned = $lease.WaitOne(0) } catch [Threading.AbandonedMutexException] {
                    # A previous owner died. Its child state cannot be inferred.
                    $owned = $true; $unknown = $true
                }
                if (!$owned) { Publish 1618 '' 'Another component installation is still running or its stop is unconfirmed.'; exit }
                $pending = if ($stateKey) { [Microsoft.Win32.Registry]::GetValue($stateKey, 'PendingBoot', $null) }
                if ($pending -and ($null -eq $boot -or $pending -eq 'unknown' -or [string]$pending -eq [string]$boot)) { $unknown = $true }
                if ($unknown) { Publish 20004 '' 'Previous installation owner was lost. Restart Windows before retrying.' }
                else {
                    if ([IO.File]::Exists($cancel)) { Publish 20003 '' ''; exit }
                    if ($stateKey) { [Microsoft.Win32.Registry]::SetValue($stateKey, 'PendingBoot', $(if ($null -eq $boot) { 'unknown' } else { [string]$boot })) }
                    $start = [Diagnostics.ProcessStartInfo]::new()
                    $start.FileName = {{{Literal(file)}}}
                    $start.Arguments = {{{Literal(arguments)}}}
                    $start.WorkingDirectory = {{{Literal(workingDirectory)}}}
                    $start.UseShellExecute = $false; $start.CreateNoWindow = $true
                    $start.RedirectStandardOutput = ${{{(capture ? "true" : "false")}}}
                    $start.RedirectStandardError = $start.RedirectStandardOutput
                    if ($start.RedirectStandardOutput -and {{{outputCodePage}}} -ne 0) {
                        $start.StandardOutputEncoding = [Text.Encoding]::GetEncoding({{{outputCodePage}}})
                        $start.StandardErrorEncoding = $start.StandardOutputEncoding
                    }
                    $child = [Diagnostics.Process]::Start($start)
                    if ($start.RedirectStandardOutput) { $stdout = $child.StandardOutput.ReadToEndAsync(); $stderr = $child.StandardError.ReadToEndAsync() }
                    $clock = [Diagnostics.Stopwatch]::StartNew(); $reason = 0
                    while (!$child.WaitForExit(100)) {
                        if ([IO.File]::Exists($cancel)) { $reason = 20003; break }
                        if ($clock.Elapsed.TotalMilliseconds -ge {{{(long)budget.TotalMilliseconds}}}) { $reason = 20002; break }
                    }
                    if ($reason -ne 0) {
                        # This process has the same elevated token as its child.
                        $stop = [Diagnostics.Process]::Start([Diagnostics.ProcessStartInfo]@{
                            FileName = [IO.Path]::Combine($env:SystemRoot, 'System32\taskkill.exe'); Arguments = '/PID ' + $child.Id + ' /T /F';
                            UseShellExecute = $false; CreateNoWindow = $true })
                        $unknown = !$stop.WaitForExit(10000) -or $stop.ExitCode -ne 0 -or !$child.WaitForExit(10000)
                        $stop.Dispose()
                    }
                    $outText = ''; $errText = ''
                    if ($start.RedirectStandardOutput) {
                        if ($stdout.Wait(1000)) { $outText = $stdout.Result }
                        if ($stderr.Wait(1000)) { $errText = $stderr.Result }
                    }
                    if ($unknown) { Publish 20004 $outText ($errText + ' Stop failed; installation lease retained. Restart Windows before retrying.') }
                    elseif ($reason -ne 0) { Publish $reason $outText $errText }
                    else { Publish $child.ExitCode $outText $errText }
                }
            } catch {
                $unknown = $null -ne $child
                Publish $(if ($unknown) { 20004 } else { 20005 }) '' $_.Exception.Message
            } finally {
                # Never publish a safe retry just because the UI stopped waiting.
                if ($unknown) { while ($true) { Start-Sleep -Seconds 60 } }
                if ($owned -and $stateKey) { [Microsoft.Win32.Registry]::SetValue($stateKey, 'PendingBoot', '') }
                if ($null -ne $child) { $child.Dispose() }
                if ($owned) { $lease.ReleaseMutex() }
                if ($null -ne $lease) { $lease.Dispose() }
            }
            """;
    }
}
