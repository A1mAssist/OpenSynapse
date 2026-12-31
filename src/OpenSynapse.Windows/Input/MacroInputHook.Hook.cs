using System.ComponentModel;
using System.Runtime.InteropServices;
using OpenSynapse.Core.Macros;

namespace OpenSynapse.Windows.Input;

public sealed partial class MacroInputHook : IDisposable
{
    private const int WhKeyboardLl = 13;
    private const int WhMouseLl = 14;
    private const uint WmKeyDown = 0x0100;
    private const uint WmKeyUp = 0x0101;
    private const uint WmSysKeyDown = 0x0104;
    private const uint WmSysKeyUp = 0x0105;
    private const uint WmMouseMove = 0x0200;
    private const uint WmMouseWheel = 0x020A;
    private const uint WmMouseHWheel = 0x020E;
    private const uint WmLButtonDown = 0x0201;
    private const uint WmLButtonUp = 0x0202;
    private const uint WmRButtonDown = 0x0204;
    private const uint WmRButtonUp = 0x0205;
    private const uint WmMButtonDown = 0x0207;
    private const uint WmMButtonUp = 0x0208;
    private const uint WmXButtonDown = 0x020B;
    private const uint WmXButtonUp = 0x020C;
    private const uint WmQuit = 0x0012;
    private const uint WmTimer = 0x0113;
    private const uint LlkhfExtended = 0x01;
    private const uint LlkhfInjected = 0x10;
    private const uint LlMhInjected = 0x01;
    private const ushort XButton1 = 0x0001;
    private const ushort XButton2 = 0x0002;

    private const int MouseMoveThrottleMilliseconds = 16;
    private const int ActivityThrottleMilliseconds = 2_000;
    private const nuint MouseMoveTimerId = 1;
    private const int HookStartTimeoutMilliseconds = 10_000;
    private const int HookStopTimeoutMilliseconds = 250;
    private const int ErrorTimeout = 1460;

    private const int VkShift = 0x10;
    private const int VkControl = 0x11;
    private const int VkMenu = 0x12;
    private const int VkLShift = 0xA0;
    private const int VkRShift = 0xA1;
    private const int VkLControl = 0xA2;
    private const int VkRControl = 0xA3;
    private const int VkLMenu = 0xA4;
    private const int VkRMenu = 0xA5;
    private const int VkLWin = 0x5B;
    private const int VkRWin = 0x5C;

    private const byte LeftShiftBit = 1 << 0;
    private const byte RightShiftBit = 1 << 1;
    private const byte LeftControlBit = 1 << 2;
    private const byte RightControlBit = 1 << 3;
    private const byte LeftAltBit = 1 << 4;
    private const byte RightAltBit = 1 << 5;
    private const byte LeftWindowsBit = 1 << 6;
    private const byte RightWindowsBit = 1 << 7;
    private const byte ShiftBits = LeftShiftBit | RightShiftBit;
    private const byte ControlBits = LeftControlBit | RightControlBit;
    private const byte AltBits = LeftAltBit | RightAltBit;
    private const byte WindowsBits = LeftWindowsBit | RightWindowsBit;

    private static readonly MacroInput MouseMovePlaceholder = new();

    private readonly Func<MacroInputEvent, bool> _handler;
    private readonly Action<string>? _log;
    private readonly LowLevelKeyboardProc _keyboardProc;
    private readonly LowLevelMouseProc _mouseProc;
    private readonly ManualResetEventSlim _ready = new(false);
    private readonly object _gate = new();
    private Thread? _thread;
    private uint _threadId;
    private nint _keyboardHook;
    private nint _mouseHook;
    private RazerDeviceButtonInput? _razerDeviceButtons;
    private volatile RazerPrivateKeyInput? _razerPrivateKeys;
    private Exception? _startupError;
    private volatile bool _captureMouseMoves;
    private byte _modifierBits;
    private long _lastMouseMoveTimestamp;
    private long _lastActivityTimestamp;
    private bool _mouseMoveTimerActive;
    private bool _hasPendingMouseMove;
    private int _pendingMouseMoveX;
    private int _pendingMouseMoveY;
    private volatile bool _started;
    private volatile bool _disposed;

