using System.ComponentModel;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Data;
using Microsoft.UI.Xaml.Media;
using OpenSynapse.App.ViewModels;
using OpenSynapse.Core.Storage;

namespace OpenSynapse.App.Controls;

public sealed partial class PerformanceOverlayCard : UserControl
{
    internal const double CardWidth = 340;
    internal const double HorizontalCardWidth = 960;
    private const int HistoryLength = 24;
    private readonly Queue<double> _cpuHistory = new();
    private readonly Queue<double> _gpuHistory = new();
    private readonly Dictionary<string, TextBlock> _batteryValues = new(StringComparer.OrdinalIgnoreCase);
    private readonly DispatcherQueueTimer _batteryTimer;
    private readonly Brush _batteryOfflineBrush = new SolidColorBrush(global::Windows.UI.Color.FromArgb(0xA8, 0xFF, 0xFF, 0xFF));
    private Brush _textBrush = new SolidColorBrush(global::Windows.UI.Color.FromArgb(0xFF, 0xFF, 0xFF, 0xFF));
    private MainViewModel? _model;
    private PerformanceOverlaySettings _options = new();
    private bool _observing;

    internal static double CardWidthFor(PerformanceOverlaySettings options) =>
        options.Layout == PerformanceOverlayLayout.HorizontalLongBar ? HorizontalCardWidth : CardWidth;

    internal static readonly (PerformanceOverlayMetric Metric, string Path)[] MetricBindings =
    [
        (PerformanceOverlayMetric.CpuTemperature, "Telemetry.CpuTemperatureText"),
        (PerformanceOverlayMetric.CpuPower, "Telemetry.CpuPowerText"),
        (PerformanceOverlayMetric.CpuUsage, "Telemetry.CpuValue"),
        (PerformanceOverlayMetric.CpuClock, "Telemetry.CpuClockText"),
        (PerformanceOverlayMetric.CpuVoltage, "Telemetry.CpuVoltageText"),
        (PerformanceOverlayMetric.CpuLimits, "Telemetry.CpuLimitsText"),
        (PerformanceOverlayMetric.GpuTemperature, "Telemetry.GpuTemperatureText"),
        (PerformanceOverlayMetric.GpuPower, "Telemetry.GpuPowerText"),
        (PerformanceOverlayMetric.GpuUsage, "Telemetry.GpuValue"),
        (PerformanceOverlayMetric.GpuClock, "Telemetry.GpuClockText"),
        (PerformanceOverlayMetric.Memory, "Telemetry.MemoryUsedText"),
        (PerformanceOverlayMetric.VideoMemory, "Telemetry.GpuMemoryUsedText"),
        (PerformanceOverlayMetric.MemoryClock, "Telemetry.MemoryClockText"),
        (PerformanceOverlayMetric.CpuFan, "Blade.CurrentFanCpuRpmText"),
        (PerformanceOverlayMetric.GpuFan, "Blade.CurrentFanGpuRpmText"),
    ];

    public PerformanceOverlayCard()
    {
        InitializeComponent();
        _batteryTimer = DispatcherQueue.CreateTimer();
        _batteryTimer.Interval = TimeSpan.FromSeconds(2);
        _batteryTimer.Tick += (_, _) => RefreshBatteries();
        Loaded += (_, _) => StartObserving();
        Unloaded += (_, _) => StopObserving();
    }

    internal void Initialize(MainViewModel model, PerformanceOverlaySettings options)
    {
        StopObserving();
        _model = model;
        DataContext = model;
        UpdateOptions(options);
        if (IsLoaded) StartObserving();
    }

