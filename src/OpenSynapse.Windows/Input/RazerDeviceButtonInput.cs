using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;
using OpenSynapse.Core.Devices;
using OpenSynapse.Core.Macros;
using OpenSynapse.Windows.Devices;

namespace OpenSynapse.Windows.Input;

/// <summary>
/// Receives keyboard reports from Razer devices through the shared Raw Input
/// router. The low-level hook cannot tell which device sent a key; the Raw Input
/// device path can. Naga side plates get their stable 1-12 names, while every other
/// Razer key is exposed as a device-scoped trigger.
/// </summary>
internal sealed class RazerDeviceButtonInput : IDisposable
{
    private const ushort RiKeyBreak = 0x0001;
    private const ushort RiKeyE0 = 0x0002;
    private const long FailedDeviceRetryMilliseconds = 5_000;

    private const uint FileShareReadWrite = 0x00000003;
    private const uint OpenExisting = 3;
    private const uint RazerVendorId = 0x1532;

    private readonly Action<MacroInput, bool> _handler;
    private readonly Action<string>? _log;
    private readonly Func<bool>? _suspended;
    private readonly Dictionary<string, RazerDeviceInfo?> _devices =
        new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, long> _failedDeviceAt =
        new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, HashSet<int>> _pressed = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, HashSet<int>> _pressedExtraMouseButtons =
        new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _loggedExtraMouseDevices = new(StringComparer.OrdinalIgnoreCase);
    private IDisposable? _subscription;
    private bool _started;
    private bool _disposed;

    internal RazerDeviceButtonInput(Action<MacroInput, bool> handler, Action<string>? log = null,
        Func<bool>? suspended = null)
    {
        _handler = handler ?? throw new ArgumentNullException(nameof(handler));
        _log = log;
        _suspended = suspended;
    }

