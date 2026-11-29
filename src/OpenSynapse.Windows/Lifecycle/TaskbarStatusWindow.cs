using System.Runtime.InteropServices;
using OpenSynapse.Core.Sensors;
using static OpenSynapse.Windows.Lifecycle.TaskbarStatusNative;

namespace OpenSynapse.Windows.Lifecycle;

/// <summary>
/// A small GDI strip hosted by each taskbar. The host window stays alive when
/// Explorer restarts; every strip is recreated and reattached by the host timer.
/// </summary>
public sealed partial class TaskbarStatusWindow : IDisposable
{
    private const uint HostTimerId = 1;
    private const uint HostTimerInterval = 250;
    private const int BaseWidthDip = 64;
    private const int MaximumWidthDip = 240;
    private const int TargetHeightDip = 30;
    private const int MinimumHeightDip = 22;
    private const int MaximumHeightDip = 36;
    private const int VerticalRowHeightDip = 24;
    private const int VerticalMinimumWidthDip = 28;
    private const int GapDip = 6;
    private const int PaddingDip = 8;
    private const int VerticalPaddingDip = 3;
    private const int BatteryIconGapDip = 5;
    private const int DeviceGapDip = 8;
    private const int IconBadgeDip = 18;
    private const int IconBadgeRadiusDip = 5;
    private const int ChargingGapDip = 3;
    private const int BoltWidthDip = 7;
    private const int BoltHeightDip = 12;
    private const int NullPen = 8;

    private sealed class StatusSurface
    {
        public IntPtr Taskbar;
        public IntPtr Window;
        public Rect LastRect;
        public int Dpi = 96;
        public double SizeScale = 1;
        public int VisibleBatteryCount;
        public int LayoutFailures;
        public bool LayoutUnsafe;
        public Task<Rect?>? TrayQuery;
        public Rect TrayQueryBounds;
        public int TrayQueryDpi;
        public Rect? AutomationTrayBounds;
        public long NextTrayQuery;
        public Task<Rect?>? TaskButtonsQuery;
        public IntPtr TaskButtonsQueryWindow;
        public Rect TaskButtonsQueryBounds;
        public int TaskButtonsQueryDpi;
        public Rect? AutomationTaskButtonBounds;
        public long NextTaskButtonsQuery;
        public int AttachFailures;
        public long NextAttachAttempt;
        public bool IsChild;
        public bool Vertical;
        public string? HiddenReason;
        public IntPtr BatteryFont;
        public IntPtr IconFont;
    }

    private readonly Action<string>? _log;
    private readonly Action? _showRequested;
    private readonly WndProc _hostProcedure;
    private readonly WndProc _statusProcedure;
    private readonly string _hostClassName;
    private readonly string _statusClassName;
    private readonly uint _taskbarCreatedMessage;
    private readonly List<StatusSurface> _surfaces = [];
    private readonly Dictionary<IntPtr, StatusSurface> _surfacesByWindow = [];
    private IntPtr _hostWindow;
    private TaskbarStatusSnapshot _snapshot = new([]);
    private string _automationText = string.Empty;
    private bool _themeDark = true;
    private bool _contentAvailable;
    private bool _clickEnabled;
    private IntPtr _pressedWindow;
    private bool _disposed;