    internal void UpdateOptions(PerformanceOverlaySettings options)
    {
        _options = options;
        CardBorder.Width = CardWidthFor(options);
        CardBackground.Opacity = 1 - options.BackgroundTransparencyPercent / 100d;
        _textBrush = TextBrush;
        ModeText.Foreground = _textBrush;
        GraphLabel.Foreground = _textBrush;
        EmptyHint.Foreground = _textBrush;
        ModeHeader.Visibility = options.Shows(PerformanceOverlayMetric.PerformanceMode) ? Visibility.Visible : Visibility.Collapsed;
        GraphPanel.Visibility = options.ShowGraph ? Visibility.Visible : Visibility.Collapsed;
        GraphLabel.Text = AppStrings.Text("PerformanceOverlayGraphLabel");
        EmptyHint.Text = AppStrings.Text("PerformanceOverlayChooseItems");
        EmptyHint.Visibility = options.IsEmpty ? Visibility.Visible : Visibility.Collapsed;
        MetricsGrid.Children.Clear();
        MetricsGrid.RowDefinitions.Clear();
        HorizontalMetricsRow.Children.Clear();
        var horizontal = options.Layout == PerformanceOverlayLayout.HorizontalLongBar;
        MetricsGrid.Visibility = horizontal ? Visibility.Collapsed : Visibility.Visible;
        HorizontalMetricsScroll.Visibility = horizontal ? Visibility.Visible : Visibility.Collapsed;
        var index = 0;
        foreach (var (metric, path) in MetricBindings.Where(item => options.Shows(item.Metric)))
        {
            if (index % 2 == 0) MetricsGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var label = Label(AppStrings.Text("PerformanceOverlayMetric" + metric), 11.5);
            label.Opacity = .75;
            var value = Label(string.Empty, 14);
            value.FontFamily = (FontFamily)Application.Current.Resources["AppFontSemiBoldFamily"];
            value.SetBinding(TextBlock.TextProperty, new Binding { Path = new PropertyPath(path), Mode = BindingMode.OneWay });
            if (metric == PerformanceOverlayMetric.CpuLimits)
                value.SetBinding(ToolTipService.ToolTipProperty, new Binding { Path = new PropertyPath("Telemetry.CpuLimitDetails") });
            AutomationProperties.SetAutomationId(value, "OverlayValue" + metric);
            if (horizontal)
            {
                var cell = HorizontalCell();
                cell.Children.Add(label);
                cell.Children.Add(value);
                HorizontalMetricsRow.Children.Add(cell);
            }
            else
            {
                var cell = Row();
                Grid.SetColumn(value, 1);
                cell.Children.Add(label);
                cell.Children.Add(value);
                Grid.SetRow(cell, index / 2);
                Grid.SetColumn(cell, index % 2);
                MetricsGrid.Children.Add(cell);
            }
            index++;
        }
        MetricsGrid.Visibility = !horizontal && index > 0 ? Visibility.Visible : Visibility.Collapsed;
        HorizontalMetricsScroll.Visibility = horizontal && index > 0 ? Visibility.Visible : Visibility.Collapsed;
        var graphWidth = horizontal ? HorizontalCardWidth - 40 : 300;
        GraphCanvas.Width = graphWidth;
        GraphLineTop.X2 = graphWidth;
        GraphLineMiddle.X2 = graphWidth;
        GraphLineBottom.X2 = graphWidth;
        if (options.ShowGraph && _cpuHistory.Count > 0)
        {
            CpuSparkline.Points = Points(_cpuHistory, graphWidth);
            GpuSparkline.Points = Points(_gpuHistory, graphWidth);
        }
        BatteryPanel.Children.Clear();
        _batteryValues.Clear();
        foreach (var battery in options.Batteries)
        {
            var row = Row();
            row.Children.Add(Label(battery.Name, 12));
            var value = Label(string.Empty, 14);
            value.Foreground = (Brush)Application.Current.Resources["AccentBrush"];
            AutomationProperties.SetAutomationId(value, "OverlayBattery:" + battery.Key);
            Grid.SetColumn(value, 1);
            row.Children.Add(value);
            BatteryPanel.Children.Add(row);
            _batteryValues[battery.Key] = value;
        }
        BatteryPanel.Visibility = _batteryValues.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (_observing && _batteryValues.Count > 0) _batteryTimer.Start();
        else _batteryTimer.Stop();
        if (!options.ShowGraph)
        {
            _cpuHistory.Clear();
            _gpuHistory.Clear();
            CpuSparkline.Points.Clear();
            GpuSparkline.Points.Clear();
        }
        else if (_cpuHistory.Count == 0) AddGraphSample();
        UpdateModeIcon();
        RefreshBatteries();
    }

