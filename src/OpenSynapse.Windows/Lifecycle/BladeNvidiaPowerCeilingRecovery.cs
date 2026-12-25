using System.ComponentModel;
using System.Diagnostics;
using OpenSynapse.Core.Devices;
using OpenSynapse.Core.Diagnostics;

namespace OpenSynapse.Windows.Lifecycle;

/// <summary>
/// Workaround for an nvpcf (NVIDIA Platform Controllers and Framework) state bug
/// observed on Blade 16 (2023, 0x029F): after a Custom -> HyperBoost switch the EC
/// accepts mode 7 and reports the right CPU/GPU Boost levels, but the GPU keeps the
/// Custom power ceiling (145 W) instead of the HyperBoost budget (170-175 W).
/// Restarting the platform controller ACPI device makes nvpcf re-read the budget.
/// </summary>
public static class BladeNvidiaPowerCeilingRecovery
{
    public const string ElevatedHelperCommand = "--restart-blade-nvidia-platform";
    internal const string PlatformControllerInstanceId = @"ACPI\NVDA0820\NPCF";
    private const ushort Blade16Early2023 = 0x029F;
    private const string DiagnosticSource = "blade-performance";
    private const string SuccessMarker = "Device restarted successfully";

    // The recovery runs after the EC has already accepted HyperBoost, so it is best
    // effort only: every step is bounded and every failure is logged and swallowed.
    // It must never block or fail the completed mode switch.
    private static readonly TimeSpan ServiceResponseTimeout = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan PnputilTimeout = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan ElevatedHelperTimeout = TimeSpan.FromSeconds(20);

