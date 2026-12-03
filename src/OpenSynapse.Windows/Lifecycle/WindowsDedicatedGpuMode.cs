using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using OpenSynapse.Core.Displays;
using OpenSynapse.Windows.Displays;

namespace OpenSynapse.Windows.Lifecycle;

public sealed record DedicatedGpuModeStatus(
    bool IsSupported,
    bool IsActive,
    bool CanChange,
    DedicatedGpuModeBlockReason BlockReason,
    DedicatedGpuDeviceState DeviceState = DedicatedGpuDeviceState.Enabled,
    int ProblemCode = 0);

public enum DedicatedGpuSwitchOutcome
{
    Success,
    RestartRequired,
    Cancelled,
    Blocked,
    NoDevice,
    Failed,
    DeviceFaulted,
}

public readonly record struct DedicatedGpuSwitchResult(
    DedicatedGpuSwitchOutcome Outcome,
    int ExitCode = 0);

internal sealed class DedicatedGpuOperationUncertainException(string message, Exception? inner = null)
    : Exception(message, inner)
{
    internal const int PendingError = 997;
}

/// <summary>
/// The conservative integrated-graphics mode: disable the NVIDIA display adapter
/// with Windows' own PnP tool, exactly as Device Manager does. It is not a MUX
/// switch. The helper process runs before WinUI starts so UAC can relaunch this
/// executable without opening a second app window.
/// </summary>
public static class WindowsDedicatedGpuMode
{
    private const string HelperSwitch = "--set-dedicated-gpu";
    private const string HelperRestart = "--restart-dedicated-gpu";
    private const int HelperSuccess = 0;
    private const int HelperFailed = 1;
    private const int HelperRestartRequired = 2;
    private const int HelperNoDevice = 3;
    private const int HelperBlocked = 4;
    private const int UserCancelled = 1223;
    private const int RecoveryPollAttempts = 6;
    private static readonly TimeSpan RecoveryPollInterval = TimeSpan.FromMilliseconds(500);

    public static DedicatedGpuModeStatus GetStatus()
    {
        try
        {
            var adapters = WindowsDisplayAdapters.FindAll();
            var discreteAdapters = adapters.Where(adapter => adapter.IsNvidia).ToArray();
            if (discreteAdapters.Length != 1)
            {
                return Unsupported(DedicatedGpuModeBlockReason.NoDiscreteGraphics);
            }

            var integratedAdapters = adapters.Where(adapter => adapter.IsIntegratedCandidate).ToArray();
            if (integratedAdapters.Length != 1)
            {
                return Unsupported(DedicatedGpuModeBlockReason.NoIntegratedGraphics);
            }

            var discrete = discreteAdapters[0];
            var topology = WindowsDisplayTopology.Read();
            var internalUsesDiscrete = topology.InternalAdapterName is { } internalAdapter &&
                WindowsDisplayTopology.IsDiscreteAdapter(internalAdapter, discrete.Name);
            var snapshot = new DedicatedGpuModeSnapshot(
                HasIntegratedGraphics: true,
                HasDiscreteGraphics: true,
                DiscreteGpuState: discrete.State,
                DisplayTopologyKnown: topology.IsKnown,
                HasActiveInternalDisplay: topology.HasActiveInternalDisplay,
                InternalDisplayRouteKnown: topology.InternalDisplayRouteKnown,
                InternalDisplayUsesDiscreteGpu: internalUsesDiscrete,
                HasExternalDisplay: topology.HasExternalDisplay);
            var reason = DedicatedGpuModePolicy.GetBlockReason(snapshot);

            return new DedicatedGpuModeStatus(
                IsSupported: DedicatedGpuModePolicy.IsSupported(snapshot),
                IsActive: discrete.State.IsDisabled(),
                CanChange: reason == DedicatedGpuModeBlockReason.None,
                BlockReason: reason,
                DeviceState: discrete.State,
                ProblemCode: discrete.ProblemCode);
        }
        catch (Exception exception) when (
            exception is Win32Exception or InvalidOperationException or UnauthorizedAccessException)
        {
            return Unsupported(DedicatedGpuModeBlockReason.DisplayTopologyUnavailable);
        }
    }

