using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using OpenSynapse.Core.Devices;
using OpenSynapse.Windows.Lifecycle;

namespace OpenSynapse.Windows.Devices;

public readonly record struct KeyboardGamepadStatus(
    bool Present,
    bool Disabled,
    int DeviceCount,
    string? Error);

/// <summary>
/// Razer's analog keyboards expose a HID game-controller collection alongside the
/// keyboard. The firmware report-mode switch stops analog reports, but the Windows
/// device node stays visible and older games still enumerate it as a gamepad. This
/// helper disables and re-enables only the game-controller nodes that belong to an
/// analog Razer keyboard, leaving real controllers and the keyboard itself alone.
/// </summary>
public static class RazerKeyboardGamepadDevice
{
    private const int DigcfPresent = 0x2;
    private const int DigcfAllClasses = 0x4;
    private const int SpdrpDeviceDesc = 0x0;
    private const int SpdrpHardwareId = 0x1;
    private const int SpdrpClass = 0x9;
    private const uint DnHasProblem = 0x400;
    private const uint CmProbDisabled = 22;
    private const int CrSuccess = 0;
    private const int MaximumAncestorDepth = 16;
    private static readonly Guid ContainerIdProperty = new("8C7ED206-3F8A-4827-B3AB-AE9E1FAEFC6C");
    private const string HelperSwitch = "--set-keyboard-gamepad";

    public static KeyboardGamepadStatus GetStatus()
    {
        var devices = EnumerateDevices();
        if (devices.Error is not null)
        {
            return new KeyboardGamepadStatus(false, false, 0, devices.Error);
        }

        var targets = FindTargets(devices.Items);
        return new KeyboardGamepadStatus(
            targets.Count > 0,
            targets.Count > 0 && targets.All(device => device.Disabled),
            targets.Count,
            null);
    }

    public static async Task<KeyboardGamepadStatus> SetEnabledAsync(
        bool enabled,
        CancellationToken cancellationToken = default)
    {
        var devices = EnumerateDevices();
        if (devices.Error is not null)
        {
            return new KeyboardGamepadStatus(false, false, 0, devices.Error);
        }

        var targets = FindTargets(devices.Items);
        if (targets.Count == 0)
        {
            return new KeyboardGamepadStatus(
                false,
                false,
                0,
                "No Razer analog-keyboard controller device is present.");
        }

        foreach (var target in targets)
        {
            if (target.Disabled == !enabled)
            {
                continue;
            }

            var error = await RunPnPUtilAsync(
                target.InstanceId,
                enabled ? "/enable-device" : "/disable-device",
                cancellationToken).ConfigureAwait(false);
            if (error is not null)
            {
                return new KeyboardGamepadStatus(true, !enabled, targets.Count, error);
            }
        }

        // The device tree settles asynchronously; give it a moment before reporting
        // the readback so the toggle does not immediately flip back.
        await Task.Delay(TimeSpan.FromMilliseconds(350), cancellationToken).ConfigureAwait(false);
        return GetStatus();
    }

