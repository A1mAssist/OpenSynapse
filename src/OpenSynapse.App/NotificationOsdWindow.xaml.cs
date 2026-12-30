using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using OpenSynapse.App.Runtime;
using OpenSynapse.Core.Storage;
using Windows.Foundation;
using Windows.Graphics;

namespace OpenSynapse.App;

public sealed partial class NotificationOsdWindow : Window
{
    private const int GwlExStyle = -20;
    private const int GwlStyle = -16;
    private const long WsExToolWindow = 0x00000080;
    private const long WsExTransparent = 0x00000020;
    private const long WsExLayered = 0x00080000;
    private const long WsExNoActivate = 0x08000000;
    private const uint LwaAlpha = 0x00000002;
    private const uint SwpNoSize = 0x0001;
    private const uint SwpNoMove = 0x0002;
    private const uint SwpNoZOrder = 0x0004;
    private const uint SwpNoActivate = 0x0010;
    private const uint SwpFrameChanged = 0x0020;
    private const uint SwpNoOwnerZOrder = 0x0200;
    private const int SwHide = 0;
    private const int SwShowNoActivate = 4;
    private const int MinimumRenderIntervalMs = 33;
    private const double InitialOpacity = 30d / 255;
    private static readonly IntPtr HwndTopmost = new(-1);
    private readonly IntPtr _handle;
    private readonly DispatcherQueueTimer _expiryTimer;
    private readonly DispatcherQueueTimer _refreshTimer;
    private readonly DispatcherQueueTimer _animationTimer;
    private readonly global::Windows.UI.ViewManagement.UISettings _uiSettings = new();
    private long _animationStart;
    private double _fromOpacity;
    private double _opacity = 1;
    private bool _exiting;
    private readonly OsdNotificationState _state = new();
    private double _preferredWidth = 300;
    private int _durationSeconds;
    private bool _compact;
    private bool _settingsApplied;
    private bool _isShown;
    private bool _rendering;
    private long _lastRenderAt;
    private bool _closed;

#if DEBUG
    internal IReadOnlyList<OsdNotification> CurrentNotifications => _state.Items;
    internal bool IsExpiryTimerRunning => _expiryTimer.IsRunning;
    internal int DebugRenderCount;
    internal int DebugMoveResizeCount;
    internal int DebugTopmostCount;
    internal int DebugHideCount;
    internal int DebugEntranceCount;
    internal bool DebugEntranceSettled => !_animationTimer.IsRunning && EntranceOffset.Y == 0;
    internal bool DebugExitingWithContent => _exiting && Notifications.Items.Count > 0 && EntranceOffset.Y > 0;
#endif

    public NotificationOsdWindow()
    {
        InitializeComponent();
        Title = "OpenSynapse OSD";
        AppWindow.IsShownInSwitchers = false;
        OsdRoot.RequestedTheme = AppThemeService.IsLightTheme
            ? ElementTheme.Light
            : ElementTheme.Dark;
        if (AppWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.SetBorderAndTitleBar(false, false);
            presenter.IsResizable = false;
            presenter.IsMaximizable = false;
            presenter.IsMinimizable = false;
            presenter.IsAlwaysOnTop = true;
        }

        _handle = WinRT.Interop.WindowNative.GetWindowHandle(this);
        var style = GetWindowLongPtr(_handle, GwlExStyle).ToInt64() & ~0x00000300L;
        // Layered + transparent is what makes WindowFromPoint skip this window in
        // other processes too. Set it once; notification updates must not toggle it.
        SetWindowLongPtr(_handle, GwlExStyle, new IntPtr(style | WsExToolWindow |
            WsExNoActivate | WsExTransparent | WsExLayered));
        var frame = GetWindowLongPtr(_handle, GwlStyle).ToInt64();
        SetWindowLongPtr(_handle, GwlStyle, new IntPtr(frame & ~0x00C40000L));
        _ = SetWindowPos(_handle, IntPtr.Zero, 0, 0, 0, 0,
            SwpNoSize | SwpNoMove | SwpNoZOrder | SwpFrameChanged | SwpNoActivate);
        _ = SetLayeredWindowAttributes(_handle, 0, 255, LwaAlpha);
        var rounded = 2;
        _ = DwmSetWindowAttribute(_handle, 33, ref rounded, sizeof(int));
        var border = unchecked((int)0xFFFFFFFE);
        _ = DwmSetWindowAttribute(_handle, 34, ref border, sizeof(int));
        _expiryTimer = DispatcherQueue.CreateTimer();
        _expiryTimer.IsRepeating = false;
        _expiryTimer.Tick += OnExpiryTimerTick;
        _refreshTimer = DispatcherQueue.CreateTimer();
        _refreshTimer.IsRepeating = false;
        _refreshTimer.Tick += OnRefreshTimerTick;
        _animationTimer = DispatcherQueue.CreateTimer();
        _animationTimer.Interval = TimeSpan.FromMilliseconds(16);
        _animationTimer.IsRepeating = true;
        _animationTimer.Tick += OnAnimationFrame;
        _ = ShowWindow(_handle, SwHide);
        _isShown = false;
        Closed += (_, _) =>
        {
            _closed = true;
            _expiryTimer.Stop();
            _refreshTimer.Stop();
            _animationTimer.Stop();
            _animationTimer.Tick -= OnAnimationFrame;
            _expiryTimer.Tick -= OnExpiryTimerTick;
            _refreshTimer.Tick -= OnRefreshTimerTick;
            _state.Clear();
        };
    }

