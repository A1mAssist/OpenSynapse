using System.Runtime.InteropServices;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Input;
using OpenSynapse.App.Controls;
using OpenSynapse.App.ViewModels;
using OpenSynapse.Core.Storage;
using Windows.Graphics;

namespace OpenSynapse.App;

public sealed partial class PerformanceOverlayWindow : Window
{
    private const int GwlStyle = -16;
    private const int GwlExStyle = -20;
    private const long WsDlgFrame = 0x00400000;
    private const long WsBorder = 0x00800000;
    private const long WsExToolWindow = 0x00000080;
    private const long WsExLayer = 0x00080000;
    private const long WsExWindowEdge = 0x00000100;
    private const long WsExStaticEdge = 0x00020000;
    private const uint SwpNoSize = 0x0001;
    private const uint SwpNoMove = 0x0002;
    private const uint SwpNoZOrder = 0x0004;
    private const uint SwpNoActivate = 0x0010;
    private const uint SwpFrameChanged = 0x0020;
    private const int DwmWindowCornerPreference = 33;
    private const int DwmWindowCornerRound = 2;
    private const int DwmBorderColor = 34;
    private const int DwmBorderColorDark = 0x001A1A1A;
    private const uint LwaAlpha = 0x00000002;
    private const byte OverlayAlpha = 232;
    private const double ScreenMarginDip = 16;
    private const int DragThresholdPixels = 3;
    private readonly MainViewModel _viewModel;
    private readonly AppBehaviorSettings _settings;
    private readonly IntPtr _windowHandle;
    private double _rasterizationScale;
    private PerformanceOverlaySettings? _previewOptions;
    private PerformanceOverlaySettings Options => _previewOptions ?? _settings.GetPerformanceOverlay();
    private bool _closed;
    private bool _dragging;
    private bool _dragMoved;
    private NativePoint _dragStartCursor;
    private PointInt32 _dragStartWindow;

    public event Action? CustomizeRequested;
    public event Action? SettingsRequested;
    public event Action? CloseRequested;

    public PerformanceOverlayWindow(MainViewModel viewModel, AppBehaviorSettings settings)
    {
        InitializeComponent();
        _viewModel = viewModel;
        DragRegion.DataContext = viewModel;
        _settings = settings;
        OverlayCard.Initialize(viewModel, settings.GetPerformanceOverlay());
        AppWindow.IsShownInSwitchers = false;
        if (AppWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.SetBorderAndTitleBar(false, false);
            presenter.IsResizable = false;
            presenter.IsMaximizable = false;
            presenter.IsMinimizable = false;
            presenter.IsAlwaysOnTop = _settings.PerformanceOverlayAlwaysOnTop;
        }

        _windowHandle = WinRT.Interop.WindowNative.GetWindowHandle(this);
        var extendedStyle = GetWindowLongPtr(_windowHandle, GwlExStyle).ToInt64();
        extendedStyle &= ~(WsExWindowEdge | WsExStaticEdge);
        SetWindowLongPtr(_windowHandle, GwlExStyle, new IntPtr(extendedStyle | WsExToolWindow | WsExLayer));
        var style = GetWindowLongPtr(_windowHandle, GwlStyle).ToInt64();
        style &= ~(WsDlgFrame | WsBorder);
        SetWindowLongPtr(_windowHandle, GwlStyle, new IntPtr(style));
        _ = SetWindowPos(
            _windowHandle,
            IntPtr.Zero,
            0,
            0,
            0,
            0,
            SwpNoMove | SwpNoSize | SwpNoZOrder | SwpNoActivate | SwpFrameChanged);
        _ = SetLayeredWindowAttributes(_windowHandle, 0, OverlayAlpha, LwaAlpha);
        var round = DwmWindowCornerRound;
        _ = DwmSetWindowAttribute(_windowHandle, DwmWindowCornerPreference, ref round, sizeof(int));
        var borderColor = DwmBorderColorDark;
        _ = DwmSetWindowAttribute(_windowHandle, DwmBorderColor, ref borderColor, sizeof(int));
        RefreshLocalization();
        DragRegion.Loaded += (_, _) =>
        {
            if (DragRegion.XamlRoot is { } root) root.Changed += OnXamlRootChanged;
            ApplyLayout();
        };
        Closed += OnClosed;
    }

    internal void RefreshLayout(PerformanceOverlaySettings? preview = null, bool editing = false)
    {
        _previewOptions = preview;
        CustomizeMenuItem.IsEnabled = !editing;
        DetailedModeMenuItem.IsEnabled = !editing;
        ApplyLayout();
    }

    /// <summary>Re-applies the saved z-order after the setting changes.</summary>
    internal void RefreshAlwaysOnTop()
    {
        if (AppWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.IsAlwaysOnTop = _settings.PerformanceOverlayAlwaysOnTop;
        }

        ApplyLayout();
    }

