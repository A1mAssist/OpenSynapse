using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;

namespace OpenSynapse.Windows.Input;

/// <summary>One decoded WM_INPUT frame; keyboard frames carry the scan code, HID frames the raw report.</summary>
internal readonly record struct RawInputFrame(
    string DevicePath,
    bool IsHid,
    ushort MakeCode,
    ushort Flags,
    ushort VirtualKey,
    byte[]? Report,
    ushort VendorId = 0,
    ushort ProductId = 0,
    ushort UsagePage = 0,
    ushort Usage = 0,
    int[]? ExtraButtons = null,
    bool IsMouse = false,
    ushort MouseFlags = 0,
    int DeltaX = 0,
    int DeltaY = 0,
    uint ExtraInformation = 0,
    int WheelDelta = 0);

/// <summary>
/// The single owner of this process's keyboard Raw Input registration. Windows keeps
/// one target window per usage page and usage, so a second registration silently takes
/// the stream away from the first: the macro layer's keyboard sink used to disconnect
/// the Blade lighting adapter from every key press. Consumers subscribe here.
/// </summary>
internal static class RawInputRouter
{
    internal readonly record struct HidUsage(ushort Page, ushort Usage);
    private const uint WmInput = 0x00FF;
    private const uint WmInputDeviceChange = 0x00FE;
    private const int GidcRemoval = 2;
    private const uint WmQuit = 0x0012;
    private const uint RidInput = 0x10000003;
    private const uint RidiDeviceName = 0x20000007;
    private const uint RimTypeMouse = 0;
    private const uint RimTypeKeyboard = 1;
    private const uint RimTypeHid = 2;
    private const uint RidevInputSink = 0x00000100;
    private const uint RidevRemove = 0x00000001;
    private const uint RidevPageOnly = 0x00000020;
    private const uint RidevDevNotify = 0x00002000;
    private const ushort RiMouseMoveAbsolute = 0x0001;
    private const ushort RiMouseHwheel = 0x0800;
    private const int StartTimeoutMilliseconds = 10_000;
    private static readonly nint MessageOnlyWindow = new(-3);

    private static readonly object Gate = new();
    private static readonly List<(int Id, Action<RawInputFrame> Handler)> Subscribers = [];
    private static readonly HashSet<int> MouseSubscribers = [];
    private static readonly Dictionary<int, HidUsage[]> AdditionalUsages = [];
    private static Host? _host;
    private static int _nextId;
    private static int _mouseSubscriberCount;
    private static Action<RawInputFrame>[] _handlers = [];
    private static Action<RawInputFrame>[] _mouseHandlers = [];

    internal static RawInputDevice[] CreateRegistration(nint target, bool removing) =>
    [
        new() { UsagePage = 0x01, Flags = removing ? RidevRemove | RidevPageOnly : RidevInputSink | RidevPageOnly | RidevDevNotify, Target = removing ? 0 : target },
        new() { UsagePage = 0x0C, Flags = removing ? RidevRemove | RidevPageOnly : RidevInputSink | RidevPageOnly | RidevDevNotify, Target = removing ? 0 : target },
    ];

    [StructLayout(LayoutKind.Sequential)]
    internal struct RawInputDevice
    {
        internal ushort UsagePage;
        internal ushort Usage;
        internal uint Flags;
        internal nint Target;
    }

    /// <param name="includeMouse">
    /// Mouse frames are parsed and dispatched only while at least one subscriber asks
    /// for them: pointing devices report far faster than keyboards, and every frame
    /// would otherwise allocate a subscriber snapshot for consumers that ignore them.
    /// </param>
    internal static IDisposable Subscribe(Action<RawInputFrame> handler, bool includeMouse = false,
        IReadOnlyCollection<HidUsage>? additionalUsages = null)
    {
        ArgumentNullException.ThrowIfNull(handler);
        lock (Gate)
        {
            _host ??= Host.Start();
            var usages = additionalUsages?.Where(usage => usage.Page is not (0x01 or 0x0C)).Distinct().ToArray() ?? [];
            var added = usages.Where(usage => !AdditionalUsages.Values.Any(items => items.Contains(usage))).ToArray();
            try
            {
                _host.RegisterUsages(added, removing: false);
            }
            catch
            {
                if (Subscribers.Count == 0)
                {
                    _host.Dispose();
                    _host = null;
                }
                throw;
            }
            var id = ++_nextId;
            Subscribers.Add((id, handler));
            AdditionalUsages.Add(id, usages);
            if (includeMouse)
            {
                MouseSubscribers.Add(id);
                _mouseSubscriberCount = MouseSubscribers.Count;
            }
            UpdateHandlers();
            return new Token(id);
        }
    }