    internal void ApplySettings(AppBehaviorSettings settings)
    {
        var compact = settings.NotificationOsdCompact;
        var durationSeconds = settings.NotificationOsdDurationSeconds;
        if (_settingsApplied && _compact == compact && _durationSeconds == durationSeconds)
        {
            return;
        }

        _settingsApplied = true;
        _compact = compact;
        _durationSeconds = durationSeconds;
        _preferredWidth = compact ? 300 : 360;
        OsdRoot.Padding = compact
            ? new Thickness(12, 10, 12, 12) : new Thickness(18, 14, 18, 16);
        OsdContent.Spacing = compact ? 6 : 12;
        if (_state.Items.Count > 0)
        {
            RequestRender(immediate: true);
        }
    }

    internal void ShowNotification(string title, string body, string tag)
    {
        if (_closed) return;
        var duration = tag.StartsWith("battery-", StringComparison.Ordinal) || tag == "macro-playback"
            ? 4000 : 2000;
        if (_durationSeconds > 0) duration = _durationSeconds * 1000;
        var visualChanged = _state.Publish(tag, title, body, Environment.TickCount64, duration);
        ScheduleExpiry();
        if (!_isShown || visualChanged) RequestRender(immediate: _exiting);
    }

    internal void Dismiss(string tag)
    {
        if (_closed || !_state.Remove(tag)) return;
        ScheduleExpiry();
        RequestRender();
    }

    private void ScheduleExpiry()
    {
        _expiryTimer.Stop();
        if (_closed || _state.Remaining(Environment.TickCount64) is not { } remaining)
        {
            return;
        }

        _expiryTimer.Interval = remaining;
        _expiryTimer.Start();
    }

    private void OnExpiryTimerTick(DispatcherQueueTimer sender, object args)
    {
        if (_closed) return;
        if (_state.RemoveExpired(Environment.TickCount64))
        {
            RequestRender();
        }
        ScheduleExpiry();
    }

    private void OnRefreshTimerTick(DispatcherQueueTimer sender, object args)
    {
        _refreshTimer.Stop();
        if (_closed) return;
        Render();
    }

    private void RequestRender(bool immediate = false)
    {
        if (_closed) return;
        if (!_isShown || immediate || _state.Items.Count == 0)
        {
            _refreshTimer.Stop();
            Render();
            return;
        }

        var now = Environment.TickCount64;
        var elapsed = now - _lastRenderAt;
        if (elapsed >= MinimumRenderIntervalMs)
        {
            _refreshTimer.Stop();
            Render();
            return;
        }

        if (_refreshTimer.IsRunning) return;
        _refreshTimer.Interval = TimeSpan.FromMilliseconds(
            Math.Max(1, MinimumRenderIntervalMs - elapsed));
        _refreshTimer.Start();
    }