    internal void RefreshLocalization()
    {
        Title = AppStrings.Text("PerformanceOverlayTitle");
        CustomizeMenuItem.Text = AppStrings.Text("PerformanceOverlayCustomize");
        DetailedModeMenuItem.Text = AppStrings.Text("PerformanceOverlayPresetDetailed");
        ResetPositionMenuItem.Text = AppStrings.Text("PerformanceOverlayMenuResetPosition");
        SettingsMenuItem.Text = AppStrings.Text("PerformanceOverlayMenuSettings");
        CloseMenuItem.Text = AppStrings.Text("PerformanceOverlayMenuClose");
        AutomationProperties.SetName(DragRegion, Title);
        ApplyLayout();
    }

    private void ApplyLayout()
    {
        if (IsWindowVisible(_windowHandle) && GetWindowRect(_windowHandle, out var current))
        {
            _settings.PerformanceOverlayX = current.Left;
            _settings.PerformanceOverlayY = current.Top;
        }

        var options = Options;
        OverlayCard.UpdateOptions(options);
        DetailedModeMenuItem.IsChecked = options.Metrics == PerformanceOverlayMetric.All && options.ShowGraph;
        OverlayCard.Measure(new global::Windows.Foundation.Size(PerformanceOverlayCard.CardWidth, double.PositiveInfinity));
        var scale = options.ScalePercent / 100d;
        ScaleBox.Width = PerformanceOverlayCard.CardWidth * scale;
        ScaleBox.Height = Math.Ceiling(OverlayCard.DesiredSize.Height * scale);
        PositionOnDisplay();
    }

    private void OnXamlRootChanged(XamlRoot sender, XamlRootChangedEventArgs args)
    {
        if (_closed || Math.Abs(_rasterizationScale - sender.RasterizationScale) < .001) return;
        _rasterizationScale = sender.RasterizationScale;
        ApplyLayout();
    }

