using System.ComponentModel;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Win32;
using OpenSynapse.Core.Storage;
using OpenSynapse.Windows.Devices;
using OpenSynapse.Windows.Lifecycle;

namespace OpenSynapse.Windows.Audio;

internal sealed record ThxInstallerPackage(
    string Uri,
    long Length,
    string Sha256,
    string Arguments,
    Version? Version = null);

internal sealed record ThxComponentInstallResult(
    string? Error,
    bool RebootRequired = false,
    bool AlreadyInstalled = false);

internal sealed record ThxInstallProgress(
    long BytesReceived,
    long TotalBytes,
    double BytesPerSecond,
    bool Installing = false)
{
    public double Fraction => TotalBytes > 0
        ? Math.Clamp((double)BytesReceived / TotalBytes, 0d, 1d)
        : 0d;
}

/// <summary>
/// Downloads the official per-device THX package and runs its silent installer.
/// The package contains THX APO/SCU/service components only; it does not carry Synapse.
/// </summary>
internal static class ThxComponentInstaller
{
    private static readonly TimeSpan InstallBudget = TimeSpan.FromMinutes(15);
    // Headsets already have their own marker. Blade audio and Seiren must not block HID filters.
    internal static readonly DeviceRebootMarkerStore AudioRestart = new(AppDataPaths.Combine("audio-reboot-pending.json"));

    internal static async Task CopyNativeAsync(Stream source, Stream target, long length,
        IProgress<ThxInstallProgress>? progress, CancellationToken token)
    {
        var buffer = new byte[81920];
        var timer = Stopwatch.StartNew();
        long received = 0, last = 0;
        progress?.Report(new(0, length, 0));
        int count;
        while ((count = await DownloadStream.ReadAsync(source, buffer, token).ConfigureAwait(false)) > 0)
        {
            received += count;
            if (received > length) throw new IOException("Unexpected THX component length.");
            await target.WriteAsync(buffer.AsMemory(0, count), token).ConfigureAwait(false);
            if (received != length && timer.ElapsedMilliseconds - last < 100) continue;
            last = timer.ElapsedMilliseconds;
            progress?.Report(new(received, length, received / Math.Max(.001, timer.Elapsed.TotalSeconds)));
        }
    }

    internal static async Task<ThxComponentInstallResult> InstallAsync(
        ThxInstallerPackage package,
        CancellationToken cancellationToken,
        bool repair = false,
        string? startService = null,
        ThxInstallerPackage? extra = null,
        IProgress<ThxInstallProgress>? progress = null,
        Action<string>? diagnostic = null,
        ushort? audioProductId = null)
    {
        if (package.Length <= 0 || package.Sha256.Length != 64)
        {
            return new("ThxInstallerVerificationFailed");
        }
        if (extra is not null && (extra.Length <= 0 || extra.Sha256.Length != 64))
        {
            return new("ThxInstallerVerificationFailed");
        }

        var directory = Path.Combine(AppDataPaths.Combine("Temp"), "Thx");
        var temporary = Path.Combine(directory, $"thx-{Guid.NewGuid():N}.exe");
        var extraTemporary = extra is null
            ? null
            : Path.Combine(directory, $"thx-{Guid.NewGuid():N}.exe");
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        budget.CancelAfter(InstallBudget);
        var token = budget.Token;
        try
        {
            Directory.CreateDirectory(directory);
            var totalLength = package.Length + (extra?.Length ?? 0);
            diagnostic?.Invoke(
                $"thx installer download start main={package.Length} extra={extra?.Length ?? 0}");
            var downloadError = await DownloadAsync(
                package,
                temporary,
                token,
                offset: 0,
                totalLength,
                progress)
                .ConfigureAwait(false);
            if (downloadError is not null)
            {
                return new(downloadError);
            }
            if (extra is not null)
            {
                downloadError = await DownloadAsync(
                    extra,
                    extraTemporary!,
                    token,
                    package.Length,
                    totalLength,
                    progress)
                    .ConfigureAwait(false);
                if (downloadError is not null)
                {
                    return new(downloadError);
                }
            }
            progress?.Report(new ThxInstallProgress(totalLength, totalLength, 0, Installing: true));
            diagnostic?.Invoke("thx installer download done");

            token.ThrowIfCancellationRequested();
            // The V3 download is an NSIS wrapper; /repair is not forwarded to its MSI.
            var productCode = repair && audioProductId is not null
                ? ReadApoProductCode(package) : null;
            var executable = productCode is null ? temporary
                : Path.Combine(Environment.SystemDirectory, "msiexec.exe");
            var arguments = productCode is not null ? $"/famus {productCode} /qn /norestart"
                : repair && audioProductId is null ? $"/repair {package.Arguments}" : package.Arguments;
            diagnostic?.Invoke($"thx installer start args={arguments} repair={repair}");
            var result = await RunAsync(
                executable,
                arguments,
                startService,
                extraTemporary,
                extra?.Arguments,
                token,
                audioProductId,
                diagnostic).ConfigureAwait(false);
            diagnostic?.Invoke(
                $"thx installer exit error={result.Error ?? "-"} " +
                $"reboot={result.RebootRequired} already={result.AlreadyInstalled}");
            if (repair && ShouldRetryPlainInstall(result.Error, audioProductId, productCode))
            {
                // A leftover service with no registered bundle cannot be repaired:
                // retry the cached installer as a plain install.
                diagnostic?.Invoke("thx installer repair failed; retrying plain install");
                result = await RunAsync(
                    temporary,
                    package.Arguments,
                    startService,
                    extraTemporary,
                    extra?.Arguments,
                    token,
                    audioProductId,
                    diagnostic).ConfigureAwait(false);
                diagnostic?.Invoke(
                    $"thx installer exit error={result.Error ?? "-"} " +
                    $"reboot={result.RebootRequired} already={result.AlreadyInstalled}");
            }
            return result;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            diagnostic?.Invoke("thx installer timed out");
            return new("ThxInstallerTimeout");
        }
        catch (HttpRequestException)
        {
            return new("ThxInstallerDownloadFailed");
        }
        catch (IOException)
        {
            return new("ThxInstallerDownloadFailed");
        }
        catch (UnauthorizedAccessException)
        {
            return new("ThxInstallerWriteFailed");
        }
        catch (System.Security.SecurityException)
        {
            return new("ThxInstallerWriteFailed");
        }
        catch (Win32Exception exception) when (exception.NativeErrorCode == 1223)
        {
            return new("ThxInstallerCancelled");
        }
        catch (Win32Exception)
        {
            return new("ThxInstallerStartFailed");
        }
        finally
        {
            TryDelete(temporary);
            if (extraTemporary is not null)
            {
                TryDelete(extraTemporary);
            }
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
        }
    }