    /// <summary>
    /// Prefer the machine service so an installed build changes the device without
    /// a prompt. Portable builds fall back to one elevated helper invocation.
    /// </summary>
    public static async Task<bool?> SetEnabledWithFallbackAsync(
        bool enabled,
        CancellationToken cancellationToken = default)
    {
        var serviceResult = await OpenSynapseServiceClient
            .TrySetKeyboardGamepadEnabledAsync(enabled, cancellationToken)
            .ConfigureAwait(false);
        if (serviceResult is not null)
        {
            return serviceResult;
        }

        var executablePath = Environment.ProcessPath;
        if (string.IsNullOrWhiteSpace(executablePath) || !File.Exists(executablePath))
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
        startInfo.ArgumentList.Add(HelperSwitch);
        startInfo.ArgumentList.Add(enabled ? "on" : "off");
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
        catch (Exception exception) when (
            exception is Win32Exception or InvalidOperationException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>Called from Program.Main before WinUI starts.</summary>
    public static int? TryRunElevatedCommand(IReadOnlyList<string> args)
    {
        if (args.Count == 0 ||
            !StringComparer.Ordinal.Equals(args[0], HelperSwitch))
        {
            return null;
        }

        if (args.Count != 2 || args[1] is not ("on" or "off"))
        {
            return 1;
        }

        var enable = StringComparer.OrdinalIgnoreCase.Equals(args[1], "on");
        var result = SetEnabledAsync(enable, CancellationToken.None).GetAwaiter().GetResult();
        return result.Error is null && result.Disabled == !enable ? 0 : 1;
    }

    private static List<DeviceRecord> FindTargets(IReadOnlyList<DeviceRecord> devices)
    {
        var keyboardContainers = devices
            .Where(IsKeyboardNode)
            .Select(device => device.ContainerId)
            .Where(container => container != Guid.Empty)
            .ToHashSet();

        var targets = new List<DeviceRecord>();
        foreach (var device in devices)
        {
            if (!IsGameControllerCandidate(device) || !BelongsToKeyboard(device, keyboardContainers))
            {
                continue;
            }

            targets.Add(device);
        }

        return targets;
    }

    private static bool IsKeyboardNode(DeviceRecord device) =>
        IsRazerAnalogKeyboardId(device.InstanceId) ||
        device.HardwareIds.Any(IsRazerAnalogKeyboardId);

    private static bool BelongsToKeyboard(DeviceRecord device, HashSet<Guid> keyboardContainers)
    {
        if (IsKeyboardNode(device))
        {
            return true;
        }

        if (device.ContainerId != Guid.Empty && keyboardContainers.Contains(device.ContainerId))
        {
            return true;
        }

        return EnumerateAncestorIds(device.InstanceId).Any(IsRazerAnalogKeyboardId);
    }

    private static bool IsGameControllerCandidate(DeviceRecord device)
    {
        if (device.HardwareIds.Any(id =>
                id.Contains("HID_DEVICE_SYSTEM_GAME", StringComparison.OrdinalIgnoreCase) ||
                id.Contains("HID_DEVICE_SYSTEM_JOYSTICK", StringComparison.OrdinalIgnoreCase)))
        {
            return true;
        }

        if (string.Equals(device.ClassName, "XnaComposite", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(device.ClassName, "XboxComposite", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return device.Description?.Contains(
            "hid_device_system_game", StringComparison.OrdinalIgnoreCase) == true;
    }

    private static bool IsRazerAnalogKeyboardId(string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return false;
        }

        const string prefix = "VID_1532&PID_";
        var index = value.IndexOf(prefix, StringComparison.OrdinalIgnoreCase);
        if (index < 0)
        {
            return false;
        }

        var start = index + prefix.Length;
        if (start + 4 > value.Length ||
            !ushort.TryParse(
                value.AsSpan(start, 4),
                NumberStyles.HexNumber,
                CultureInfo.InvariantCulture,
                out var productId))
        {
            return false;
        }

        return RazerAnalogActuationCatalog.IsSupported(productId);
    }

    private static IEnumerable<string> EnumerateAncestorIds(string instanceId)
    {
        if (NativeMethods.CM_Locate_DevNodeW(out var device, instanceId, 0) != CrSuccess)
        {
            yield break;
        }

        for (var depth = 0; depth < MaximumAncestorDepth; depth++)
        {
            if (NativeMethods.CM_Get_Parent(out var parent, device, 0) != CrSuccess || parent == 0)
            {
                yield break;
            }

            if (TryGetDeviceId(parent, out var parentId))
            {
                yield return parentId;
            }

            device = parent;
        }
    }

    private static bool TryGetDeviceId(uint device, out string instanceId)
    {
        var buffer = new char[512];
        if (NativeMethods.CM_Get_Device_IDW(device, buffer, buffer.Length, 0) != CrSuccess)
        {
            instanceId = string.Empty;
            return false;
        }

        var terminator = Array.IndexOf(buffer, '\0');
        instanceId = new string(buffer, 0, terminator >= 0 ? terminator : buffer.Length);
        return instanceId.Length > 0;
    }

    private static (IReadOnlyList<DeviceRecord> Items, string? Error) EnumerateDevices()
    {
        var set = NativeMethods.SetupDiGetClassDevs(
            IntPtr.Zero,
            null,
            IntPtr.Zero,
            DigcfPresent | DigcfAllClasses);
        if (set == new IntPtr(-1))
        {
            return ([], "Could not enumerate the Windows device tree.");
        }

        var devices = new List<DeviceRecord>();
        try
        {
            var info = new SpDevinfoData { Size = Marshal.SizeOf<SpDevinfoData>() };
            for (uint index = 0; NativeMethods.SetupDiEnumDeviceInfo(set, index, ref info); index++)
            {
                var instanceId = InstanceId(set, ref info);
                if (instanceId is null)
                {
                    continue;
                }

                devices.Add(new DeviceRecord(
                    instanceId,
                    MultiSzProperty(set, ref info, SpdrpHardwareId),
                    StringProperty(set, ref info, SpdrpDeviceDesc),
                    StringProperty(set, ref info, SpdrpClass),
                    ContainerId(info.DeviceInstance),
                    IsDisabled(info.DeviceInstance)));
            }
        }
        finally
        {
            _ = NativeMethods.SetupDiDestroyDeviceInfoList(set);
        }

        return (devices, null);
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

    private static string? StringProperty(IntPtr set, ref SpDevinfoData info, int property)
    {
        var buffer = new byte[4096];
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

    private static IReadOnlyList<string> MultiSzProperty(
        IntPtr set,
        ref SpDevinfoData info,
        int property)
    {
        var buffer = new byte[8192];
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
            return [];
        }

        return Encoding.Unicode.GetString(buffer, 0, size)
            .Split('\0', StringSplitOptions.RemoveEmptyEntries)
            .Select(value => value.Trim())
            .Where(value => value.Length > 0)
            .ToArray();
    }

    private static Guid ContainerId(uint deviceInstance)
    {
        var key = new DevPropKey { FormatId = ContainerIdProperty, PropertyId = 2 };
        var buffer = new byte[16];
        var size = (uint)buffer.Length;
        return NativeMethods.CM_Get_DevNode_PropertyW(
                deviceInstance,
                ref key,
                out var propertyType,
                buffer,
                ref size,
                0) == CrSuccess &&
            propertyType == 13 &&
            size == buffer.Length
                ? new Guid(buffer)
                : Guid.Empty;
    }

    private static bool IsDisabled(uint deviceInstance) =>
        NativeMethods.CM_Get_DevNode_Status(
            out var status,
            out var problem,
            deviceInstance,
            0) == CrSuccess &&
        (status & DnHasProblem) != 0 &&
        problem == CmProbDisabled;

    private static async Task<string?> RunPnPUtilAsync(
        string instanceId,
        string command,
        CancellationToken cancellationToken)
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

        using var process = Process.Start(startInfo);
        if (process is null)
        {
            return "pnputil could not be started.";
        }

        var output = process.StandardOutput.ReadToEndAsync(cancellationToken);
        var error = process.StandardError.ReadToEndAsync(cancellationToken);
        await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
        var detail = string.Join(
            " ",
            new[] { await output.ConfigureAwait(false), await error.ConfigureAwait(false) }
                .Select(text => text.Trim())
                .Where(text => text.Length > 0));
        if (process.ExitCode == 0)
        {
            return null;
        }

        return detail.Length == 0
            ? $"pnputil exited with code {process.ExitCode}."
            : $"pnputil exited with code {process.ExitCode}: {detail}";
    }

    private sealed record DeviceRecord(
        string InstanceId,
        IReadOnlyList<string> HardwareIds,
        string? Description,
        string? ClassName,
        Guid ContainerId,
        bool Disabled);

    [StructLayout(LayoutKind.Sequential)]
    private struct SpDevinfoData
    {
        public int Size;
        public Guid ClassGuid;
        public uint DeviceInstance;
        public IntPtr Reserved;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DevPropKey
    {
        public Guid FormatId;
        public uint PropertyId;
    }

    private static class NativeMethods
    {
        [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        internal static extern IntPtr SetupDiGetClassDevs(
            IntPtr classGuid,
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
            uint flags);

        [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
        internal static extern int CM_Locate_DevNodeW(
            out uint deviceInstance,
            string instanceId,
            uint flags);

        [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
        internal static extern int CM_Get_DevNode_PropertyW(
            uint deviceInstance,
            ref DevPropKey propertyKey,
            out uint propertyType,
            [Out] byte[] buffer,
            ref uint bufferSize,
            uint flags);

        [DllImport("cfgmgr32.dll")]
        internal static extern int CM_Get_Parent(
            out uint parentDeviceInstance,
            uint deviceInstance,
            uint flags);

        [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
        internal static extern int CM_Get_Device_IDW(
            uint deviceInstance,
            [Out] char[] buffer,
            int bufferLength,
            uint flags);
    }
}