    /// <summary>The card background stays dark regardless of the app theme; default to white text unless customized.</summary>
    internal Brush TextBrush => TryGetTextColorBrush(_options.TextColor);

    private static Grid Row()
    {
        var row = new Grid { ColumnSpacing = 6 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        return row;
    }

    private static StackPanel HorizontalCell()
    {
        var cell = new StackPanel { Width = 96, Spacing = 2 };
        return cell;
    }

    internal static Brush TryGetTextColorBrush(string? value) => PerformanceOverlaySettings.TryGetTextColor(value, out var red, out var green, out var blue)
        ? new SolidColorBrush(global::Windows.UI.Color.FromArgb(0xFF, red, green, blue))
        : WhiteTextBrush;

    private static readonly Brush WhiteTextBrush = new SolidColorBrush(global::Windows.UI.Color.FromArgb(0xFF, 0xFF, 0xFF, 0xFF));

    private TextBlock Label(string text, double size)
    {
        var label = new TextBlock
        {
            Text = text, FontSize = size, Foreground = _textBrush,
            TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center,
        };
        if (text.Length > 0) ToolTipService.SetToolTip(label, text);
        return label;
    }

    private void StartObserving()
    {
        if (_observing || _model is null) return;
        _observing = true;
        _model.Telemetry.PropertyChanged += OnTelemetryChanged;
        _model.Blade.PropertyChanged += OnBladeChanged;
        if (_batteryValues.Count > 0) _batteryTimer.Start();
        RefreshBatteries();
    }

    private void StopObserving()
    {
        _batteryTimer.Stop();
        if (!_observing || _model is null) return;
        _model.Telemetry.PropertyChanged -= OnTelemetryChanged;
        _model.Blade.PropertyChanged -= OnBladeChanged;
        _observing = false;
    }

    internal void Stop() => StopObserving();

    private void OnTelemetryChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (_options.ShowGraph && args.PropertyName == nameof(TelemetryWorkspace.TelemetryTimeText)) AddGraphSample();
    }

    private void OnBladeChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName is nameof(BladeWorkspace.PerformanceModeIndex) or nameof(BladeWorkspace.PerformanceModeCards)) UpdateModeIcon();
    }

    private void UpdateModeIcon()
    {
        if (_model is null) return;
        var cards = _model.Blade.PerformanceModeCards;
        var index = _model.Blade.PerformanceModeIndex;
        ModeIcon.Glyph = index >= 0 && index < cards.Count ? cards[index].IconGlyph : "\uE945";
    }

    private void RefreshBatteries()
    {
        if (_model is null || _batteryValues.Count == 0) return;
        var connected = _model.Tray.OverlayBatteries.ToDictionary(item => item.Key, StringComparer.OrdinalIgnoreCase);
        foreach (var (key, value) in _batteryValues)
        {
            value.Text = !connected.TryGetValue(key, out var battery)
                ? AppStrings.Text("PerformanceOverlayBatteryOffline")
                : battery.Percent is { } percent ? $"{percent}%" : "--";
            value.Foreground = battery?.Percent is not null
                ? (Brush)Application.Current.Resources["AccentBrush"]
                : _batteryOfflineBrush;
            if (battery?.IsCharging == true) value.Text += " ⚡";
        }
    }

    private void AddGraphSample()
    {
        if (_model is null) return;
        Add(_cpuHistory, _model.Telemetry.CpuPercent);
        Add(_gpuHistory, _model.Telemetry.GpuPercent);
        CpuSparkline.Points = Points(_cpuHistory, GraphCanvas.Width);
        GpuSparkline.Points = Points(_gpuHistory, GraphCanvas.Width);
    }

    private static void Add(Queue<double> history, double value)
    {
        history.Enqueue(double.IsFinite(value) ? Math.Clamp(value, 0, 100) : 0);
        while (history.Count > HistoryLength) history.Dequeue();
    }

    private static PointCollection Points(IEnumerable<double> history, double width)
    {
        var points = new PointCollection();
        var index = 0;
        foreach (var value in history) points.Add(new global::Windows.Foundation.Point(index++ * width / (HistoryLength - 1), 70 - value * .7));
        return points;
    }
}
