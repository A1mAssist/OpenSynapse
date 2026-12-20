using System.ComponentModel;
using System.Runtime.InteropServices;

namespace OpenSynapse.Windows.Input;

public readonly record struct GameModeSuppressionOptions(
    bool DisableWindowsKey,
    bool DisableMenuKey,
    bool DisableAltTab,
    bool DisableAltF4)
{
    public static GameModeSuppressionOptions WindowsKeyOnly => new(true, false, false, false);
    public bool Any => DisableWindowsKey || DisableMenuKey || DisableAltTab || DisableAltF4;

    internal int ToMask() =>
        (DisableWindowsKey ? 1 : 0) | (DisableMenuKey ? 2 : 0) |
        (DisableAltTab ? 4 : 0) | (DisableAltF4 ? 8 : 0);

    internal static GameModeSuppressionOptions FromMask(int mask) =>
        new((mask & 1) != 0, (mask & 2) != 0, (mask & 4) != 0, (mask & 8) != 0);
}

/// <summary>
/// Host-side game-mode key filter. Blade uses the Windows-key-only mode; the 02D0
/// generic keyboard page supplies its Win/Menu/Alt+Tab/Alt+F4 choices. 02D0's
/// firmware game mode does not expose the shared 0x5A bitmap, so applying these
/// choices here keeps them independently configurable without writing unsupported
/// hardware commands.
/// </summary>
public sealed class GameModeKeyboardSuppressor : IDisposable
{
    private const int WhKeyboardLl = 13;
    private const int WmQuit = 0x0012;
    private const uint LlkhfInjected = 0x10;
    private const int VkLWin = 0x5B;
    private const int VkRWin = 0x5C;
    private const int VkTab = 0x09;
    private const int VkApps = 0x5D;
    private const int VkF4 = 0x73;
    private const int VkMenu = 0x12;
    private const int HookStartTimeoutMilliseconds = 5_000;
    private const int HookStopTimeoutMilliseconds = 500;

    private readonly LowLevelKeyboardProc _keyboardProc;
    private readonly ManualResetEventSlim _ready = new(false);
    private readonly Thread _thread;
    private static readonly object Gate = new();
    private static GameModeKeyboardSuppressor? _current;
    private static readonly Dictionary<string, GameModeSuppressionOptions> DeviceOptions =
        new(StringComparer.Ordinal);
    private static int _optionsMask;
    private nint _hook;
    private Exception? _startupError;
    private uint _threadId;
    private int _disposed;

    public GameModeKeyboardSuppressor()
    {
        _keyboardProc = KeyboardHook;
        _thread = new Thread(ThreadMain)
        {
            IsBackground = true,
            Name = "OpenSynapse game mode keyboard hook",
        };
        _thread.Start();
        if (!_ready.Wait(HookStartTimeoutMilliseconds))
        {
            Dispose();
            throw new TimeoutException("The game mode keyboard hook did not start.");
        }
        if (_startupError is not null)
        {
            var error = _startupError;
            Dispose();
            throw new InvalidOperationException("The game mode keyboard hook could not start.", error);
        }
    }

    public static void SetEnabled(bool enabled)
        => SetDeviceOptions("__windows_only__", enabled ? GameModeSuppressionOptions.WindowsKeyOnly : null);

    /// <summary>Replaces one owner's filter options; null disables that owner.</summary>
    public static void SetDeviceOptions(string owner, GameModeSuppressionOptions? options)
    {
        if (string.IsNullOrWhiteSpace(owner)) throw new ArgumentException("An owner key is required.", nameof(owner));
        lock (Gate)
        {
            if (options is not { Any: true } value)
            {
                DeviceOptions.Remove(owner);
            }
            else
            {
                DeviceOptions[owner] = value;
            }

            var mask = 0;
            foreach (var entry in DeviceOptions.Values) mask |= entry.ToMask();
            if (mask != 0) _current ??= new GameModeKeyboardSuppressor();
            Volatile.Write(ref _optionsMask, mask);
            if (mask == 0)
            {
                _current?.Dispose();
                _current = null;
            }
        }
    }