    /// <summary>
    /// Performs the PnP change in the current process. The OpenSynapse service runs this
    /// as LocalSystem; the UAC helper uses the same path after elevation.
    /// </summary>
    public static DedicatedGpuSwitchResult SetEnabledDirect(
        bool enabled,
        bool validateDisplayPolicy = true)
    {
        try
        {
            var adapters = WindowsDisplayAdapters.FindAll();
            var discrete = adapters
                .Where(adapter => adapter.IsNvidia)
                .ToArray();
            if (discrete.Length != 1)
            {
                return new DedicatedGpuSwitchResult(DedicatedGpuSwitchOutcome.NoDevice);
            }

            // A faulted adapter is neither enabled nor disabled, so it never counts as
            // already being in the requested state. The early return has to skip it,
            // otherwise disabling a faulted adapter would report success without
            // touching the device.
            if (DedicatedGpuModePolicy.IsAlreadyInState(discrete[0].State, enabled))
            {
                return new DedicatedGpuSwitchResult(DedicatedGpuSwitchOutcome.Success);
            }

            if (!enabled && discrete[0].State.IsFaulted())
            {
                // A faulted adapter is already stopped. Disabling it would not free
                // any power and would remove the restart that recovers it.
                return new DedicatedGpuSwitchResult(DedicatedGpuSwitchOutcome.DeviceFaulted);
            }

            if (!enabled)
            {
                if (validateDisplayPolicy)
                {
                    var status = GetStatus();
                    if (!status.IsSupported ||
                        status.BlockReason != DedicatedGpuModeBlockReason.None)
                    {
                        return new DedicatedGpuSwitchResult(DedicatedGpuSwitchOutcome.Blocked);
                    }
                }
                else if (adapters.Count(adapter => adapter.IsIntegratedCandidate) != 1)
                {
                    return new DedicatedGpuSwitchResult(DedicatedGpuSwitchOutcome.Blocked);
                }
            }

            return WindowsDisplayAdapters.SetEnabled(discrete[0].InstanceId, enabled) switch
            {
                0 => new DedicatedGpuSwitchResult(DedicatedGpuSwitchOutcome.Success),
                3010 => new DedicatedGpuSwitchResult(DedicatedGpuSwitchOutcome.RestartRequired),
                var exitCode => new DedicatedGpuSwitchResult(DedicatedGpuSwitchOutcome.Failed, exitCode),
            };
        }
        catch (Exception exception) when (
            exception is Win32Exception or InvalidOperationException or UnauthorizedAccessException)
        {
            return new DedicatedGpuSwitchResult(DedicatedGpuSwitchOutcome.Failed);
        }
    }

    /// <summary>
    /// Restarts a faulted discrete adapter so the driver gets another chance to
    /// start it. A device that failed with code 43 stays invisible until its driver
    /// is reloaded, which a device restart does.
    /// </summary>
    public static async Task<DedicatedGpuSwitchResult> RestartFaultedAsync(
        CancellationToken cancellationToken = default)
    {
        var status = GetStatus();
        if (!status.DeviceState.IsFaulted())
        {
            return new DedicatedGpuSwitchResult(DedicatedGpuSwitchOutcome.Success);
        }

        return await RestartForRecoveryAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Explicit recovery also restarts an enabled adapter whose display has stopped updating.</summary>
    public static Task<DedicatedGpuSwitchResult> RestartForRecoveryAsync(
        CancellationToken cancellationToken = default) =>
        RunRecoveryWithTimeoutAsync(() => RestartForRecoveryCoreAsync(cancellationToken));

    private static async Task<DedicatedGpuSwitchResult> RestartForRecoveryCoreAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var adapter = FindRecoveryAdapter();
        if (adapter is null) return new(DedicatedGpuSwitchOutcome.NoDevice);
        if (adapter.State.IsDisabled()) return new(DedicatedGpuSwitchOutcome.Blocked);

        if (await OpenSynapseServiceClient.TryRestartDeviceAsync(cancellationToken)
                .ConfigureAwait(false) is { } serviceResult)
        {
            return await AwaitRecoveryAsync(serviceResult, CancellationToken.None).ConfigureAwait(false);
        }

        var helperResult = await RunElevatedHelperAsync(
            () => StartElevatedHelper(HelperRestart), cancellationToken).ConfigureAwait(false);
        return await AwaitRecoveryAsync(helperResult, CancellationToken.None).ConfigureAwait(false);
    }

