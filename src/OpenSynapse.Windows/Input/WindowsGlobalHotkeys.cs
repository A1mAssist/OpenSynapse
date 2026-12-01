using System.ComponentModel;
using System.Runtime.InteropServices;
using OpenSynapse.Core.Storage;

namespace OpenSynapse.Windows.Input;

public sealed class WindowsGlobalHotkeys : IDisposable
{
    private const nuint SubclassId = 0x4F5348;
    private const int FirstId = 0x5310;
    private readonly nint _window;
    private readonly SubclassProcedure _procedure;
    private BladeModeHotkey[] _registered = [];
    private bool _disposed;
    public event Action<BladeModeHotkey>? Pressed;

    public WindowsGlobalHotkeys(nint window)
    {
        _window = window;
        _procedure = WindowProcedure;
        if (!SetWindowSubclass(window, _procedure, SubclassId, 0))
            throw new Win32Exception(Marshal.GetLastWin32Error());
    }

    public void Replace(IEnumerable<BladeModeHotkey> hotkeys)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var next = hotkeys.ToArray();
        if (_registered.SequenceEqual(next)) return;
        var previous = _registered;
        Clear();
        try { Register(next); }
        catch
        {
            Clear();
            Register(previous);
            throw;
        }
    }

    private void Register(BladeModeHotkey[] hotkeys)
    {
        var count = 0;
        try
        {
            for (; count < hotkeys.Length; count++)
            {
                var key = hotkeys[count];
                if (!BladePowerModeSettings.IsValidHotkey(key)) throw new ArgumentException("Invalid global hotkey.");
                if (!RegisterHotKey(_window, FirstId + count, key.Modifiers | 0x4000, key.VirtualKey))
                    throw new Win32Exception(Marshal.GetLastWin32Error());
            }
        }
        finally { _registered = hotkeys.Take(count).ToArray(); }
    }

    private void Clear()
    {
        for (var index = 0; index < _registered.Length; index++) UnregisterHotKey(_window, FirstId + index);
        _registered = [];
    }

    private nint WindowProcedure(nint window, uint message, nint wParam, nint lParam, nuint id, nuint data)
    {
        var index = (int)wParam - FirstId;
        if (message == 0x0312 && index >= 0 && index < _registered.Length)
        {
            Pressed?.Invoke(_registered[index]);
            return 0;
        }
        return DefSubclassProc(window, message, wParam, lParam);
    }

    public void Dispose()
    {
        if (_disposed) return;
        Clear();
        RemoveWindowSubclass(_window, _procedure, SubclassId);
        _disposed = true;
    }

    private delegate nint SubclassProcedure(nint window, uint message, nint wParam, nint lParam, nuint id, nuint data);
    [DllImport("comctl32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowSubclass(nint window, SubclassProcedure procedure, nuint id, nuint data);
    [DllImport("comctl32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool RemoveWindowSubclass(nint window, SubclassProcedure procedure, nuint id);
    [DllImport("comctl32.dll")]
    private static extern nint DefSubclassProc(nint window, uint message, nint wParam, nint lParam);
    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool RegisterHotKey(nint window, int id, uint modifiers, uint key);
    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UnregisterHotKey(nint window, int id);
}