    internal static bool ShouldSuppress(int virtualKey, uint flags) =>
        ShouldSuppress(virtualKey, flags, altDown: false, GameModeSuppressionOptions.WindowsKeyOnly);

    internal static bool ShouldSuppress(
        int virtualKey,
        uint flags,
        bool altDown,
        GameModeSuppressionOptions options) =>
        (flags & LlkhfInjected) == 0 &&
        ((options.DisableWindowsKey && virtualKey is VkLWin or VkRWin) ||
         (options.DisableMenuKey && virtualKey == VkApps) ||
         (options.DisableAltTab && altDown && virtualKey == VkTab) ||
         (options.DisableAltF4 && altDown && virtualKey == VkF4));

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        if (_threadId != 0)
        {
            PostThreadMessage(_threadId, WmQuit, 0, 0);
        }
        _thread.Join(HookStopTimeoutMilliseconds);
    }

    private void ThreadMain()
    {
        try
        {
            _threadId = GetCurrentThreadId();
            _hook = SetWindowsHookEx(WhKeyboardLl, _keyboardProc, GetModuleHandle(null), 0);
            if (_hook == 0)
            {
                throw new Win32Exception(Marshal.GetLastWin32Error(),
                    "Could not install the game mode keyboard hook.");
            }
            _ready.Set();
            while (GetMessage(out var message, 0, 0, 0) > 0)
            {
                TranslateMessage(ref message);
                DispatchMessage(ref message);
            }
        }
        catch (Exception exception)
        {
            _startupError = exception;
            _ready.Set();
        }
        finally
        {
            if (_hook != 0)
            {
                UnhookWindowsHookEx(_hook);
            }
        }
    }

    private nint KeyboardHook(int code, nint wParam, nint lParam)
    {
        if (code >= 0 && Volatile.Read(ref _disposed) == 0)
        {
            try
            {
                var data = Marshal.PtrToStructure<KbdLlHookStruct>(lParam);
                var options = GameModeSuppressionOptions.FromMask(Volatile.Read(ref _optionsMask));
                var altDown = (options.DisableAltTab || options.DisableAltF4) &&
                    (GetAsyncKeyState(VkMenu) & 0x8000) != 0;
                if (ShouldSuppress(checked((int)data.VirtualKey), data.Flags, altDown, options))
                {
                    return 1;
                }
            }
            catch
            {
                // A malformed hook payload must not break every keyboard event.
            }
        }

        return CallNextHookEx(0, code, wParam, lParam);
    }

    private delegate nint LowLevelKeyboardProc(int code, nint wParam, nint lParam);

    [StructLayout(LayoutKind.Sequential)]
    private struct KbdLlHookStruct
    {
        public uint VirtualKey;
        public uint ScanCode;
        public uint Flags;
        public uint Time;
        public nuint ExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Msg
    {
        public nint Hwnd;
        public uint Message;
        public nint WParam;
        public nint LParam;
        public uint Time;
        public int PtX;
        public int PtY;
        public uint LPrivate;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern nint SetWindowsHookEx(int hookId, Delegate callback, nint module, uint threadId);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UnhookWindowsHookEx(nint hook);

    [DllImport("user32.dll")]
    private static extern nint CallNextHookEx(nint hook, int code, nint wParam, nint lParam);

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int virtualKey);

    [DllImport("user32.dll")]
    private static extern int GetMessage(out Msg message, nint window, uint messageFilterMin, uint messageFilterMax);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool TranslateMessage(ref Msg message);

    [DllImport("user32.dll")]
    private static extern nint DispatchMessage(ref Msg message);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PostThreadMessage(uint threadId, uint message, nint wParam, nint lParam);

    [DllImport("kernel32.dll")]
    private static extern uint GetCurrentThreadId();

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern nint GetModuleHandle(string? moduleName);
}
