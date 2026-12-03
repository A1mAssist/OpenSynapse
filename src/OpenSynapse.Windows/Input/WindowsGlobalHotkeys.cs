using System.ComponentModel;
using System.Runtime.InteropServices;
using OpenSynapse.Core.Storage;

namespace OpenSynapse.Windows.Input;

public sealed class WindowsGlobalHotkeys : IDisposable
{
    private const int FirstId = 0x5310;
    private readonly nint _window;
    private readonly int _firstId;
    private readonly nuint _subclassId;
    private readonly SubclassProcedure _procedure;
    private GlobalHotkey[] _registered = [];
    private bool _disposed;
    public event Action<GlobalHotkey>? Pressed;

    public WindowsGlobalHotkeys(nint window, int firstId = FirstId)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(firstId);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(firstId, 0xBFFF);
        _window = window;
        _firstId = firstId;
        _subclassId = (nuint)firstId;
        _procedure = WindowProcedure;
        if (!SetWindowSubclass(window, _procedure, _subclassId, 0))
            throw new Win32Exception(Marshal.GetLastWin32Error());
    }

    public void Replace(IEnumerable<GlobalHotkey> hotkeys)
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

    private void Register(GlobalHotkey[] hotkeys)
    {
        var count = 0;
        try
        {
            for (; count < hotkeys.Length; count++)
            {
                var key = hotkeys[count];
                if (key is null || !GlobalHotkey.IsValid(key) || _firstId + count > 0xBFFF)
                    throw new ArgumentException("Invalid global hotkey.");
                if (!RegisterHotKey(_window, _firstId + count, key.Modifiers | 0x4000, key.VirtualKey))
                    throw new Win32Exception(Marshal.GetLastWin32Error());
            }
        }
        finally { _registered = hotkeys.Take(count).ToArray(); }
    }

    private void Clear()
    {
        for (var index = 0; index < _registered.Length; index++) UnregisterHotKey(_window, _firstId + index);
        _registered = [];
    }

    private nint WindowProcedure(nint window, uint message, nint wParam, nint lParam, nuint id, nuint data)
    {
        var index = (int)wParam - _firstId;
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
        RemoveWindowSubclass(_window, _procedure, _subclassId);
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