    public static bool IsAffectedBlade(IReadOnlyList<DeviceDescriptor> devices)
    {
        foreach (var device in devices)
        {
            if (device.VendorId == 0x1532 && device.ProductId == Blade16Early2023)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// True only for the transition into Hyperboost on an affected model. Re-applying
    /// HyperBoost while it is already active must not restart the controller again.
    /// </summary>
    public static bool ShouldRecoverAfterHyperboost(
        IReadOnlyList<DeviceDescriptor> devices,
        BladePerformanceMode actual,
        BladePerformanceMode? previous)
    {
        return actual == BladePerformanceMode.Hyperboost &&
            previous is not null && previous != BladePerformanceMode.Hyperboost &&
            IsAffectedBlade(devices);
    }

    /// <summary>
    /// Best-effort recovery after the EC has accepted Hyperboost. The machine-wide
    /// service is tried first. Per-user and portable installs fall back to restarting
    /// this executable elevated for the helper command, which may ask for UAC once.
    /// A failed attempt must never turn a completed mode switch into an error.
    /// </summary>
    public static Task<bool> TryRecoverAfterHyperboostAsync(IReadOnlyList<DeviceDescriptor> devices) =>
        TryRecoverAfterHyperboostAsync(
            devices,
            () => OpenSynapseServiceClient.TryRestartNvidiaPlatformControllerAsync(ServiceResponseTimeout),
            RunElevatedHelperAsync);

    internal static async Task<bool> TryRecoverAfterHyperboostAsync(
        IReadOnlyList<DeviceDescriptor> devices,
        Func<Task<bool?>> restartThroughService,
        Func<Task<bool>> restartThroughElevatedHelper)
    {
        if (!IsAffectedBlade(devices))
        {
            return false;
        }

        try
        {
            Log("HyperBoost power ceiling recovery: restarting the NVIDIA platform controller.");
            var served = await restartThroughService().ConfigureAwait(false);
            if (served is not null)
            {
                Log(served.Value
                    ? "HyperBoost power ceiling recovery: the service confirmed the restart."
                    : "HyperBoost power ceiling recovery: the service reported a failure; not retrying or elevating.");
                return served.Value;
            }

            Log("HyperBoost power ceiling recovery: the service is unavailable or does not support it; " +
                "trying the elevated helper.");
            return await restartThroughElevatedHelper().ConfigureAwait(false);
        }
        catch (DedicatedGpuOperationUncertainException exception)
        {
            Log("HyperBoost power ceiling recovery: the service may have restarted the controller " +
                $"but its response was lost; not retrying or elevating: {exception.Message}");
            return false;
        }
        catch (OperationCanceledException)
        {
            Log("HyperBoost power ceiling recovery: timed out or cancelled; the HyperBoost switch itself stays applied.");
            return false;
        }
        catch (Exception exception)
        {
            Log($"HyperBoost power ceiling recovery failed: {exception.GetType().Name}: {exception.Message}");
            return false;
        }
    }

    public static NvidiaPlatformControllerRestartResult RestartPlatformController()
    {
        Process? process = null;
        try
        {
            var startInfo = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "pnputil.exe"))
            {
                CreateNoWindow = true,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            startInfo.ArgumentList.Add("/restart-device");
            startInfo.ArgumentList.Add(PlatformControllerInstanceId);

            process = Process.Start(startInfo) ??
                throw new InvalidOperationException("pnputil could not be started.");
            // Drain both pipes while the process runs so a full buffer can never
            // deadlock WaitForExit, and bound the wait so a stuck pnputil cannot
            // block the single-threaded service.
            var outputTask = process.StandardOutput.ReadToEndAsync();
            var errorTask = process.StandardError.ReadToEndAsync();
            if (!process.WaitForExit((int)PnputilTimeout.TotalMilliseconds))
            {
                Log($"pnputil /restart-device timed out after {PnputilTimeout.TotalSeconds:0.#}s; killing the process tree.");
                TryKill(process);
                return new NvidiaPlatformControllerRestartResult(
                    false, -1, $"pnputil timed out after {PnputilTimeout.TotalSeconds:0.#}s.");
            }

            process.WaitForExit();
            var detail = $"{outputTask.GetAwaiter().GetResult()}\n{errorTask.GetAwaiter().GetResult()}".Trim();
            // pnputil returns exit code 0 even for "Access is denied", so the exit code
            // alone is not a success signal. Keep the raw output in the diagnostic log.
            var success = process.ExitCode == 0 &&
                detail.Contains(SuccessMarker, StringComparison.OrdinalIgnoreCase);
            Log($"NVIDIA platform controller restart: success={success} exitCode={process.ExitCode} detail={detail}");

            return success
                ? new NvidiaPlatformControllerRestartResult(true, 0, null)
                : new NvidiaPlatformControllerRestartResult(false, process.ExitCode, detail);
        }
        catch (Exception exception) when (
            exception is Win32Exception or InvalidOperationException or UnauthorizedAccessException)
        {
            Log($"NVIDIA platform controller restart failed: {exception.GetType().Name}: {exception.Message}");
            return new NvidiaPlatformControllerRestartResult(false, -1, exception.Message);
        }
        finally
        {
            process?.Dispose();
        }
    }

    public static int? TryRunElevatedCommand(IReadOnlyList<string> args)
    {
        if (args.Count == 0 ||
            !StringComparer.Ordinal.Equals(args[0], ElevatedHelperCommand))
        {
            return null;
        }

        return RestartPlatformController().Success ? 0 : 1;
    }

    private static async Task<bool> RunElevatedHelperAsync()
    {
        var executablePath = Path.Combine(AppContext.BaseDirectory, "OpenSynapse.App.exe");
        if (!File.Exists(executablePath))
        {
            executablePath = Environment.ProcessPath ?? string.Empty;
        }

        if (executablePath.Length == 0)
        {
            return false;
        }

        var startInfo = new ProcessStartInfo
        {
            FileName = executablePath,
            UseShellExecute = true,
            Verb = "runas",
            WindowStyle = ProcessWindowStyle.Hidden,
            WorkingDirectory = AppContext.BaseDirectory,
        };
        startInfo.ArgumentList.Add(ElevatedHelperCommand);

        Process? process = null;
        using var timeout = new CancellationTokenSource(ElevatedHelperTimeout);
        try
        {
            Log("HyperBoost power ceiling recovery: starting the elevated helper (a UAC prompt may appear).");
            var start = Task.Run(() => Process.Start(startInfo));
            try
            {
                process = await start.WaitAsync(timeout.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // The UAC prompt owns the blocked start; dispose the process if the
                // prompt is answered after we already gave up on it.
                _ = start.ContinueWith(static task =>
                {
                    if (task.Status == TaskStatus.RanToCompletion) task.Result?.Dispose();
                }, CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
                throw;
            }

            if (process is null)
            {
                Log("HyperBoost power ceiling recovery: the elevated helper could not be started.");
                return false;
            }

            await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
            Log($"HyperBoost power ceiling recovery: the elevated helper exited with code {process.ExitCode}.");
            return process.ExitCode == 0;
        }
        catch (OperationCanceledException)
        {
            Log($"HyperBoost power ceiling recovery: the elevated helper did not finish within " +
                $"{ElevatedHelperTimeout.TotalSeconds:0.#}s (UAC unanswered or helper stuck); abandoning it.");
            if (process is not null) TryKill(process);
            return false;
        }
        catch (Win32Exception exception) when (exception.NativeErrorCode == 1223)
        {
            Log("HyperBoost power ceiling recovery: the UAC prompt was declined.");
            return false;
        }
        catch (Exception exception)
        {
            Log($"HyperBoost power ceiling recovery: the elevated helper failed: {exception.GetType().Name}: {exception.Message}");
            return false;
        }
        finally
        {
            process?.Dispose();
        }
    }

    private static void TryKill(Process process)
    {
        try
        {
            process.Kill(entireProcessTree: true);
        }
        catch (Exception exception) when (
            exception is InvalidOperationException or Win32Exception or NotSupportedException)
        {
        }
    }

    private static void Log(string message) =>
        LocalDiagnosticLog.Default.TryWrite(DiagnosticSource, message);
}

public readonly record struct NvidiaPlatformControllerRestartResult(bool Success, int ExitCode, string? Error);