    internal static async Task<DedicatedGpuSwitchResult> RunRecoveryWithTimeoutAsync(
        Func<Task<DedicatedGpuSwitchResult>> restart, TimeSpan? timeout = null)
    {
        try
        {
            // A timed-out writer may still finish; callers must not retry or fall back to another writer.
            return await Task.Run(restart).WaitAsync(timeout ?? TimeSpan.FromSeconds(40)).ConfigureAwait(false);
        }
        catch (TimeoutException exception)
        {
            throw new DedicatedGpuOperationUncertainException("The GPU restart did not return a terminal result in time.", exception);
        }
    }

    private static WindowsDisplayAdapter? FindRecoveryAdapter()
    {
        var adapters = WindowsDisplayAdapters.FindAll().Where(adapter => adapter.IsNvidia).ToArray();
        return adapters.Length == 1 ? adapters[0] : null;
    }

    public static DedicatedGpuModeStatus GetRecoveryStatus()
    {
        try
        {
            var adapter = FindRecoveryAdapter();
            return adapter is null ? Unsupported(DedicatedGpuModeBlockReason.NoDiscreteGraphics)
                : new(true, adapter.State.IsDisabled(), !adapter.State.IsDisabled(),
                    DedicatedGpuModeBlockReason.None, adapter.State, adapter.ProblemCode);
        }
        catch (Exception exception) when (exception is Win32Exception or InvalidOperationException or UnauthorizedAccessException)
        {
            return Unsupported(DedicatedGpuModeBlockReason.NoDiscreteGraphics);
        }
    }

    /// <summary>
    /// Restarts the discrete adapter in the current process. The OpenSynapse service runs
    /// this as LocalSystem, which is what a device restart needs.
    /// </summary>
    public static DedicatedGpuSwitchResult RestartFaultedDirect()
    {
        try
        {
            var adapter = FindRecoveryAdapter();
            if (adapter is null)
            {
                return new DedicatedGpuSwitchResult(DedicatedGpuSwitchOutcome.NoDevice);
            }

            if (adapter.State.IsDisabled()) return new(DedicatedGpuSwitchOutcome.Blocked);
            return WindowsDisplayAdapters.Restart(adapter.InstanceId) switch
            {
                0 => new DedicatedGpuSwitchResult(DedicatedGpuSwitchOutcome.Success),
                3010 => new DedicatedGpuSwitchResult(DedicatedGpuSwitchOutcome.RestartRequired),
                var exitCode => new DedicatedGpuSwitchResult(DedicatedGpuSwitchOutcome.Failed, exitCode),
            };
        }
        catch (Exception exception) when (
            exception is Win32Exception or InvalidOperationException or UnauthorizedAccessException)
        {
            return new DedicatedGpuSwitchResult(DedicatedGpuSwitchOutcome.Failed);
        }
    }

    /// <summary>
    /// A restarted adapter needs a moment before the driver finishes loading, so the
    /// state is polled briefly instead of read once and reported as still faulted.
    /// </summary>
    private static Task<DedicatedGpuSwitchResult> AwaitRecoveryAsync(
        DedicatedGpuSwitchResult result,
        CancellationToken cancellationToken) =>
        AwaitRecoveryAsync(result, () => FindRecoveryAdapter()?.State,
            span => Task.Delay(span, cancellationToken));