    public void Start()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_started)
        {
            throw new InvalidOperationException("Razer device-button input is already running.");
        }

        // RawInputRouter owns the process's single keyboard registration. Registering
        // here directly would take the stream away from the Blade lighting adapter and
        // leave the keyboard's per-key lights dark.
        _subscription = RawInputRouter.Subscribe(ProcessFrame);
        _started = true;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _subscription?.Dispose();
        _subscription = null;
        _pressed.Clear();
        _pressedExtraMouseButtons.Clear();
        _started = false;
    }

    private void ProcessFrame(RawInputFrame frame)
    {
        if (_disposed)
        {
            return;
        }
        if (_suspended?.Invoke() == true)
        {
            _pressed.Clear();
            _pressedExtraMouseButtons.Clear();
            return;
        }

        if (frame.IsMouse)
        {
            return;
        }

        if (frame.IsHid)
        {
            ProcessExtraMouseButtons(frame);
            return;
        }

        var devicePath = frame.DevicePath;
        if (string.IsNullOrEmpty(devicePath) || GetDevice(devicePath) is not { } device)
        {
            return;
        }

        var sideButton = device.IsNaga
            ? RazerNagaSideButtons.FromKeyboard(frame.VirtualKey, frame.MakeCode)
            : 0;
        var isDown = (frame.Flags & RiKeyBreak) == 0;
        if (sideButton != 0)
        {
            if (!UpdatePressed(devicePath, sideButton, isDown))
            {
                return;
            }

            _handler(new MacroInput
            {
                Kind = MacroInputKind.NagaSideButton,
                DeviceId = RazerProductAliases.Canonical(device.ProductId),
                InstanceId = device.InstanceId,
                DeviceName = device.DisplayName,
                SideButton = sideButton,
            }, isDown);
            return;
        }

        var control = 0x10000 | (frame.VirtualKey != 0 ? frame.VirtualKey : frame.MakeCode);
        if (control == 0x10000 || !UpdatePressed(devicePath, control, isDown))
        {
            return;
        }

        _handler(new MacroInput
        {
            Kind = MacroInputKind.DeviceButton,
            DeviceId = device.ProductId,
            DeviceName = device.DisplayName,
            VirtualKey = frame.VirtualKey == 0 ? 0xFF : frame.VirtualKey,
            ScanCode = frame.MakeCode,
            Extended = (frame.Flags & RiKeyE0) != 0,
        }, isDown);
    }

    private void ProcessExtraMouseButtons(RawInputFrame frame)
    {
        if (frame.UsagePage != 0x0001 ||
            frame.Usage != 0x0002 ||
            frame.ExtraButtons is not { } buttons ||
            !RazerMouseMacroTriggerResolver.SupportsExtraMouseButtons(frame.ProductId))
        {
            return;
        }

        if (_loggedExtraMouseDevices.Add(frame.DevicePath))
        {
            _log?.Invoke(
                $"Razer extra mouse buttons: listening {frame.DevicePath} pid=0x{frame.ProductId:X4}");
        }

        var current = new HashSet<int>(buttons);
        int[]? releases = null;
        int[]? presses = null;
        if (!_pressedExtraMouseButtons.TryGetValue(frame.DevicePath, out var pressed))
        {
            pressed = [];
            _pressedExtraMouseButtons[frame.DevicePath] = pressed;
        }
        if (!pressed.SetEquals(current))
        {
            releases = pressed.Except(current).Order().ToArray();
            presses = current.Except(pressed).Order().ToArray();
            pressed.Clear();
            pressed.UnionWith(current);
        }

        if (releases is null || presses is null)
        {
            return;
        }
        PhysicalInputTracker.NoteMouse();

        foreach (var button in releases)
        {
            _handler(new MacroInput
            {
                Kind = MacroInputKind.MouseButton,
                MouseButton = button,
            }, false);
        }
        foreach (var button in presses)
        {
            _handler(new MacroInput
            {
                Kind = MacroInputKind.MouseButton,
                MouseButton = button,
            }, true);
        }
    }

    private bool UpdatePressed(string devicePath, int sideButton, bool isDown)
    {
        if (!_pressed.TryGetValue(devicePath, out var keys))
        {
            keys = [];
            _pressed[devicePath] = keys;
        }

        return isDown ? keys.Add(sideButton) : keys.Remove(sideButton);
    }

    private RazerDeviceInfo? GetDevice(string devicePath)
    {
        if (_devices.TryGetValue(devicePath, out var known))
        {
            return known;
        }

        var now = Environment.TickCount64;
        if (_failedDeviceAt.TryGetValue(devicePath, out var failedAt) &&
            now - failedAt < FailedDeviceRetryMilliseconds)
        {
            return null;
        }

        var device = ProbeDevice(devicePath);
        if (device is null)
        {
            // A device can be busy while it reconnects. Back off briefly
            // instead of probing every key from a non-Razer keyboard.
            _failedDeviceAt[devicePath] = now;
            return null;
        }

        _failedDeviceAt.Remove(devicePath);
        _devices[devicePath] = device;
        return device;
    }

    internal static bool IsSupportedDevice(ushort vendorId, ushort productId) =>
        vendorId == RazerVendorId || RazerNagaSideButtons.IsNaga(vendorId, productId, null);

    private static RazerDeviceInfo? ProbeDevice(string devicePath)
    {
        var parsed = DeviceIdParser.TryParse(
            devicePath,
            out var parsedVendorId,
            out var parsedProductId) &&
            IsSupportedDevice(parsedVendorId, parsedProductId) &&
            parsedProductId != 0;

        using var handle = CreateFile(
            devicePath,
            0,
            FileShareReadWrite,
            0,
            OpenExisting,
            0,
            0);
        if (handle.IsInvalid)
        {
            return parsed
                ? CreateDeviceInfo(devicePath, parsedVendorId, parsedProductId, null)
                : null;
        }

        var attributes = new HidAttributes
        {
            Size = checked((uint)Marshal.SizeOf<HidAttributes>()),
        };
        if (!HidD_GetAttributes(handle, ref attributes))
        {
            return parsed
                ? CreateDeviceInfo(devicePath, parsedVendorId, parsedProductId, null)
                : null;
        }

        if (!IsSupportedDevice(attributes.VendorId, attributes.ProductId))
        {
            return null;
        }

        var product = new byte[256];
        var productName = HidD_GetProductString(handle, product, product.Length)
            ? DecodeHidString(product)
            : null;
        return CreateDeviceInfo(devicePath, attributes.VendorId, attributes.ProductId, productName);
    }

    private static RazerDeviceInfo CreateDeviceInfo(
        string devicePath, ushort vendorId, ushort productId, string? productName)
    {
        var isNaga = RazerNagaSideButtons.IsNaga(vendorId, productId, productName);
        string? physicalKey = null;
        if (isNaga)
        {
            var identity = RazerFilterInfBinder.TryGetHidRegistryInstanceId(devicePath) is { } instanceId
                ? WindowsHidDiscovery.GetDeviceIdentity(instanceId) : default;
            physicalKey = WindowsHidDiscovery.GetPhysicalDeviceKey(devicePath,
                Guid.TryParse(identity.ContainerId, out var container) ? container : null,
                identity.UsbParentDeviceId);
        }
        return new RazerDeviceInfo(productId, productName, isNaga, physicalKey);
    }

    private static string DecodeHidString(byte[] buffer)
    {
        var value = Encoding.Unicode.GetString(buffer);
        var terminator = value.IndexOf('\0');
        return (terminator >= 0 ? value[..terminator] : value).Trim();
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct HidAttributes
    {
        internal uint Size;
        internal ushort VendorId;
        internal ushort ProductId;
        internal ushort VersionNumber;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFile(
        string fileName,
        uint desiredAccess,
        uint shareMode,
        nint securityAttributes,
        uint creationDisposition,
        uint flagsAndAttributes,
        nint templateFile);

    [DllImport("hid.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool HidD_GetAttributes(
        SafeFileHandle device,
        ref HidAttributes attributes);

    [DllImport("hid.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool HidD_GetProductString(
        SafeFileHandle device,
        [Out] byte[] buffer,
        int bufferLength);

    private readonly record struct RazerDeviceInfo(
        ushort ProductId,
        string? ProductName,
        bool IsNaga,
        string? InstanceId)
    {
        internal string DisplayName => string.IsNullOrWhiteSpace(ProductName)
            ? $"Razer {ProductId:X4}"
            : ProductName;
    }
}