    private static void Remove(int id)
    {
        Host? host = null;
        Exception? registrationError = null;
        lock (Gate)
        {
            Subscribers.RemoveAll(entry => entry.Id == id);
            if (AdditionalUsages.Remove(id, out var usages))
            {
                var removed = usages.Where(usage => !AdditionalUsages.Values.Any(items => items.Contains(usage))).ToArray();
                try { _host?.RegisterUsages(removed, removing: true); }
                catch (Exception exception) { registrationError = exception; }
            }
            if (MouseSubscribers.Remove(id))
            {
                _mouseSubscriberCount = MouseSubscribers.Count;
            }
            UpdateHandlers();
            if (Subscribers.Count == 0)
            {
                host = _host;
                _host = null;
            }
        }

        host?.Dispose();
        if (registrationError is not null) throw registrationError;
    }

    private static void UpdateHandlers()
    {
        Volatile.Write(ref _handlers, Subscribers.Select(entry => entry.Handler).ToArray());
        Volatile.Write(ref _mouseHandlers, Subscribers.Where(entry => MouseSubscribers.Contains(entry.Id))
            .Select(entry => entry.Handler).ToArray());
    }

    private static void Dispatch(RawInputFrame frame)
    {
        var handlers = frame.IsMouse ? Volatile.Read(ref _mouseHandlers) : Volatile.Read(ref _handlers);
        foreach (var handler in handlers)
        {
            try
            {
                handler(frame);
            }
            catch
            {
                // One consumer failing must not starve the others.
            }
        }
    }