    internal static async Task<DedicatedGpuSwitchResult> AwaitRecoveryAsync(
        DedicatedGpuSwitchResult result, Func<DedicatedGpuDeviceState?> readState, Func<TimeSpan, Task> delay)
    {
        if (result.Outcome != DedicatedGpuSwitchOutcome.Success)
        {
            return result;
        }

        for (var attempt = 0; attempt < RecoveryPollAttempts; attempt++)
        {
            await delay(RecoveryPollInterval).ConfigureAwait(false);
            if (readState() == DedicatedGpuDeviceState.Enabled)
            {
                return result;
            }
        }

        // The restart ran but the driver has not come back yet. The caller can
        // offer the restart again or ask for a system restart.
        return new DedicatedGpuSwitchResult(
            DedicatedGpuSwitchOutcome.RestartRequired,
            result.ExitCode);
    }

    public static async Task<DedicatedGpuSwitchResult> SetEnabledAsync(
        bool enabled,
        CancellationToken cancellationToken = default)
    {
        if (!enabled)
        {
            // LocalSystem cannot read the interactive display topology, so the
            // user-side process must recheck it immediately before the service call.
            var status = GetStatus();
            if (!status.IsSupported ||
                status.BlockReason != DedicatedGpuModeBlockReason.None)
            {
                return new DedicatedGpuSwitchResult(DedicatedGpuSwitchOutcome.Blocked);
            }
        }

        if (await OpenSynapseServiceClient.TrySetEnabledAsync(enabled, cancellationToken)
                .ConfigureAwait(false) is { } serviceResult)
        {
            return serviceResult;
        }

        return await RunElevatedHelperAsync(
            () => StartElevatedHelper(HelperSwitch, enabled ? "on" : "off"),
            cancellationToken).ConfigureAwait(false);
    }

    private static Task<DedicatedGpuSwitchResult>? StartElevatedHelper(string command, string? argument = null)
    {
        var executablePath = Path.Combine(AppContext.BaseDirectory, "OpenSynapse.App.exe");
        if (!File.Exists(executablePath))
        {
            executablePath = Environment.ProcessPath ?? string.Empty;
        }
        if (executablePath.Length == 0)
        {
            return null;
        }

        var startInfo = new ProcessStartInfo
        {
            FileName = executablePath,
            UseShellExecute = true,
            Verb = "runas",
            WindowStyle = ProcessWindowStyle.Hidden,
            WorkingDirectory = AppContext.BaseDirectory,
        };
        startInfo.ArgumentList.Add(command);
        if (argument is not null) startInfo.ArgumentList.Add(argument);
        var process = Process.Start(startInfo);
        return process is null ? null : WaitForHelperAsync(process);
    }

    internal static async Task<DedicatedGpuSwitchResult> RunElevatedHelperAsync(
        Func<Task<DedicatedGpuSwitchResult>?> start, CancellationToken cancellationToken)
    {
        if (cancellationToken.IsCancellationRequested)
            return new DedicatedGpuSwitchResult(DedicatedGpuSwitchOutcome.Cancelled);
        Task<DedicatedGpuSwitchResult>? completion;
        try
        {
            completion = start();
        }
        catch (Win32Exception exception) when (exception.NativeErrorCode == UserCancelled)
        {
            return new DedicatedGpuSwitchResult(DedicatedGpuSwitchOutcome.Cancelled);
        }
        catch (Exception exception) when (
            exception is Win32Exception or InvalidOperationException or UnauthorizedAccessException)
        {
            return new DedicatedGpuSwitchResult(DedicatedGpuSwitchOutcome.Failed);
        }
        if (completion is null) return new DedicatedGpuSwitchResult(DedicatedGpuSwitchOutcome.Failed);
        try
        {
            // Once dispatched, caller cancellation cannot abandon a hardware writer.
            return await completion.ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            throw new DedicatedGpuOperationUncertainException(
                "The elevated GPU helper was started but its terminal state is unknown.", exception);
        }
    }

