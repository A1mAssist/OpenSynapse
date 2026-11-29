using System.Runtime.InteropServices;
using OpenSynapse.Core.Profiles;

namespace OpenSynapse.Windows.Devices;

public sealed class ForegroundApplicationEvents : IDisposable
{
    private readonly IActiveApplicationProvider _provider;
    private readonly Action _changed;
    private readonly NativeMethods.WinEventDelegate _callback;
    private readonly List<string> _recent = [];
    private readonly string? _ownPath = Environment.ProcessPath;
    private IntPtr _hook;

    public ForegroundApplicationEvents(IActiveApplicationProvider provider, Action changed)
    {
        _provider = provider;
        _changed = changed;
        _callback = (_, _, _, _, _, _, _) => RecordForeground();
    }

    public string? ExecutablePath => _provider.ExecutablePath;

    /// <summary>Newest first. Keeps the game reachable after OpenSynapse itself takes focus.</summary>
    public IReadOnlyList<string> RecentExecutables
    {
        get
        {
            lock (_recent) return _recent.ToArray();
        }
    }

    public void Start()
    {
        if (_hook != IntPtr.Zero) return;
        _hook = NativeMethods.SetWinEventHook(3, 3, IntPtr.Zero, _callback, 0, 0, 0);
    }

    public void Dispose()
    {
        if (_hook == IntPtr.Zero) return;
        NativeMethods.UnhookWinEvent(_hook);
        _hook = IntPtr.Zero;
    }

    private void RecordForeground()
    {
        var path = _provider.ExecutablePath;
        if (!string.IsNullOrWhiteSpace(path) &&
            !StringComparer.OrdinalIgnoreCase.Equals(path, _ownPath))
        {
            lock (_recent)
            {
                _recent.RemoveAll(item => StringComparer.OrdinalIgnoreCase.Equals(item, path));
                _recent.Insert(0, path);
                if (_recent.Count > 8) _recent.RemoveRange(8, _recent.Count - 8);
            }
        }

        _changed();
    }

    private static class NativeMethods
    {
        internal delegate void WinEventDelegate(
            IntPtr hook, uint eventType, IntPtr window, int objectId, int childId,
            uint eventThread, uint eventTime);

        [DllImport("user32.dll")]
        internal static extern IntPtr SetWinEventHook(
            uint eventMin, uint eventMax, IntPtr module, WinEventDelegate callback,
            uint processId, uint threadId, uint flags);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool UnhookWinEvent(IntPtr hook);
    }
}