    private sealed class Token(int id) : IDisposable
    {
        private int _disposed;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0)
            {
                Remove(id);
            }
        }
    }

    private sealed class Host : IDisposable
    {
        private readonly ManualResetEventSlim _ready = new(false);
        private readonly WindowProc _windowProc;
        private readonly Dictionary<nint, string> _devicePaths = [];
        private readonly RawInputHid _hid = new();
        private readonly object _registrationGate = new();
        private readonly HashSet<HidUsage> _extraUsages = [];
        private Thread? _thread;
        private nint _window;
        private nint _previousWindowProc;
        private uint _threadId;
        private Exception? _startupError;
        private int _disposed;
        private nint _inputBuffer;
        private int _inputBufferSize;

        private Host() => _windowProc = WindowProcedure;

        internal static Host Start()
        {
            var host = new Host();
            var thread = new Thread(host.Run)
            {
                IsBackground = true,
                Name = "OpenSynapse raw input router",
            };
            thread.SetApartmentState(ApartmentState.STA);
            host._thread = thread;
            thread.Start();

            if (!host._ready.Wait(StartTimeoutMilliseconds))
            {
                host.Dispose();
                throw new Win32Exception(1460, "The raw input router did not start in time.");
            }

            if (host._startupError is { } error)
            {
                host.Dispose();
                throw new Win32Exception(0, error.Message);
            }

            return host;
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
            {
                return;
            }

            var threadId = Volatile.Read(ref _threadId);
            if (threadId != 0)
            {
                _ = PostThreadMessage(threadId, WmQuit, 0, 0);
            }

            var thread = _thread;
            if (thread is not null && thread != Thread.CurrentThread)
            {
                _ = thread.Join(TimeSpan.FromMilliseconds(500));
            }
        }

        private void Run()
        {
            var instance = GetModuleHandle(null);
            try
            {
                _threadId = GetCurrentThreadId();
                _window = CreateWindowEx(
                    0, "STATIC", string.Empty, 0, 0, 0, 0, 0,
                    MessageOnlyWindow, 0, instance, 0);
                if (_window == 0)
                {
                    throw new Win32Exception(Marshal.GetLastWin32Error());
                }

                _previousWindowProc = SetWindowLongPtr(
                    _window, -4, Marshal.GetFunctionPointerForDelegate(_windowProc));
                if (_previousWindowProc == 0)
                {
                    throw new Win32Exception(Marshal.GetLastWin32Error());
                }

                RegisterInputs(removing: false);
                _ready.Set();

                while (GetMessage(out var message, 0, 0, 0) > 0)
                {
                    _ = DispatchMessage(in message);
                }
            }
            catch (Exception exception)
            {
                _startupError = exception;
                _ready.Set();
            }
            finally
            {
                try
                {
                    lock (_registrationGate) RegisterUsages(_extraUsages.ToArray(), removing: true);
                    RegisterInputs(removing: true);
                }
                catch
                {
                }

                if (_window != 0)
                {
                    _ = SetWindowLongPtr(_window, -4, _previousWindowProc);
                    _ = DestroyWindow(_window);
                    _window = 0;
                }

                _hid.ReleaseAll();
                _devicePaths.Clear();
                Marshal.FreeHGlobal(_inputBuffer);
                _inputBuffer = 0;
                _inputBufferSize = 0;
            }
        }

        private void RegisterInputs(bool removing)
        {
            var devices = CreateRegistration(_window, removing);
            if (!RegisterRawInputDevices(
                    devices,
                    checked((uint)devices.Length),
                    checked((uint)Marshal.SizeOf<RawInputDevice>())))
            {
                throw new Win32Exception(Marshal.GetLastWin32Error());
            }
        }

        internal void RegisterUsages(HidUsage[] usages, bool removing)
        {
            if (usages.Length == 0) return;
            lock (_registrationGate)
            {
                var devices = usages.Select(usage => new RawInputDevice
                {
                    UsagePage = usage.Page,
                    Usage = usage.Usage,
                    Flags = removing ? RidevRemove : RidevInputSink | RidevDevNotify,
                    Target = removing ? 0 : _window,
                }).ToArray();
                if (!RegisterRawInputDevices(devices, checked((uint)devices.Length), checked((uint)Marshal.SizeOf<RawInputDevice>())))
                    throw new Win32Exception(Marshal.GetLastWin32Error(), "Could not register the calibration HID input usage.");
                if (removing) _extraUsages.ExceptWith(usages);
                else _extraUsages.UnionWith(usages);
            }
        }

        private nint WindowProcedure(nint window, uint message, nint wParam, nint lParam)
        {
            if (message == WmInputDeviceChange && wParam == GidcRemoval)
            {
                _devicePaths.Remove(lParam);
                _hid.ReleaseDevice(lParam);
                return 0;
            }
            if (message == WmInput)
            {
                try
                {
                    ProcessInput(lParam);
                }
                catch
                {
                    // A malformed report must not take down the message loop.
                }
            }

            return DefWindowProc(window, message, wParam, lParam);
        }

        private void ProcessInput(nint handle)
        {
            var headerSize = checked((uint)Marshal.SizeOf<RawInputHeader>());
            uint size = 0;
            if (GetRawInputData(handle, RidInput, 0, ref size, headerSize) != 0 ||
                size == 0 || size > 64 * 1024)
            {
                return;
            }

            var buffer = EnsureInputBuffer(checked((int)size));
            if (GetRawInputData(handle, RidInput, buffer, ref size, headerSize) != size)
            {
                return;
            }

            var header = Marshal.PtrToStructure<RawInputHeader>(buffer);
            if (header.Type is not (RimTypeMouse or RimTypeKeyboard or RimTypeHid) ||
                header.Type == RimTypeMouse && Volatile.Read(ref _mouseSubscriberCount) == 0)
            {
                return;
            }

            var devicePath = GetDevicePath(header.Device);
            if (string.IsNullOrEmpty(devicePath))
            {
                return;
            }

            if (header.Type == RimTypeMouse)
            {
                var mouse = Marshal.PtrToStructure<RawMouse>(nint.Add(buffer, checked((int)headerSize)));
                // Absolute coordinates (tablets, remote sessions) carry no relative delta.
                if ((mouse.Flags & RiMouseMoveAbsolute) != 0 ||
                    (mouse.ButtonFlags == 0 && mouse.LastX == 0 && mouse.LastY == 0))
                {
                    return;
                }

                Dispatch(new RawInputFrame(
                    devicePath,
                    false,
                    0,
                    0,
                    0,
                    null,
                    IsMouse: true,
                    MouseFlags: mouse.ButtonFlags,
                    DeltaX: mouse.LastX,
                    DeltaY: mouse.LastY,
                    ExtraInformation: mouse.ExtraInformation,
                    WheelDelta: (mouse.ButtonFlags & RiMouseHwheel) != 0
                        ? unchecked((short)mouse.ButtonData)
                        : 0));
                return;
            }

            if (header.Type == RimTypeKeyboard)
            {
                var keyboard = Marshal.PtrToStructure<RawKeyboard>(nint.Add(buffer, checked((int)headerSize)));
                Dispatch(new RawInputFrame(devicePath, false, keyboard.MakeCode, keyboard.Flags, keyboard.VirtualKey, null,
                    ExtraInformation: keyboard.ExtraInformation));
                return;
            }

            if (size < headerSize + 8)
            {
                return;
            }

            var data = nint.Add(buffer, checked((int)headerSize));
            var reportSize = Marshal.ReadInt32(data);
            var reportCount = Marshal.ReadInt32(data, 4);
            if (reportSize <= 0 || reportCount <= 0)
            {
                return;
            }

            if (checked(reportSize * reportCount) > size - headerSize - 8)
            {
                return;
            }

            var info = _hid.GetDeviceInfo(header.Device, devicePath);
            for (var index = 0; index < reportCount; index++)
            {
                var report = new byte[reportSize];
                Marshal.Copy(nint.Add(data, 8 + (index * reportSize)), report, 0, reportSize);
                var extraButtons = info is { } known
                    ? _hid.ReadExtraButtons(known, report)
                    : null;
                Dispatch(new RawInputFrame(
                    devicePath,
                    true,
                    0,
                    0,
                    0,
                    report,
                    info?.VendorId ?? 0,
                    info?.ProductId ?? 0,
                    info?.UsagePage ?? 0,
                    info?.Usage ?? 0,
                    extraButtons));
            }
        }

        private nint EnsureInputBuffer(int size)
        {
            if (size > _inputBufferSize)
            {
                _inputBuffer = Marshal.ReAllocHGlobal(_inputBuffer, size);
                _inputBufferSize = size;
            }
            return _inputBuffer;
        }

        private string GetDevicePath(nint device)
        {
            if (_devicePaths.TryGetValue(device, out var cached))
            {
                return cached;
            }

            uint characterCount = 0;
            if (GetRawInputDeviceInfo(device, RidiDeviceName, (StringBuilder?)null, ref characterCount) == uint.MaxValue ||
                characterCount == 0)
            {
                return _devicePaths[device] = string.Empty;
            }

            var name = new StringBuilder(checked((int)characterCount));
            return _devicePaths[device] =
                GetRawInputDeviceInfo(device, RidiDeviceName, name, ref characterCount) == uint.MaxValue
                    ? string.Empty
                    : name.ToString();
        }

        private delegate nint WindowProc(nint window, uint message, nint wParam, nint lParam);

        [StructLayout(LayoutKind.Sequential)]
        private readonly struct RawInputHeader
        {
            internal readonly uint Type;
            internal readonly uint Size;
            internal readonly nint Device;
            internal readonly nuint WParam;
        }

        [StructLayout(LayoutKind.Sequential)]
        private readonly struct RawMouse
        {
            // RAWMOUSE: the button bits live in the ulButtons union at offset 4, not usFlags.
            internal readonly ushort Flags;
            internal readonly ushort Padding;
            internal readonly ushort ButtonFlags;
            internal readonly ushort ButtonData;
            internal readonly uint RawButtons;
            internal readonly int LastX;
            internal readonly int LastY;
            internal readonly uint ExtraInformation;
        }

        [StructLayout(LayoutKind.Sequential)]
        private readonly struct RawKeyboard
        {
            internal readonly ushort MakeCode;
            internal readonly ushort Flags;
            internal readonly ushort Reserved;
            internal readonly ushort VirtualKey;
            internal readonly uint Message;
            internal readonly uint ExtraInformation;
        }

        [StructLayout(LayoutKind.Sequential)]
        private readonly struct NativeMessage
        {
            internal readonly nint Window;
            internal readonly uint Message;
            internal readonly nuint WParam;
            internal readonly nint LParam;
            internal readonly uint Time;
            internal readonly int X;
            internal readonly int Y;
            internal readonly uint Private;
        }

        [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern nint CreateWindowEx(
            uint extendedStyle, string className, string windowName, uint style,
            int x, int y, int width, int height,
            nint parent, nint menu, nint instance, nint parameter);

        [DllImport("user32.dll", SetLastError = true, EntryPoint = "SetWindowLongPtrW")]
        private static extern nint SetWindowLongPtr(nint window, int index, nint value);

        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool DestroyWindow(nint window);

        [DllImport("user32.dll")]
        private static extern nint DefWindowProc(nint window, uint message, nint wParam, nint lParam);

        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool RegisterRawInputDevices(
            [In] RawInputDevice[] devices, uint deviceCount, uint structureSize);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern uint GetRawInputData(nint rawInput, uint command, nint data, ref uint size, uint headerSize);

        [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern uint GetRawInputDeviceInfo(nint device, uint command, StringBuilder? data, ref uint size);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern int GetMessage(out NativeMessage message, nint window, uint minimum, uint maximum);

        [DllImport("user32.dll")]
        private static extern nint DispatchMessage(in NativeMessage message);

        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool PostThreadMessage(uint threadId, uint message, nuint wParam, nint lParam);

        [DllImport("kernel32.dll")]
        private static extern uint GetCurrentThreadId();

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        private static extern nint GetModuleHandle(string? moduleName);
    }
}