    /// <summary>
    /// Host mapping installs a second low-level hook only for its wheel fallback.
    /// The primary runtime already owns the Raw Input and private HID readers;
    /// opening them here would steal side-button and private-key reports from it.
    /// Set before Start().
    /// </summary>
    internal bool SkipRazerDeviceReaders { get; set; }

    /// <summary>
    /// Device power policy can close private-key readers and ignore device
    /// reports while the session is locked or the user is idle.
    /// </summary>
    internal Func<bool>? SuspendRazerReaders { get; set; }

    public MacroInputHook(Func<MacroInputEvent, bool> handler, Action<string>? log = null)
        : this(handler, log, null, null)
    {
    }

    internal MacroInputHook(Func<MacroInputEvent, bool> handler, Action<string>? log,
        Func<int, nint>? installLowLevelHook, Action<nint>? removeLowLevelHook)
    {
        _handler = handler ?? throw new ArgumentNullException(nameof(handler));
        _log = log;
        _keyboardProc = KeyboardHook;
        _mouseProc = MouseHook;
        _installLowLevelHook = installLowLevelHook ?? InstallLowLevelHook;
        _removeLowLevelHook = removeLowLevelHook ?? (handle => { _ = UnhookWindowsHookEx(handle); });
    }

    private void Trace(string message)
    {
        _log?.Invoke(message);
    }

    internal Func<bool>? IsPlaybackActive { get; set; }

    // Raised before the move is filtered for recording: any movement means the
    // device is awake again after idle sleep.
    internal Action? Activity { get; set; }
    internal Action? WirelessConnectionChanged { get; set; }

    private bool PlaybackActive() => IsPlaybackActive?.Invoke() == true;

    internal void NotifyDeviceIoPaused(bool paused)
    {
        var readers = _razerPrivateKeys;
        if (readers is null) return;
        if (paused) readers.Suspend();
        else readers.Resume();
    }

    internal Task<Task?> GetPrivateKeyReaderCompletionAsync(
        ushort productId, string instanceId, CancellationToken cancellationToken) =>
        _disposed || _razerPrivateKeys is not { } reader ? Task.FromResult<Task?>(null) :
            reader.GetReaderCompletionAsync(productId, instanceId, cancellationToken);