    private static async Task<DedicatedGpuSwitchResult> WaitForHelperAsync(Process process)
    {
        using (process)
        {
            await process.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false);
            return new DedicatedGpuSwitchResult(process.ExitCode switch
            {
                HelperSuccess => DedicatedGpuSwitchOutcome.Success,
                HelperRestartRequired => DedicatedGpuSwitchOutcome.RestartRequired,
                HelperNoDevice => DedicatedGpuSwitchOutcome.NoDevice,
                HelperBlocked => DedicatedGpuSwitchOutcome.Blocked,
                _ => DedicatedGpuSwitchOutcome.Failed,
            }, process.ExitCode);
        }
    }

    /// <summary>
    /// Called from Program.Main before Velopack or WinUI starts. Returns null when
    /// the arguments are not the helper command, so normal startup continues.
    /// </summary>
    public static int? TryRunElevatedCommand(IReadOnlyList<string> args)
    {
        if (args.Count == 0)
        {
            return null;
        }

        if (StringComparer.Ordinal.Equals(args[0], HelperRestart))
        {
            if (args.Count != 1)
            {
                return HelperFailed;
            }

            return RestartFaultedDirect().Outcome switch
            {
                DedicatedGpuSwitchOutcome.Success => HelperSuccess,
                DedicatedGpuSwitchOutcome.RestartRequired => HelperRestartRequired,
                DedicatedGpuSwitchOutcome.NoDevice => HelperNoDevice,
                DedicatedGpuSwitchOutcome.Blocked => HelperBlocked,
                _ => HelperFailed,
            };
        }

        if (!StringComparer.Ordinal.Equals(args[0], HelperSwitch))
        {
            return null;
        }

        if (args.Count != 2 || args[1] is not ("on" or "off"))
        {
            return HelperFailed;
        }

        var enabled = StringComparer.OrdinalIgnoreCase.Equals(args[1], "on");
        return SetEnabledDirect(enabled).Outcome switch
        {
            DedicatedGpuSwitchOutcome.Success => HelperSuccess,
            DedicatedGpuSwitchOutcome.RestartRequired => HelperRestartRequired,
            DedicatedGpuSwitchOutcome.Blocked => HelperBlocked,
            DedicatedGpuSwitchOutcome.NoDevice => HelperNoDevice,
            _ => HelperFailed,
        };
    }

    private static DedicatedGpuModeStatus Unsupported(DedicatedGpuModeBlockReason reason) =>
        new(false, false, false, reason);
}

internal sealed record WindowsDisplayAdapter(
    string InstanceId,
    string Name,
    DedicatedGpuDeviceState State,
    int ProblemCode)
{
    public bool IsNvidia => InstanceId.Contains("VEN_10DE", StringComparison.OrdinalIgnoreCase);

    public bool IsIntegratedCandidate =>
        InstanceId.Contains("VEN_8086", StringComparison.OrdinalIgnoreCase) ||
        InstanceId.Contains("VEN_1002", StringComparison.OrdinalIgnoreCase);
}

internal static class WindowsDisplayAdapters
{
    private const int DigcfPresent = 0x2;
    private const int SpdrpDeviceDesc = 0x0;
    private const int SpdrpFriendlyName = 0xC;
    private const uint DnHasProblem = 0x400;
    private const int CrSuccess = 0;
    private static readonly Guid DisplayClass = new("4d36e968-e325-11ce-bfc1-08002be10318");

