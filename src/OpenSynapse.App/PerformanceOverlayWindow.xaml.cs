using System.Runtime.InteropServices;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using OpenSynapse.App.Controls;
using OpenSynapse.App.ViewModels;
using OpenSynapse.Core.Storage;
using Windows.Graphics;
using Windows.System;
using WinRT;

namespace OpenSynapse.App;

public sealed partial class PerformanceOverlayWindow : Window
{
    private const int GwlStyle = -16;
    private const int GwlExStyle = -20;
    private const long WsDlgFrame = 0x00400000;
    private const long WsBorder = 0x00800000;
    private const long WsExToolWindow = 0x00000080;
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
    private static global::Windows.System.DispatcherQueueController? _systemDispatcherController;
    private readonly global::Windows.UI.Composition.Compositor _backdropCompositor;
    private readonly global::Windows.UI.Composition.CompositionColorBrush _transparentBackdrop;
    private readonly SubclassProcedure _backdropProcedure;
    private int _resizeStartScale;
    private double _resizeStartWidth;
    private double _resizeStartHeight;
    private double _resizeDeltaX;
    private double _resizeDeltaY;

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
        SetWindowLongPtr(_windowHandle, GwlExStyle, new IntPtr(extendedStyle | WsExToolWindow));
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
        EnsureSystemDispatcherQueue();
        _backdropCompositor = new();
        _transparentBackdrop = _backdropCompositor.CreateColorBrush(Microsoft.UI.Colors.Transparent);
        _backdropProcedure = HandleBackdropMessage;
        if (!SetWindowSubclass(_windowHandle, _backdropProcedure, 0x4F534F, 0))
            throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
        ConfigureTransparentBackdrop();
        this.As<Microsoft.UI.Composition.ICompositionSupportsSystemBackdrop>().SystemBackdrop = _transparentBackdrop;
        var dc = GetDC(_windowHandle);
        if (dc != IntPtr.Zero)
        {
            try { ClearNativeBackground(_windowHandle, dc); }
            finally { _ = ReleaseDC(_windowHandle, dc); }
        }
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
        ResizeGrip.IsEnabled = !editing;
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
        var resize = AppStrings.Text("PerformanceOverlayResize");
        AutomationProperties.SetName(ResizeGrip, resize);
        ToolTipService.SetToolTip(ResizeGrip, resize);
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
        OverlayCard.Measure(new global::Windows.Foundation.Size(PerformanceOverlayCard.CardWidthFor(options), double.PositiveInfinity));
        ApplySize();
    }

    private void ApplySize()
    {
        var scale = Options.ScalePercent / 100d;
        ScaleBox.Width = PerformanceOverlayCard.CardWidthFor(Options) * scale;
        ScaleBox.Height = Math.Ceiling(OverlayCard.DesiredSize.Height * scale);
        PositionOnDisplay();
    }

    private static void EnsureSystemDispatcherQueue()
    {
        if (global::Windows.System.DispatcherQueue.GetForCurrentThread() is not null) return;
        var options = new DispatcherQueueOptions { Size = Marshal.SizeOf<DispatcherQueueOptions>(), ThreadType = 2, ApartmentType = 2 };
        Marshal.ThrowExceptionForHR(CreateDispatcherQueueController(options, out var controller));
        try { _systemDispatcherController = MarshalInspectable<global::Windows.System.DispatcherQueueController>.FromAbi(controller); }
        finally { Marshal.Release(controller); }
        Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread().ShutdownStarting += async (_, args) =>
        {
            var deferral = args.GetDeferral();
            try { await _systemDispatcherController.ShutdownQueueAsync(); }
            finally { deferral.Complete(); }
        };
    }

    private void ConfigureTransparentBackdrop()
    {
        var margins = new NativeMargins();
        _ = DwmExtendFrameIntoClientArea(_windowHandle, ref margins);
        var region = CreateRectRgn(-2, -2, -1, -1);
        try
        {
            var blur = new DwmBlurBehind { Flags = 3, Enable = true, Region = region };
            _ = DwmEnableBlurBehindWindow(_windowHandle, ref blur);
        }
        finally { _ = DeleteObject(region); }
    }

    private static bool ClearNativeBackground(IntPtr window, IntPtr dc) =>
        GetClientRect(window, out var rect) && FillRect(dc, ref rect, GetStockObject(4)) != 0;

    private IntPtr HandleBackdropMessage(IntPtr window, uint message, IntPtr wParam, IntPtr lParam, nuint subclassId, nuint referenceData)
    {
        // Erase the opaque native client background so DWM can compose the XAML alpha.
        if (message == 0x0014 && ClearNativeBackground(window, wParam)) return new IntPtr(1);
        if (message == 0x031E) ConfigureTransparentBackdrop();
        return DefSubclassProc(window, message, wParam, lParam);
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
        for (var source = e.OriginalSource as DependencyObject; source is not null; source = VisualTreeHelper.GetParent(source))
            if (ReferenceEquals(source, ResizeGrip)) return;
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

    private void ResizeGripDragStarted(object sender, DragStartedEventArgs args) => BeginResize();

    private void BeginResize()
    {
        _settings.PerformanceOverlayX = AppWindow.Position.X;
        _settings.PerformanceOverlayY = AppWindow.Position.Y;
        _resizeStartScale = Options.ScalePercent;
        _resizeStartWidth = ScaleBox.Width;
        _resizeStartHeight = ScaleBox.Height;
        _resizeDeltaX = _resizeDeltaY = 0;
    }

    private void ResizeGripDragDelta(object sender, DragDeltaEventArgs args) =>
        ResizeFromDelta(args.HorizontalChange, args.VerticalChange);

    private void ResizeFromDelta(double horizontal, double vertical)
    {
        _resizeDeltaX += horizontal;
        _resizeDeltaY += vertical;
        var widthChange = _resizeDeltaX / _resizeStartWidth;
        var heightChange = _resizeDeltaY / _resizeStartHeight;
        var change = Math.Abs(widthChange) >= Math.Abs(heightChange) ? widthChange : heightChange;
        SetScale((int)Math.Round(_resizeStartScale * (1 + change)));
    }

    private void SetScale(int scale)
    {
        scale = Math.Clamp(scale, PerformanceOverlaySettings.MinimumScale, PerformanceOverlaySettings.MaximumScale);
        var options = _settings.GetPerformanceOverlay();
        if (options.ScalePercent == scale) return;
        _settings.PerformanceOverlay = options with { ScalePercent = scale };
        ApplySize();
    }

    private void ResizeGripDragCompleted(object sender, DragCompletedEventArgs args) => FinishResize(args.Canceled);

    private void FinishResize(bool canceled)
    {
        if (canceled || !SaveSettings()) SetScale(_resizeStartScale);
        SettingsChanged?.Invoke();
    }

    private void ResizeGripKeyDown(object sender, KeyRoutedEventArgs e)
    {
        var scale = e.Key switch
        {
            VirtualKey.Left or VirtualKey.Down => Options.ScalePercent - 5,
            VirtualKey.Right or VirtualKey.Up => Options.ScalePercent + 5,
            VirtualKey.Home => PerformanceOverlaySettings.MinimumScale,
            VirtualKey.End => PerformanceOverlaySettings.MaximumScale,
            _ => -1,
        };
        if (scale < 0) return;
        BeginResize();
        SetScale(scale);
        FinishResize(canceled: false);
        e.Handled = true;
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
        _ = RemoveWindowSubclass(_windowHandle, _backdropProcedure, 0x4F534F);
        this.As<Microsoft.UI.Composition.ICompositionSupportsSystemBackdrop>().SystemBackdrop = null;
        _transparentBackdrop.Dispose();
        _backdropCompositor.Dispose();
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

    [StructLayout(LayoutKind.Sequential)]
    private struct DwmBlurBehind
    {
        public uint Flags;
        [MarshalAs(UnmanagedType.Bool)] public bool Enable;
        public IntPtr Region;
        [MarshalAs(UnmanagedType.Bool)] public bool TransitionOnMaximized;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeMargins
    {
        public int Left, Right, Top, Bottom;
    }

    private delegate IntPtr SubclassProcedure(IntPtr window, uint message, IntPtr wParam, IntPtr lParam, nuint subclassId, nuint referenceData);

    [DllImport("comctl32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowSubclass(IntPtr window, SubclassProcedure procedure, nuint subclassId, nuint referenceData);

    [DllImport("comctl32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool RemoveWindowSubclass(IntPtr window, SubclassProcedure procedure, nuint subclassId);

    [DllImport("comctl32.dll")]
    private static extern IntPtr DefSubclassProc(IntPtr window, uint message, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern IntPtr GetDC(IntPtr window);

    [DllImport("user32.dll")]
    private static extern int ReleaseDC(IntPtr window, IntPtr dc);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetClientRect(IntPtr window, out NativeRect rect);

    [DllImport("user32.dll")]
    private static extern int FillRect(IntPtr dc, ref NativeRect rect, IntPtr brush);

    [DllImport("gdi32.dll")]
    private static extern IntPtr GetStockObject(int objectIndex);

    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateRectRgn(int left, int top, int right, int bottom);

    [DllImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeleteObject(IntPtr value);

    [DllImport("dwmapi.dll")]
    private static extern int DwmExtendFrameIntoClientArea(IntPtr window, ref NativeMargins margins);

    [StructLayout(LayoutKind.Sequential)]
    private struct DispatcherQueueOptions
    {
        public int Size;
        public int ThreadType;
        public int ApartmentType;
    }

    [DllImport("CoreMessaging.dll")]
    private static extern int CreateDispatcherQueueController(DispatcherQueueOptions options, out IntPtr controller);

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

    [DllImport("dwmapi.dll")]
    private static extern int DwmEnableBlurBehindWindow(IntPtr window, ref DwmBlurBehind blur);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetCursorPos(out NativePoint point);

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(
        IntPtr window, int attribute, ref int value, int size);
}