    public TaskbarStatusWindow(Action<string>? log = null, Action? showRequested = null)
    {
        _log = log;
        _showRequested = showRequested;
        _hostProcedure = HostWindowProcedure;
        _statusProcedure = StatusWindowProcedure;
        _taskbarCreatedMessage = RegisterWindowMessageW("TaskbarCreated");
        var instance = GetModuleHandleW(null);
        var suffix = Guid.NewGuid().ToString("N");
        _hostClassName = $"OpenSynapse.TaskbarStatusHost.{suffix}";
        _statusClassName = $"OpenSynapse.TaskbarStatus.{suffix}";

        var hostClass = CreateWindowClass(_hostClassName, _hostProcedure, instance);
        if (RegisterClassExW(ref hostClass) == 0)
        {
            throw new InvalidOperationException(
                $"taskbar-status: host class registration failed ({Marshal.GetLastWin32Error()}).");
        }

        var statusClass = CreateWindowClass(_statusClassName, _statusProcedure, instance);
        try
        {
            if (RegisterClassExW(ref statusClass) == 0)
            {
                throw new InvalidOperationException(
                    $"taskbar-status: status class registration failed ({Marshal.GetLastWin32Error()}).");
            }

            _hostWindow = CreateWindowExW(
                WsExToolWindow | WsExNoActivate,
                _hostClassName,
                string.Empty,
                WsPopup,
                0, 0, 0, 0,
                IntPtr.Zero,
                IntPtr.Zero,
                instance,
                IntPtr.Zero);
            if (_hostWindow == IntPtr.Zero)
            {
                throw new InvalidOperationException(
                    $"taskbar-status: host window creation failed ({Marshal.GetLastWin32Error()}).");
            }

            if (SetTimer(_hostWindow, HostTimerId, HostTimerInterval, IntPtr.Zero) == UIntPtr.Zero)
            {
                throw new InvalidOperationException(
                    $"taskbar-status: lifecycle timer creation failed ({Marshal.GetLastWin32Error()}).");
            }

            EnsureAttached();
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    public void Update(TaskbarStatusSnapshot snapshot, string automationText)
    {
        if (_disposed) return;
        automationText ??= string.Empty;
        var contentChanged =
            !TaskbarStatusPolicy.SameContent(_snapshot, snapshot) ||
            !StringComparer.Ordinal.Equals(_automationText, automationText);
        _snapshot = snapshot;
        _automationText = automationText;
        _contentAvailable = true;

        if (contentChanged)
        {
            foreach (var surface in _surfaces)
            {
                if (surface.Window != IntPtr.Zero)
                {
                    SetWindowTextW(surface.Window, _automationText);
                }
            }
        }
        EnsureAttached();
        if (contentChanged) InvalidateAll();
    }

    public void SetClickEnabled(bool enabled)
    {
        enabled &= _showRequested is not null;
        if (_disposed || _clickEnabled == enabled) return;
        _clickEnabled = enabled;
        if (_pressedWindow != IntPtr.Zero) ReleaseCapture();
        _pressedWindow = IntPtr.Zero;
        foreach (var surface in _surfaces)
        {
            if (surface.Window == IntPtr.Zero) continue;
            var style = GetWindowLongW(surface.Window, GwlExStyle);
            SetWindowLongW(surface.Window, GwlExStyle,
                enabled ? style & ~WsExTransparent : style | WsExTransparent);
        }
        InvalidateAll();
    }

    public void Hide()
    {
        foreach (var surface in _surfaces)
        {
            HideSurface(surface, "no battery data");
        }
    }

    public void Clear()
    {
        _contentAvailable = false;
        Hide();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (_hostWindow != IntPtr.Zero)
        {
            KillTimer(_hostWindow, HostTimerId);
            DestroyWindow(_hostWindow);
            _hostWindow = IntPtr.Zero;
        }
        DestroyAllSurfaces();
        var instance = GetModuleHandleW(null);
        UnregisterClassW(_statusClassName, instance);
        UnregisterClassW(_hostClassName, instance);
        GC.SuppressFinalize(this);
    }

    private static WndClassEx CreateWindowClass(string name, WndProc procedure, IntPtr instance) => new()
    {
        Size = (uint)Marshal.SizeOf<WndClassEx>(),
        WindowProcedure = procedure,
        Instance = instance,
        Cursor = LoadCursorW(IntPtr.Zero, (IntPtr)IdiArrow),
        ClassName = name,
    };

    private void EnsureAttached()
    {
        if (_disposed) return;
        var taskbars = EnumerateTaskbars();
        if (taskbars.Count == 0)
        {
            DestroyAllSurfaces();
            return;
        }

        for (var index = _surfaces.Count - 1; index >= 0; index--)
        {
            if (!taskbars.Contains(_surfaces[index].Taskbar))
            {
                DestroySurface(_surfaces[index]);
            }
        }

        foreach (var taskbar in taskbars)
        {
            var surface = FindSurface(taskbar);
            if (surface is null)
            {
                surface = new StatusSurface { Taskbar = taskbar };
                _surfaces.Add(surface);
            }

            if (surface.Window != IntPtr.Zero &&
                (!IsWindow(surface.Window) || GetParent(surface.Window) != taskbar))
            {
                DestroySurfaceWindow(surface);
            }

            if (surface.Window == IntPtr.Zero)
            {
                if (Environment.TickCount64 < surface.NextAttachAttempt) continue;
                CreateStatusWindow(surface);
                if (surface.Window == IntPtr.Zero) continue;
            }

            RepositionAndShow(surface);
        }
    }

    private StatusSurface? FindSurface(IntPtr taskbar)
    {
        foreach (var surface in _surfaces)
        {
            if (surface.Taskbar == taskbar) return surface;
        }
        return null;
    }

    internal static List<IntPtr> EnumerateTaskbars()
    {
        var taskbars = new List<IntPtr>(3);
        AddTaskbars("Shell_TrayWnd", taskbars);
        AddTaskbars("Shell_SecondaryTrayWnd", taskbars);
        return taskbars;
    }

    private static void AddTaskbars(string className, List<IntPtr> taskbars)
    {
        // Query only taskbar classes; this runs four times a second on busy desktops.
        var window = IntPtr.Zero;
        while ((window = FindWindowExW(IntPtr.Zero, window, className, null)) != IntPtr.Zero)
        {
            taskbars.Add(window);
        }
    }

    private void CreateStatusWindow(StatusSurface surface)
    {
        var taskbar = surface.Taskbar;
        var previousContext = SetThreadDpiAwarenessContext(GetWindowDpiAwarenessContext(taskbar));
        try
        {
            var instance = GetModuleHandleW(null);
            var status = CreateWindowExW(
                WsExToolWindow | WsExNoActivate | WsExLayered | (_clickEnabled ? 0 : WsExTransparent),
                _statusClassName,
                string.Empty,
                WsPopup,
                0, 0, 0, 0,
                // Owner until the child conversion succeeds; this is also the
                // fallback if Explorer refuses SetParent.
                taskbar,
                IntPtr.Zero,
                instance,
                IntPtr.Zero);
            if (status == IntPtr.Zero)
            {
                RecordAttachFailure(
                    surface, "status window creation failed", Marshal.GetLastWin32Error());
                return;
            }

            ShowWindow(status, SwHide);
            var style = GetWindowLongW(status, GwlStyle);
            SetWindowLongW(status, GwlStyle, (style & ~WsPopup) | WsChild);
            SetLastError(0);
            _ = SetParent(status, taskbar);
            var parentError = Marshal.GetLastWin32Error();
            if ((GetWindowLongW(status, GwlStyle) & WsChild) != 0 &&
                GetParent(status) == taskbar &&
                GetAncestor(status, GaRoot) == taskbar)
            {
                // A child is painted with the taskbar itself, so Show desktop
                // and auto-hide carry it along without a z-order race.
                surface.IsChild = true;
                // Join the taskbar's child band once; later positioning keeps
                // this z-order instead of re-inserting on every timer tick.
                SetWindowPos(
                    status, IntPtr.Zero, 0, 0, 0, 0,
                    SwpNoMove | SwpNoSize | SwpNoActivate);
            }
            else
            {
                _log?.Invoke(
                    $"taskbar-status: child attach failed on 0x{taskbar.ToInt64():X} " +
                    $"({parentError}); using an owner popup.");
                var currentStyle = GetWindowLongW(status, GwlStyle);
                SetWindowLongW(status, GwlStyle, (currentStyle & ~WsChild) | WsPopup);
                surface.IsChild = false;
            }

            // Black is the transparent color key; the icon badge and text stay.
            if (!SetLayeredWindowAttributes(status, 0, 255, LwaColorKey))
            {
                _log?.Invoke(
                    $"taskbar-status: transparency failed ({Marshal.GetLastWin32Error()}).");
            }

            surface.Window = status;
            surface.AttachFailures = 0;
            surface.NextAttachAttempt = 0;
            surface.LastRect = default;
            surface.Dpi = (int)GetDpiForWindow(taskbar);
            if (surface.Dpi <= 0) surface.Dpi = (int)GetDpiForWindow(status);
            if (surface.Dpi <= 0) surface.Dpi = 96;
            surface.Vertical = IsVerticalTaskbar(taskbar);
            _themeDark = ReadThemeDark();
            CreateFonts(surface);
            _surfacesByWindow[status] = surface;
            SetWindowTextW(status, _automationText);
            RepositionAndShow(surface);
            InvalidateRect(status, IntPtr.Zero, false);
        }
        finally
        {
            if (previousContext != IntPtr.Zero)
            {
                SetThreadDpiAwarenessContext(previousContext);
            }
        }
    }

    private void DestroySurface(StatusSurface surface)
    {
        DestroySurfaceWindow(surface);
        _surfaces.Remove(surface);
    }

    private void DestroySurfaceWindow(StatusSurface surface)
    {
        DeleteSurfaceFonts(surface);
        if (surface.Window != IntPtr.Zero)
        {
            _surfacesByWindow.Remove(surface.Window);
            DestroyWindow(surface.Window);
            surface.Window = IntPtr.Zero;
        }
        surface.LastRect = default;
        surface.IsChild = false;
    }

    private void DestroyAllSurfaces()
    {
        for (var index = _surfaces.Count - 1; index >= 0; index--)
        {
            DestroySurface(_surfaces[index]);
        }
    }

    private void RecordAttachFailure(StatusSurface surface, string message, int error)
    {
        surface.AttachFailures++;
        var delay = Math.Min(4000, 500 << Math.Min(surface.AttachFailures - 1, 3));
        surface.NextAttachAttempt = Environment.TickCount64 + delay;
        if (surface.AttachFailures == 1 || surface.AttachFailures % 10 == 0)
        {
            _log?.Invoke(
                $"taskbar-status: {message} on 0x{surface.Taskbar.ToInt64():X} " +
                $"({error}); retry {surface.AttachFailures} in {delay} ms.");
        }
    }

    private void RepositionAndShow(StatusSurface surface)
    {
        if (surface.Window == IntPtr.Zero || !_contentAvailable) return;
        var taskbar = surface.Taskbar;
        if (!IsWindow(taskbar) || !IsWindowVisible(taskbar))
        {
            HideSurface(surface, "taskbar hidden or unavailable");
            return;
        }
        if (!TryGetLayout(surface, out var x, out var y, out var width, out var height))
        {
            // Explorer briefly invalidates the taskbar while input methods and
            // overflow flyouts change. Keep the last frame instead of blinking out.
            // Unknown tray bounds or a crowded taskbar must release the old slot immediately.
            if (!surface.LayoutUnsafe && ++surface.LayoutFailures < 30) return;
            HideSurface(surface, "layout unavailable");
            return;
        }
        surface.LayoutFailures = 0;

        // Explorer raises its own content bridge when Start or a flyout opens; a
        // child strip below it is painted over. Re-assert the top of the child band.
        if (surface.IsChild)
        {
            RaiseChildAboveSiblings(surface.Window);
        }

        if (!surface.IsChild)
        {
            var origin = new Point { X = x, Y = y };
            if (!ClientToScreen(taskbar, ref origin))
            {
                _log?.Invoke(
                    $"taskbar-status: positioning failed ({Marshal.GetLastWin32Error()}).");
                HideSurface(surface, "positioning failed");
                return;
            }
            x = origin.X;
            y = origin.Y;
        }

        var rect = new Rect { Left = x, Top = y, Right = x + width, Bottom = y + height };
        var visible = IsWindowVisible(surface.Window);
        var changed = rect.Left != surface.LastRect.Left ||
                      rect.Top != surface.LastRect.Top ||
                      rect.Right != surface.LastRect.Right ||
                      rect.Bottom != surface.LastRect.Bottom;
        if (changed)
        {
            var flags = SwpNoActivate | SwpNoZOrder | SwpNoOwnerZOrder;
            if (!visible) flags |= SwpShowWindow;
            if (!SetWindowPos(
                    surface.Window,
                    IntPtr.Zero,
                    x, y, width, height,
                    flags))
            {
                _log?.Invoke(
                    $"taskbar-status: positioning failed ({Marshal.GetLastWin32Error()}).");
                HideSurface(surface, "positioning failed");
                return;
            }

            surface.LastRect = rect;
            if (!surface.IsChild) RaiseOwnerAboveTaskbar(surface);
            RecordSurfaceShown(surface);
            return;
        }

        if (!visible)
        {
            ShowWindow(surface.Window, SwShowNoActivate);
        }
        if (!surface.IsChild) RaiseOwnerAboveTaskbar(surface);
        RecordSurfaceShown(surface);
    }

    internal static void RaiseChildAboveSiblings(IntPtr window)
    {
        // A hidden immediate sibling can still have a visible content bridge above it.
        if (GetWindow(window, GwHwndPrev) == IntPtr.Zero) return;
        SetWindowPos(window, IntPtr.Zero, 0, 0, 0, 0,
            SwpNoMove | SwpNoSize | SwpNoActivate);
    }

    private void RecordSurfaceShown(StatusSurface surface)
    {
        if (surface.HiddenReason is null) return;
        _log?.Invoke($"taskbar-status: strip restored on 0x{surface.Taskbar.ToInt64():X} after {surface.HiddenReason}.");
        surface.HiddenReason = null;
    }

    private void HideSurface(StatusSurface surface, string reason)
    {
        if (surface.HiddenReason != reason)
            _log?.Invoke($"taskbar-status: strip hidden on 0x{surface.Taskbar.ToInt64():X}: {reason}.");
        surface.HiddenReason = reason;
        surface.LayoutFailures = 0;
        if (surface.Window != IntPtr.Zero)
        {
            ShowWindow(surface.Window, SwHide);
        }
    }

    /// <summary>
    /// The child path inherits taskbar z-order. This is only for the elevated
    /// fallback, where SetParent is refused and Show desktop would cover an
    /// owned popup.
    /// </summary>
    private static void RaiseOwnerAboveTaskbar(StatusSurface surface) =>
        FollowTaskbarZOrder(surface.Window, surface.Taskbar);

    internal static void FollowTaskbarZOrder(IntPtr window, IntPtr taskbar)
    {
        const int topmostStyle = 0x00000008;
        var topmost = (GetWindowLongW(taskbar, GwlExStyle) & topmostStyle) != 0;
        // Stay immediately above this taskbar, below anything covering it.
        // Global game/notification state cannot tell whether a taskbar is exposed.
        var above = GetWindow(taskbar, GwHwndPrev);
        if (above == window)
        {
            if (((GetWindowLongW(window, GwlExStyle) & topmostStyle) != 0) == topmost) return;
            above = GetWindow(window, GwHwndPrev);
        }
        if (above == IntPtr.Zero ||
            (!topmost && (GetWindowLongW(above, GwlExStyle) & topmostStyle) != 0))
            above = new IntPtr(topmost ? -1 : -2);
        SetWindowPos(
            window,
            above,
            0, 0, 0, 0,
            SwpNoMove | SwpNoSize | SwpNoActivate | SwpNoOwnerZOrder);
    }

    private void InvalidateAll()
    {
        foreach (var surface in _surfaces)
        {
            if (surface.Window != IntPtr.Zero)
            {
                InvalidateRect(surface.Window, IntPtr.Zero, false);
            }
        }
    }

    private void ResetLayouts()
    {
        foreach (var surface in _surfaces)
        {
            surface.LastRect = default;
        }
    }
}