    public static IReadOnlyList<WindowsDisplayAdapter> FindAll()
    {
        var classGuid = DisplayClass;
        var set = NativeMethods.SetupDiGetClassDevs(
            ref classGuid,
            null,
            IntPtr.Zero,
            DigcfPresent);
        if (set == new IntPtr(-1))
        {
            return [];
        }

        var adapters = new List<WindowsDisplayAdapter>();
        try
        {
            var info = new SpDevinfoData { Size = Marshal.SizeOf<SpDevinfoData>() };
            for (uint index = 0; NativeMethods.SetupDiEnumDeviceInfo(set, index, ref info); index++)
            {
                var instanceId = InstanceId(set, ref info);
                if (instanceId is null ||
                    !instanceId.StartsWith("PCI\\", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var name = Property(set, ref info, SpdrpFriendlyName) ??
                    Property(set, ref info, SpdrpDeviceDesc) ??
                    "Display adapter";
                var problemCode = NativeMethods.CM_Get_DevNode_Status(
                    out var status,
                    out var problem,
                    info.DeviceInstance,
                    0) == CrSuccess &&
                    (status & DnHasProblem) != 0
                        ? (int)problem
                        : 0;
                adapters.Add(new WindowsDisplayAdapter(
                    instanceId,
                    name,
                    DedicatedGpuDeviceInfo.StateFromProblemCode(problemCode),
                    problemCode));
            }
        }
        finally
        {
            NativeMethods.SetupDiDestroyDeviceInfoList(set);
        }

        return adapters;
    }

    public static int SetEnabled(string instanceId, bool enabled)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(instanceId);

        return RunPnPUtil(instanceId, enabled ? "/enable-device" : "/disable-device");
    }

    /// <summary>
    /// Restarts the adapter so its driver is loaded again. Windows keeps a device
    /// that failed with code 43 out of the display list until this happens.
    /// </summary>
    public static int Restart(string instanceId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(instanceId);

        return RunPnPUtil(instanceId, "/restart-device");
    }

    private static int RunPnPUtil(string instanceId, string command)
    {
        var startInfo = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "pnputil.exe"))
        {
            CreateNoWindow = true,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        startInfo.ArgumentList.Add(command);
        startInfo.ArgumentList.Add(instanceId);

        using var process = Process.Start(startInfo) ??
            throw new InvalidOperationException("pnputil could not be started.");
        process.StandardOutput.ReadToEnd();
        process.StandardError.ReadToEnd();
        process.WaitForExit();
        return process.ExitCode;
    }

    private static string? InstanceId(IntPtr set, ref SpDevinfoData info)
    {
        var buffer = new StringBuilder(512);
        return NativeMethods.SetupDiGetDeviceInstanceId(
            set,
            ref info,
            buffer,
            buffer.Capacity,
            out _)
            ? buffer.ToString()
            : null;
    }

    private static string? Property(IntPtr set, ref SpDevinfoData info, int property)
    {
        var buffer = new byte[1024];
        if (!NativeMethods.SetupDiGetDeviceRegistryProperty(
                set,
                ref info,
                property,
                out _,
                buffer,
                buffer.Length,
                out var size) ||
            size < 2)
        {
            return null;
        }

        return Encoding.Unicode.GetString(buffer, 0, size).TrimEnd('\0');
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SpDevinfoData
    {
        public int Size;
        public Guid ClassGuid;
        public uint DeviceInstance;
        public IntPtr Reserved;
    }

    private static class NativeMethods
    {
        [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        internal static extern IntPtr SetupDiGetClassDevs(
            ref Guid classGuid,
            string? enumerator,
            IntPtr parent,
            int flags);

        [DllImport("setupapi.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool SetupDiEnumDeviceInfo(
            IntPtr deviceInfoSet,
            uint memberIndex,
            ref SpDevinfoData deviceInfoData);

        [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool SetupDiGetDeviceInstanceId(
            IntPtr deviceInfoSet,
            ref SpDevinfoData deviceInfoData,
            StringBuilder deviceInstanceId,
            int deviceInstanceIdSize,
            out int requiredSize);

        [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool SetupDiGetDeviceRegistryProperty(
            IntPtr deviceInfoSet,
            ref SpDevinfoData deviceInfoData,
            int property,
            out int propertyRegDataType,
            byte[] propertyBuffer,
            int propertyBufferSize,
            out int requiredSize);

        [DllImport("setupapi.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool SetupDiDestroyDeviceInfoList(IntPtr deviceInfoSet);

        [DllImport("cfgmgr32.dll")]
        internal static extern int CM_Get_DevNode_Status(
            out uint status,
            out uint problemNumber,
            uint deviceInstance,
            int flags);
    }
}