    private void Render()
    {
        if (_closed || _rendering) return;
        _rendering = true;
        try
        {
            _refreshTimer.Stop();
            if (_state.Items.Count == 0)
            {
                // Keep the last rendered rows until the whole card has faded out.
                if (_isShown && !_exiting) Animate(exiting: true);
                return;
            }

            var items = _state.Items.ToArray();
            Notifications.ItemsSource = items;
            PositionOnDisplay();
            if (!_isShown || _exiting) Animate(exiting: false);
            if (!_isShown)
            {
                _ = ShowWindow(_handle, SwShowNoActivate);
                _isShown = true;
#if DEBUG
                DebugTopmostCount++;
#endif
                _ = SetWindowPos(_handle, HwndTopmost, 0, 0, 0, 0,
                    SwpNoMove | SwpNoSize | SwpNoActivate | SwpNoOwnerZOrder);
            }
            _lastRenderAt = Environment.TickCount64;
            AutomationProperties.SetName(OsdRoot,
                string.Join(". ", items.Select(item => $"{item.Title}. {item.Body}")));
            FrameworkElementAutomationPeer.FromElement(OsdRoot)?
                .RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
#if DEBUG
            DebugRenderCount++;
#endif
        }
        finally
        {
            _rendering = false;
        }
    }

    private void Animate(bool exiting)
    {
        _animationTimer.Stop();
        _exiting = exiting;
        if (!_uiSettings.AnimationsEnabled || (exiting && _opacity <= InitialOpacity))
        {
            if (exiting) HideWindow();
            else SetOpacity(1);
            return;
        }

        if (!_isShown) SetOpacity(InitialOpacity);
        _fromOpacity = _opacity;
        _animationStart = Stopwatch.GetTimestamp();
        _animationTimer.Start();
#if DEBUG
        if (!_isShown) DebugEntranceCount++;
#endif
    }

    private void OnAnimationFrame(DispatcherQueueTimer sender, object args)
    {
        if (_closed || !_isShown || !sender.IsRunning) return;
        var t = Math.Min(1, Stopwatch.GetElapsedTime(_animationStart).TotalMilliseconds / (_exiting ? 140 : 180));
        var remaining = 1 - t;
        SetOpacity(_exiting ? _fromOpacity * (1 - t * t) : 1 - (1 - _fromOpacity) * remaining * remaining * remaining);
        if (t < 1) return;
        sender.Stop();
        if (_exiting) HideWindow();
    }

    private void SetOpacity(double opacity)
    {
        _opacity = opacity;
        EntranceOffset.Y = 8 * (1 - opacity);
        _ = SetLayeredWindowAttributes(_handle, 0, (byte)Math.Round(255 * opacity), LwaAlpha);
    }

    private void HideWindow()
    {
        if (!_isShown) return;
        _ = ShowWindow(_handle, SwHide);
        _isShown = false;
        _exiting = false;
        Notifications.ItemsSource = null;
        SetOpacity(1);
#if DEBUG
        DebugHideCount++;
#endif
        AutomationProperties.SetName(OsdRoot, string.Empty);
    }

    private void PositionOnDisplay()
    {
        if (_closed || _state.Items.Count == 0) return;
        var workArea = DisplayArea.Primary.WorkArea;
        var dpi = GetDpiForWindow(_handle);
        var scale = dpi > 0 ? dpi / 96d : 1d;
        var margin = (int)Math.Round(16 * scale);
        var widthDip = Math.Max(1, Math.Min(_preferredWidth, (workArea.Width - margin * 2) / scale));
        if (Math.Abs(OsdRoot.Width - widthDip) > 0.01)
        {
            OsdRoot.Width = widthDip;
        }
        OsdRoot.Measure(new Size(widthDip, double.PositiveInfinity));
        var width = Math.Max(1, (int)Math.Ceiling(widthDip * scale));
        var height = Math.Max(1, Math.Min((int)Math.Ceiling(OsdRoot.DesiredSize.Height * scale),
            workArea.Height - margin * 2));
        var x = Math.Max(workArea.X, workArea.X + workArea.Width - width - margin);
        var y = Math.Max(workArea.Y, workArea.Y + workArea.Height - height - margin);
        if (AppWindow.Position.X == x && AppWindow.Position.Y == y &&
            AppWindow.Size.Width == width && AppWindow.Size.Height == height)
        {
            return;
        }

#if DEBUG
        DebugMoveResizeCount++;
#endif
        AppWindow.MoveAndResize(new RectInt32(x, y, width, height));
    }

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    private static extern IntPtr GetWindowLongPtr(IntPtr window, int index);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
    private static extern IntPtr SetWindowLongPtr(IntPtr window, int index, IntPtr value);
    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(IntPtr window, IntPtr insertAfter, int x, int y, int width, int height, uint flags);
    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ShowWindow(IntPtr window, int command);
    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetLayeredWindowAttributes(IntPtr window, uint color, byte alpha, uint flags);
    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(IntPtr window);
    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);
}