    public void Start()
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_started)
            {
                throw new InvalidOperationException("Macro input hook is already running.");
            }

            _ready.Reset();
            _startupError = null;
            var thread = new Thread(HookThreadMain)
            {
                IsBackground = true,
                Name = "OpenSynapse macro input hook",
            };
            thread.SetApartmentState(ApartmentState.STA);
            _thread = thread;
            thread.Start();

            if (!_ready.Wait(HookStartTimeoutMilliseconds))
            {
                PostThreadMessage(_threadId, WmQuit, 0, 0);
                thread.Join(TimeSpan.FromSeconds(1));
                _thread = null;
                throw new Win32Exception(ErrorTimeout, "The macro input hook thread did not start in time.");
            }

            if (_startupError is { } error)
            {
                _thread = null;
                thread.Join(TimeSpan.FromSeconds(1));
                if (error is Win32Exception win32)
                {
                    throw win32;
                }

                throw new Win32Exception(0, error.Message);
            }

            _started = true;
            RequestHookUpdate();
        }
    }

    public void Dispose()
    {
        Thread? thread;
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _started = false;
            thread = _thread;
            _thread = null;
            if (thread is not null && _threadId != 0)
            {
                PostThreadMessage(_threadId, WmQuit, 0, 0);
            }
        }

        if (thread is null)
        {
            UnhookBoth();
            return;
        }
        if (thread == Thread.CurrentThread)
        {
            return;
        }

        if (!thread.Join(TimeSpan.FromMilliseconds(HookStopTimeoutMilliseconds)))
        {
            UnhookBoth();
        }
    }

    private void HookThreadMain()
    {
        _threadId = GetCurrentThreadId();
        try
        {
            // Force the message queue into existence so Dispose can post WM_QUIT before the loop starts.
            PeekMessage(out _, 0, 0, 0, 0);
            _modifierBits = ReadModifierBits();
            if (!SkipRazerDeviceReaders)
            {
                var razerDeviceButtons = new RazerDeviceButtonInput(
                    HandleRazerDeviceButton, _log, () => SuspendRazerReaders?.Invoke() == true);
                try
                {
                    razerDeviceButtons.Start();
                    _razerDeviceButtons = razerDeviceButtons;
                }
                catch
                {
                    // Raw Input only adds device-scoped triggers. A failure here must
                    // not disable the keyboard and mouse hooks that already work.
                    razerDeviceButtons.Dispose();
                }

                var razerPrivateKeys = new RazerPrivateKeyInput(HandleRazerDeviceButton, _log,
                    input => _ = _handler(CreateEvent(input, isDown: false) with { IsCancellation = true }),
                    wirelessConnectionChanged: () => WirelessConnectionChanged?.Invoke(),
                    suspended: () => SuspendRazerReaders?.Invoke() == true);
                try
                {
                    razerPrivateKeys.Start();
                    _razerPrivateKeys = razerPrivateKeys;
                }
                catch
                {
                    razerPrivateKeys.Dispose();
                }

                try
                {
                    _pointerActivitySubscription = RawInputRouter.Subscribe(HandleRawActivity, includeMouse: true);
                    // Only this subscription covers both devices when low-level hooks are off.
                    PhysicalInputTracker.Enter();
                }
                catch (Exception exception)
                {
                    ReportHookFailure($"Could not observe pointer activity: {exception.Message}");
                }
            }

            ApplyLowLevelHookDemand();
            _ready.Set();

            while (GetMessage(out var message, 0, 0, 0) > 0)
            {
                if (message.Window == 0 && message.Message == WmUpdateHooks)
                {
                    ApplyPendingHookUpdate();
                    continue;
                }
                if (message.Window == 0 && message.Message == WmPointerActivity)
                {
                    try { Activity?.Invoke(); }
                    catch (Exception exception) { ReportHookFailure(exception.Message); }
                    continue;
                }
                if (message.Message == WmTimer && message.WParam == MouseMoveTimerId)
                {
                    FlushMouseMove();
                    continue;
                }

                // Raw Input arrives as WM_INPUT on the hidden window. Low-level
                // hooks fire inside GetMessage, but window messages still need
                // to be dispatched to reach the window procedure.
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
            if (_pointerActivitySubscription is not null) PhysicalInputTracker.Exit();
            _started = false;
            lock (_demandGate)
            {
                _hookUpdateCompletion?.TrySetCanceled();
                _hookUpdateCompletion = null;
            }
            _pointerActivitySubscription?.Dispose();
            _pointerActivitySubscription = null;
            _razerDeviceButtons?.Dispose();
            _razerDeviceButtons = null;
            _razerPrivateKeys?.Dispose();
            _razerPrivateKeys = null;
            StopMouseMoveTimer();
            _hasPendingMouseMove = false;
            UnhookBoth();
        }
    }

    private void UnhookBoth()
    {
        var keyboardHook = Interlocked.Exchange(ref _keyboardHook, 0);
        if (keyboardHook != 0)
        {
            _removeLowLevelHook(keyboardHook);
        }

        var mouseHook = Interlocked.Exchange(ref _mouseHook, 0);
        if (mouseHook != 0)
        {
            _removeLowLevelHook(mouseHook);
        }
    }

    private nint KeyboardHook(int code, nint wParam, nint lParam)
    {
        if (code < 0 || _disposed)
        {
            return CallNextHookEx(0, code, wParam, lParam);
        }

        try
        {
            var message = unchecked((uint)wParam);
            var isDown = message is WmKeyDown or WmSysKeyDown;
            if (!isDown && message is not (WmKeyUp or WmSysKeyUp))
            {
                return CallNextHookEx(0, code, wParam, lParam);
            }

            var data = Marshal.PtrToStructure<KbdLlHookStruct>(lParam);
            var input = new MacroInput
            {
                Kind = MacroInputKind.Keyboard,
                VirtualKey = checked((int)data.VirtualKey),
                ScanCode = checked((int)data.ScanCode),
                Extended = (data.Flags & LlkhfExtended) != 0,
            };
            return DispatchKeyOrButton(input, isDown, data.Flags, data.ExtraInfo)
                ? 1 : CallNextHookEx(0, code, wParam, lParam);
        }
        catch
        {
            return CallNextHookEx(0, code, wParam, lParam);
        }
    }

    private nint MouseHook(int code, nint wParam, nint lParam)
    {
        if (code < 0 || _disposed)
        {
            return CallNextHookEx(0, code, wParam, lParam);
        }

        try
        {
            var message = unchecked((uint)wParam);
            if (message == WmMouseMove)
            {
                var moveData = Marshal.PtrToStructure<MsLlHookStruct>(lParam);
                if ((moveData.Flags & LlMhInjected) == 0)
                {
                    PhysicalInputTracker.NoteMouse();
                    QueuePointerActivity();
                }
                return HandleMouseMove(code, wParam, lParam);
            }

            var data = Marshal.PtrToStructure<MsLlHookStruct>(lParam);
            if (data.ExtraInfo == WindowsMacroInputSink.InjectionTag ||
                data.ExtraInfo == RazerFilterMacroInputSink.MouseInjectionTag)
            {
                if (MacroInputTrace.Enabled)
                {
                    Trace(
                        $"hook mouse ignored own injection flags=0x{data.Flags:X} " +
                        $"extra=0x{data.ExtraInfo:X} msgExtra=0x{GetMessageExtraInfo():X} " +
                        $"data=0x{data.MouseData:X}");
                }
                return CallNextHookEx(0, code, wParam, lParam);
            }
            if (message is WmMouseWheel or WmMouseHWheel)
            {
                if ((data.Flags & LlMhInjected) == 0) PhysicalInputTracker.NoteMouse();
                var playing = PlaybackActive();
                if ((data.Flags & LlMhInjected) != 0 && playing)
                {
                    if (MacroInputTrace.Enabled)
                    {
                        Trace(
                            $"hook wheel ignored injected delta={unchecked((short)(data.MouseData >> 16))} " +
                            $"flags=0x{data.Flags:X} extra=0x{data.ExtraInfo:X} " +
                            $"msgExtra=0x{GetMessageExtraInfo():X} playing={playing}");
                    }
                    return CallNextHookEx(0, code, wParam, lParam);
                }
                var delta = unchecked((short)(data.MouseData >> 16));
                if (delta == 0)
                {
                    return CallNextHookEx(0, code, wParam, lParam);
                }

                var wheelInput = new MacroInput
                {
                    Kind = MacroInputKind.MouseWheel,
                    WheelDelta = delta,
                    WheelHorizontal = message == WmMouseHWheel,
                };
                var wheelHandled = _handler(CreateEvent(wheelInput, isDown: false, data.X, data.Y));
                return wheelHandled ? 1 : CallNextHookEx(0, code, wParam, lParam);
            }

            var (isDown, button) = message switch
            {
                WmLButtonDown => (true, 1),
                WmLButtonUp => (false, 1),
                WmRButtonDown => (true, 2),
                WmRButtonUp => (false, 2),
                WmMButtonDown => (true, 3),
                WmMButtonUp => (false, 3),
                WmXButtonDown => (true, GetXButton(data.MouseData)),
                WmXButtonUp => (false, GetXButton(data.MouseData)),
                _ => (false, 0),
            };
            if (button == 0) return CallNextHookEx(0, code, wParam, lParam);
            var input = new MacroInput { Kind = MacroInputKind.MouseButton, MouseButton = button };
            var handled = DispatchKeyOrButton(input, isDown, data.Flags, data.ExtraInfo, data.X, data.Y);
            return handled ? 1 : CallNextHookEx(0, code, wParam, lParam);
        }
        catch
        {
            return CallNextHookEx(0, code, wParam, lParam);
        }
    }

    // Only the hook thread touches these presses. A driver can remap a side button to F13:
    // its down starts playback, but its matching up must still reach the runtime during playback.
    private readonly Dictionary<(MacroInputKind, int, bool), nuint> _claimedDriverKeys = [];

    internal bool DispatchKeyOrButton(MacroInput input, bool isDown, uint flags, nuint extraInfo, int x = 0, int y = 0)
    {
        var keyboard = input.Kind == MacroInputKind.Keyboard;
        var injected = (flags & (keyboard ? LlkhfInjected : LlMhInjected)) != 0;
        var playing = PlaybackActive();
        var ours = extraInfo == WindowsMacroInputSink.InjectionTag || extraInfo == RazerFilterMacroInputSink.MouseInjectionTag;
        var accepted = keyboard ? !ours && (!injected || !playing)
            : MacroMouseInputPolicy.AcceptsMouseButton(flags, extraInfo, input.MouseButton, playing);
        var key = (input.Kind, keyboard ? input.VirtualKey : input.MouseButton, input.Extended);
        var paired = !ours && injected && _claimedDriverKeys.TryGetValue(key, out var source) && source == extraInfo;
        if (MacroInputTrace.Enabled)
        {
            var description = keyboard ? $"keyboard vk=0x{input.VirtualKey:X2} scan=0x{input.ScanCode:X2}" : $"mouse button={input.MouseButton}";
            Trace($"hook {description} down={isDown} flags=0x{flags:X} extra=0x{extraInfo:X} msgExtra=0x{GetMessageExtraInfo():X} " +
                $"ours={ours} playing={playing} accepted={accepted} paired={paired}");
        }
        if (!accepted)
        {
            if (!paired) return false;
            if (isDown) return true; // Swallow repeats without starting another macro.
        }
        if (!injected)
        {
            if (keyboard) PhysicalInputTracker.NoteKeyboard();
            else PhysicalInputTracker.NoteMouse();
        }
        if (!isDown) _claimedDriverKeys.Remove(key);
        // The event carries the modifier state from before its own key is applied.
        var value = CreateEvent(input, isDown, x, y);
        if (keyboard) UpdateModifierState(input.VirtualKey, isDown);
        var handled = _handler(value);
        if (injected && isDown && handled) _claimedDriverKeys[key] = extraInfo;
        return handled;
    }

    private delegate nint LowLevelKeyboardProc(int code, nint wParam, nint lParam);
    private delegate nint LowLevelMouseProc(int code, nint wParam, nint lParam);

    [StructLayout(LayoutKind.Sequential)]
    private struct KbdLlHookStruct
    {
        internal uint VirtualKey;
        internal uint ScanCode;
        internal uint Flags;
        internal uint Time;
        internal nuint ExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private readonly struct MsLlHookStruct
    {
        internal readonly int X;
        internal readonly int Y;
        internal readonly uint MouseData;
        internal readonly uint Flags;
        internal readonly uint Time;
        internal readonly nuint ExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Point
    {
        internal int X;
        internal int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect
    {
        internal int Left;
        internal int Top;
        internal int Right;
        internal int Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Msg
    {
        internal nint Window;
        internal uint Message;
        internal nuint WParam;
        internal nint LParam;
        internal uint Time;
        internal int X;
        internal int Y;
        internal uint Private;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern nint SetWindowsHookEx(
        int hookId,
        Delegate callback,
        nint module,
        uint threadId);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UnhookWindowsHookEx(nint hook);

    [DllImport("user32.dll")]
    private static extern nint CallNextHookEx(
        nint hook,
        int code,
        nint wParam,
        nint lParam);

    [DllImport("user32.dll")]
    private static extern int GetMessage(out Msg message, nint window, uint filterMin, uint filterMax);

    [DllImport("user32.dll")]
    private static extern nint DispatchMessage(in Msg message);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PeekMessage(
        out Msg message,
        nint window,
        uint filterMin,
        uint filterMax,
        uint removeMessage);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PostThreadMessage(uint threadId, uint message, nuint wParam, nint lParam);

    [DllImport("kernel32.dll")]
    private static extern uint GetCurrentThreadId();

    [DllImport("user32.dll")]
    private static extern nint GetForegroundWindow();

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowRect(nint window, out Rect rect);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetClientRect(nint window, out Rect rect);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ClientToScreen(nint window, ref Point point);

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int virtualKey);

    [DllImport("user32.dll")]
    private static extern nint GetMessageExtraInfo();

    [DllImport("user32.dll", SetLastError = true)]
    private static extern nuint SetTimer(nint window, nuint timerId, uint elapse, nint timerProc);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool KillTimer(nint window, nuint timerId);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern nint GetModuleHandle(string? moduleName);
}
