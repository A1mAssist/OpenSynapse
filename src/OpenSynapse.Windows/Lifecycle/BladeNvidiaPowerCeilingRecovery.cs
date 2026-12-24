using System.ComponentModel;
using System.Diagnostics;
using OpenSynapse.Core.Devices;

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
    /// Best-effort recovery after the EC has accepted Hyperboost. The machine-wide
    /// service is tried first. Per-user and portable installs fall back to restarting
    /// this executable elevated for the helper command, which may ask for UAC once.
    /// A failed attempt must never turn a completed mode switch into an error.
    /// </summary>
    public static async Task<bool> TryRecoverAfterHyperboostAsync(
        IReadOnlyList<DeviceDescriptor> devices,
        CancellationToken cancellationToken = default)
    {
        if (!IsAffectedBlade(devices))
        {
            return false;
        }

        try
        {
            var served = await OpenSynapseServiceClient
                .TryRestartNvidiaPlatformControllerAsync(cancellationToken)
                .ConfigureAwait(false);
            if (served is not null)
            {
                return served.Value;
            }

            return await RunElevatedHelperAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception)
        {
            return false;
        }
    }

    public static NvidiaPlatformControllerRestartResult RestartPlatformController()
    {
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

            using var process = Process.Start(startInfo) ??
                throw new InvalidOperationException("pnputil could not be started.");
            var output = process.StandardOutput.ReadToEnd();
            var error = process.StandardError.ReadToEnd();
            process.WaitForExit();
            var detail = $"{output}\n{error}".Trim();
            // pnputil returns exit code 0 even for "Access is denied", so the exit code
            // alone is not a success signal.
            if (process.ExitCode == 0 &&
                detail.Contains("Device restarted successfully", StringComparison.OrdinalIgnoreCase))
            {
                return new NvidiaPlatformControllerRestartResult(true, 0, null);
            }

            return new NvidiaPlatformControllerRestartResult(false, process.ExitCode, detail);
        }
        catch (Exception exception) when (
            exception is Win32Exception or InvalidOperationException or UnauthorizedAccessException)
        {
            return new NvidiaPlatformControllerRestartResult(false, -1, exception.Message);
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

    private static async Task<bool> RunElevatedHelperAsync(CancellationToken cancellationToken)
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
        try
        {
            using var process = Process.Start(startInfo);
            if (process is null)
            {
                return false;
            }

            await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
            return process.ExitCode == 0;
        }
        catch (Win32Exception exception) when (exception.NativeErrorCode == 1223)
        {
            return false;
        }
    }
}

public readonly record struct NvidiaPlatformControllerRestartResult(bool Success, int ExitCode, string? Error);