    internal static void KillTimedOutProcess(Process process, Action<string>? diagnostic)
    {
        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
                diagnostic?.Invoke("thx installer process tree killed after timeout");
            }
        }
        catch (Exception exception)
        {
            diagnostic?.Invoke($"thx installer kill failed: {exception.Message}");
        }
    }

    private static async Task<string?> DownloadAsync(
        ThxInstallerPackage package,
        string path,
        CancellationToken cancellationToken,
        long offset,
        long totalLength,
        IProgress<ThxInstallProgress>? progress)
    {
        var downloadProgress = progress is null
            ? null
            : new ThxDownloadProgress(progress, offset, totalLength);
        await RazerDriverDownloader.DownloadAsync(
            package.Uri,
            path,
            downloadProgress,
            cancellationToken).ConfigureAwait(false);

        if (new FileInfo(path).Length != package.Length)
        {
            return "ThxInstallerVerificationFailed";
        }

        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        return string.Equals(
            Convert.ToHexString(SHA256.HashData(stream)),
            package.Sha256,
            StringComparison.OrdinalIgnoreCase)
                ? null
                : "ThxInstallerVerificationFailed";
    }

    private sealed class ThxDownloadProgress(
        IProgress<ThxInstallProgress> progress,
        long offset,
        long totalLength) : IProgress<RazerDriverDownloadProgress>
    {
        public void Report(RazerDriverDownloadProgress value) =>
            progress.Report(new ThxInstallProgress(
                offset + value.BytesReceived,
                totalLength,
                value.BytesPerSecond));
    }

    internal static string? ApoProductName(string packageUri)
    {
        if (!Uri.TryCreate(packageUri, UriKind.Absolute, out var uri)) return null;
        var match = System.Text.RegularExpressions.Regex.Match(Path.GetFileName(uri.AbsolutePath),
            @"^THX-([0-9A-F]{4})-", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        return match.Success ? $"THX Spatial Audio USB 1532-{match.Groups[1].Value.ToUpperInvariant()}" : null;
    }

    internal static bool ShouldRetryPlainInstall(string? error, ushort? audioProductId, string? productCode) =>
        error is not null && error != "ThxInstallerBusy" && error != "ThxAudioEndpointRefreshFailed" &&
        (audioProductId is null || productCode is not null &&
            error is "ThxInstallerExit1605" or "ThxInstallerExit1610" or "ThxInstallerExit1612");

    private static string? ReadApoProductCode(ThxInstallerPackage package)
    {
        if (ApoProductName(package.Uri) is not { } expectedName) return null;
        foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
        {
            using var machine = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view);
            using var uninstall = machine.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall");
            if (uninstall is null) continue;
            foreach (var name in uninstall.GetSubKeyNames())
            {
                if (!Guid.TryParse(name, out var productCode)) continue;
                using var product = uninstall.OpenSubKey(name);
                if (product?.GetValue("WindowsInstaller") is int installer && installer == 1 &&
                    string.Equals(product.GetValue("DisplayName") as string, expectedName, StringComparison.OrdinalIgnoreCase))
                    return productCode.ToString("B");
            }
        }
        return null;
    }

    internal static string AudioEndpointRefreshCommand(ushort productId) => new StringBuilder()
        .AppendLine("if %RC%==1641 goto thx_service_start")
        .AppendLine("if %RC%==3010 goto thx_service_start")
        .AppendLine($"\"{Path.Combine(Environment.SystemDirectory, "pnputil.exe")}\" /restart-device /deviceid \"USB\\VID_1532&PID_{productId:X4}&MI_00\"")
        .AppendLine("set AUDIO_RC=%ERRORLEVEL%")
        .AppendLine("if %AUDIO_RC%==1641 set RC=3010")
        .AppendLine("if %AUDIO_RC%==3010 set RC=3010")
        .AppendLine("if not %AUDIO_RC%==0 if not %AUDIO_RC%==1641 if not %AUDIO_RC%==3010 exit /b 20001")
        .AppendLine(":thx_service_start")
        .ToString();

    private static async Task<ThxComponentInstallResult> RunAsync(
        string path,
        string arguments,
        string? startService,
        string? extraPath = null,
        string? extraArguments = null,
        CancellationToken cancellationToken = default,
        ushort? audioProductId = null,
        Action<string>? diagnostic = null)
    {
        string? commandFile = null;
        Process? process = null;
        try
        {
            var fileName = path;
            var commandArguments = arguments;
            if (startService is not null || extraPath is not null || audioProductId is not null)
            {
                // Run the installer and the service restart under the same elevated
                // token, so a stopped or stale service does not force a second UAC
                // prompt or a reboot.
                commandFile = Path.Combine(
                    Path.Combine(AppDataPaths.Combine("Temp"), "Thx"),
                    $"thx-{Guid.NewGuid():N}.cmd");
                var script = new StringBuilder()
                    .AppendLine("@echo off")
                    .AppendLine($"\"{path}\" {arguments}")
                    .AppendLine("set RC=%ERRORLEVEL%")
                    .AppendLine("if not %RC%==0 if not %RC%==3 if not %RC%==1638 if not %RC%==1641 if not %RC%==3010 exit /b %RC%")
                    .AppendLine("set REBOOT=0");
                if (extraPath is not null)
                {
                    // The preset package is supplementary. Keep
                    // only its reboot signal so a preset failure cannot mask the
                    // APO installer's exit code.
                    script
                        .AppendLine($"\"{extraPath}\" {extraArguments}")
                        .AppendLine("if %ERRORLEVEL%==1641 set REBOOT=1")
                        .AppendLine("if %ERRORLEVEL%==3010 set REBOOT=1");
                }
                script
                    .AppendLine("if %REBOOT%==1 if %RC%==0 set RC=3010")
                    .AppendLine("if %REBOOT%==1 if %RC%==3 set RC=3010")
                    .AppendLine("if %REBOOT%==1 if %RC%==1638 set RC=3010");
                if (audioProductId is { } productId)
                {
                    script.Append(AudioEndpointRefreshCommand(productId));
                }
                if (startService is not null)
                {
                    // The THX APO is bound per audio endpoint. A device that
                    // re-enumerated keeps the old endpoint state in VSSrv, so a
                    // plain start is not enough: restart it after the installer.
                    script
                        .AppendLine($"net stop {startService} /y >nul 2>&1")
                        .AppendLine($"net start {startService} >nul 2>&1");
                }
                script.AppendLine("exit /b %RC%");
                await File.WriteAllTextAsync(
                    commandFile,
                    script.ToString(),
                    CancellationToken.None).ConfigureAwait(false);
                fileName = Environment.GetEnvironmentVariable("ComSpec") ?? "cmd.exe";
                commandArguments = $"/d /c call \"{commandFile}\"";
            }

            var startInfo = new ProcessStartInfo
            {
                FileName = fileName,
                Arguments = commandArguments,
                UseShellExecute = true,
                Verb = "runas",
                WindowStyle = ProcessWindowStyle.Hidden,
            };
            process = Process.Start(startInfo);
            if (process is null)
            {
                return new("ThxInstallerStartFailed");
            }

            try
            {
                await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
                return ClassifyExitCode(process.ExitCode);
            }
            catch (OperationCanceledException)
            {
                // A timed-out MSI keeps msiexec and pnputil alive. Leaving that
                // tree behind holds the Windows Installer mutex and makes every
                // later attempt fail with 1618.
                KillTimedOutProcess(process, diagnostic);
                throw;
            }
        }
        finally
        {
            // The timed-out tree is killed above; only delete a batch file that is
            // no longer in use.
            if (commandFile is not null && (process is null || process.HasExited))
            {
                try
                {
                    File.Delete(commandFile);
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                {
                }
            }
            process?.Dispose();
        }
    }

    internal static ThxComponentInstallResult ClassifyExitCode(int exitCode) => exitCode switch
    {
        0 => new(null),
        1641 or 3010 => new(null, RebootRequired: true),
        // The same pinned version is already installed. The service restart
        // above still re-binds the APO to the current endpoint.
        1638 => new(null, AlreadyInstalled: true),
        // The per-model package returns 3 when a matching service is already
        // present (for example after Razer's own THX installer). The native
        // client is still staged by the caller.
        3 => new(null, AlreadyInstalled: true),
        1618 => new("ThxInstallerBusy"),
        20001 => new("ThxAudioEndpointRefreshFailed"),
        _ => new($"ThxInstallerExit{exitCode}"),
    };
}
