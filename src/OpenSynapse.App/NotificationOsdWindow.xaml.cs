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
    private const long WsExLayered = 0x00080000;
    private const long WsExTransparent = 0x00000020;
    private const long WsExNoActivate = 0x08000000;
    private const uint SwpNoActivate = 0x0010;
    private const uint LwaAlpha = 0x00000002;
    private readonly IntPtr _handle;
    private readonly DispatcherQueueTimer _timer;
    private readonly OsdNotificationState _state = new();
    private double _preferredWidth = 300;
    private int _durationSeconds;
    private bool _closed;

#if DEBUG
    internal IReadOnlyList<OsdNotification> CurrentNotifications => _state.Items;
    internal bool IsExpiryTimerRunning => _timer.IsRunning;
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
        // Layered + transparent makes hit-testing pass through to other processes too.
        SetWindowLongPtr(_handle, GwlExStyle, new IntPtr(style | WsExToolWindow |
            WsExNoActivate | WsExLayered | WsExTransparent));
        var frame = GetWindowLongPtr(_handle, GwlStyle).ToInt64();
        SetWindowLongPtr(_handle, GwlStyle, new IntPtr(frame & ~0x00C40000L));
        _ = SetWindowPos(_handle, IntPtr.Zero, 0, 0, 0, 0, 0x0001 | 0x0002 | 0x0004 | 0x0020 | SwpNoActivate);
        _ = SetLayeredWindowAttributes(_handle, 0, 255, LwaAlpha);
        var rounded = 2;
        _ = DwmSetWindowAttribute(_handle, 33, ref rounded, sizeof(int));
        var border = unchecked((int)0xFFFFFFFE);
        _ = DwmSetWindowAttribute(_handle, 34, ref border, sizeof(int));
        _timer = DispatcherQueue.CreateTimer();
        _timer.IsRepeating = false;
        _timer.Tick += OnTimerTick;
        OsdRoot.SizeChanged += (_, _) => PositionOnDisplay();
        Closed += (_, _) =>
        {
            _closed = true;
            _timer.Stop();
            _timer.Tick -= OnTimerTick;
            _state.Clear();
        };
    }

    internal void ApplySettings(AppBehaviorSettings settings)
    {
        _preferredWidth = settings.NotificationOsdCompact ? 300 : 360;
        _durationSeconds = settings.NotificationOsdDurationSeconds;
        OsdRoot.Padding = settings.NotificationOsdCompact
            ? new Thickness(12, 10, 12, 12) : new Thickness(18, 14, 18, 16);
        OsdContent.Spacing = settings.NotificationOsdCompact ? 6 : 12;
        PositionOnDisplay();
    }

    internal void ShowNotification(string title, string body, string tag)
    {
        if (_closed) return;
        var duration = tag.StartsWith("battery-", StringComparison.Ordinal) || tag == "macro-playback"
            ? 4000 : 2000;
        if (_durationSeconds > 0) duration = _durationSeconds * 1000;
        _state.Publish(tag, title, body, Environment.TickCount64, duration);
        RefreshNotifications();
        AppWindow.Show(false);
        AutomationProperties.SetName(OsdRoot, string.Join(". ", _state.Items.Select(item => $"{item.Title}. {item.Body}")));
        FrameworkElementAutomationPeer.FromElement(OsdRoot)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
    }

    private void OnTimerTick(DispatcherQueueTimer sender, object args)
    {
        if (_closed) return;
        _state.RemoveExpired(Environment.TickCount64);
        RefreshNotifications();
    }

    private void RefreshNotifications()
    {
        _timer.Stop();
        Notifications.ItemsSource = _state.Items.ToArray();
        if (_state.Remaining(Environment.TickCount64) is not { } remaining)
        {
            AppWindow.Hide();
            return;
        }
        PositionOnDisplay();
        _timer.Interval = remaining;
        _timer.Start();
    }

    private void PositionOnDisplay()
    {
        if (_closed || _state.Items.Count == 0) return;
        var workArea = DisplayArea.Primary.WorkArea;
        var dpi = GetDpiForWindow(_handle);
        var scale = dpi > 0 ? dpi / 96d : 1d;
        var margin = (int)Math.Round(16 * scale);
        OsdRoot.Width = Math.Max(1, Math.Min(_preferredWidth, (workArea.Width - margin * 2) / scale));
        OsdRoot.Measure(new Size(OsdRoot.Width, double.PositiveInfinity));
        var width = Math.Max(1, (int)Math.Ceiling(OsdRoot.Width * scale));
        var height = Math.Max(1, Math.Min((int)Math.Ceiling(OsdRoot.DesiredSize.Height * scale), workArea.Height - margin * 2));
        var x = Math.Max(workArea.X, workArea.X + workArea.Width - width - margin);
        var y = Math.Max(workArea.Y, workArea.Y + workArea.Height - height - margin);
        var bounds = new RectInt32(x, y, width, height);
        if (AppWindow.Position.X != x || AppWindow.Position.Y != y ||
            AppWindow.Size.Width != width || AppWindow.Size.Height != height) AppWindow.MoveAndResize(bounds);
        _ = SetWindowPos(_handle, new IntPtr(-1), 0, 0, 0, 0, 0x0001 | 0x0002 | SwpNoActivate);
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
    private static extern bool SetLayeredWindowAttributes(IntPtr window, uint color, byte alpha, uint flags);
    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(IntPtr window);
    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);
}