    private void PositionOnDisplay()
    {
        var dpi = GetDpiForWindow(_windowHandle);
        var scale = dpi > 0 ? dpi / 96d : 1d;
        var widthDip = ScaleBox.Width;
        var heightDip = ScaleBox.Height;
        var width = Math.Max(1, (int)Math.Round(widthDip * scale));
        var height = Math.Max(1, (int)Math.Round(heightDip * scale));
        var display = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Primary);
        var workArea = display.WorkArea;
        var x = _settings.PerformanceOverlayX ??
            workArea.X + workArea.Width - width - (int)Math.Round(ScreenMarginDip * scale);
        var y = _settings.PerformanceOverlayY ??
            workArea.Y + (int)Math.Round(ScreenMarginDip * scale);
        workArea = DisplayArea.GetFromPoint(
            new PointInt32(x, y),
            DisplayAreaFallback.Primary).WorkArea;
        height = Math.Min(height, Math.Max(1, workArea.Height - (int)(ScreenMarginDip * scale * 2)));
        x = Math.Clamp(x, workArea.X, Math.Max(workArea.X, workArea.X + workArea.Width - width));
        y = Math.Clamp(y, workArea.Y, Math.Max(workArea.Y, workArea.Y + workArea.Height - height));
        AppWindow.MoveAndResize(new RectInt32(x, y, width, height));
        // Topmost keeps the overlay above the desktop but can break DirectFlip in borderless
        // games, so the user decides. The presenter flag and this call must always agree.
        _ = SetWindowPos(
            _windowHandle,
            _settings.PerformanceOverlayAlwaysOnTop ? new IntPtr(-1) : IntPtr.Zero,
            0,
            0,
            0,
            0,
            SwpNoMove | SwpNoSize | SwpNoActivate);
    }

    private void DragRegionPointerPressed(object sender, PointerRoutedEventArgs e)
    {
        if (!e.GetCurrentPoint(DragRegion).Properties.IsLeftButtonPressed) return;
        if (!GetCursorPos(out var cursor)) return;
        _dragStartCursor = cursor;
        _dragStartWindow = AppWindow.Position;
        _dragging = true;
        _dragMoved = false;
        DragRegion.CapturePointer(e.Pointer);
        e.Handled = true;
    }

    private void DragRegionPointerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (!_dragging || !GetCursorPos(out var cursor)) return;
        var deltaX = cursor.X - _dragStartCursor.X;
        var deltaY = cursor.Y - _dragStartCursor.Y;
        if (!_dragMoved &&
            Math.Abs(deltaX) < DragThresholdPixels &&
            Math.Abs(deltaY) < DragThresholdPixels)
        {
            return;
        }
        _dragMoved = true;

        var size = AppWindow.Size;
        var display = DisplayArea.GetFromPoint(
            new PointInt32(cursor.X, cursor.Y),
            DisplayAreaFallback.Nearest);
        var workArea = display.WorkArea;
        var x = Math.Clamp(
            _dragStartWindow.X + deltaX,
            workArea.X,
            Math.Max(workArea.X, workArea.X + workArea.Width - size.Width));
        var y = Math.Clamp(
            _dragStartWindow.Y + deltaY,
            workArea.Y,
            Math.Max(workArea.Y, workArea.Y + workArea.Height - size.Height));
        var current = AppWindow.Position;
        if (current.X == x && current.Y == y) return;
        AppWindow.Move(new PointInt32(x, y));
        e.Handled = true;
    }

    private void DragRegionPointerReleased(object sender, PointerRoutedEventArgs e)
    {
        if (!_dragging) return;
        EndDrag();
        e.Handled = true;
    }

    private void DragRegionPointerCanceled(object sender, PointerRoutedEventArgs e) => EndDrag();

    private void DragRegionPointerCaptureLost(object sender, PointerRoutedEventArgs e) => EndDrag();

    private void EndDrag()
    {
        if (!_dragging) return;
        _dragging = false;
        DragRegion.ReleasePointerCaptures();
        SavePosition();
    }

    private void DetailedModeMenuItemClick(object sender, RoutedEventArgs e)
    {
        var detailed = DetailedModeMenuItem.IsChecked;
        var previous = _settings.PerformanceOverlay;
        var previousDetailed = _settings.PerformanceOverlayDetailed;
        _settings.PerformanceOverlayDetailed = detailed;
        var preset = PerformanceOverlaySettings.Preset(detailed);
        _settings.PerformanceOverlay = _settings.GetPerformanceOverlay() with { Metrics = preset.Metrics, ShowGraph = preset.ShowGraph };
        if (!SaveSettings())
        {
            _settings.PerformanceOverlayDetailed = previousDetailed;
            _settings.PerformanceOverlay = previous;
        }
        ApplyLayout();
        SettingsChanged?.Invoke();
    }

    private void ResetPositionMenuItemClick(object sender, RoutedEventArgs e)
    {
        _settings.PerformanceOverlayX = null;
        _settings.PerformanceOverlayY = null;
        SaveSettings();
        PositionOnDisplay();
    }

    public event Action? SettingsChanged;

    private void CustomizeMenuItemClick(object sender, RoutedEventArgs e) => CustomizeRequested?.Invoke();

    private void SettingsMenuItemClick(object sender, RoutedEventArgs e) =>
        SettingsRequested?.Invoke();

    private void CloseMenuItemClick(object sender, RoutedEventArgs e)
    {
        _settings.PerformanceOverlayEnabled = false;
        SaveSettings();
        CloseRequested?.Invoke();
    }

    private void OnClosed(object sender, WindowEventArgs args)
    {
        if (_closed) return;
        _closed = true;
        if (DragRegion.XamlRoot is { } root) root.Changed -= OnXamlRootChanged;
        OverlayCard.Stop();
        SavePosition();
    }

    private void SavePosition()
    {
        if (!GetWindowRect(_windowHandle, out var rect)) return;
        var width = rect.Right - rect.Left;
        var height = rect.Bottom - rect.Top;
        var workArea = DisplayArea.GetFromPoint(
            new PointInt32(rect.Left, rect.Top),
            DisplayAreaFallback.Primary).WorkArea;
        _settings.PerformanceOverlayX = Math.Clamp(
            rect.Left,
            workArea.X,
            Math.Max(workArea.X, workArea.X + workArea.Width - width));
        _settings.PerformanceOverlayY = Math.Clamp(
            rect.Top,
            workArea.Y,
            Math.Max(workArea.Y, workArea.Y + workArea.Height - height));
        SaveSettings();
    }

    private bool SaveSettings()
    {
        try
        {
            _settings.Save();
            return true;
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException or
            InvalidOperationException or System.Security.SecurityException)
        {
            _viewModel.ReportApplicationError(AppStrings.FormatText("BehaviorSettingError", exception.Message));
            return false;
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativePoint
    {
        public int X;
        public int Y;
    }

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    private static extern IntPtr GetWindowLongPtr(IntPtr window, int index);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
    private static extern IntPtr SetWindowLongPtr(IntPtr window, int index, IntPtr value);

    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(IntPtr window);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowRect(IntPtr window, out NativeRect rect);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindowVisible(IntPtr window);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(
        IntPtr window,
        IntPtr insertAfter,
        int x,
        int y,
        int width,
        int height,
        uint flags);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetLayeredWindowAttributes(
        IntPtr window,
        uint colorKey,
        byte alpha,
        uint flags);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetCursorPos(out NativePoint point);

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(
        IntPtr window, int attribute, ref int value, int size);
}
