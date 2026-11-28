using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Data;
using Microsoft.UI.Xaml.Media;
using OpenSynapse.Core.Lighting;
using Windows.UI;

namespace OpenSynapse.App.Views;

public sealed partial class StudioEffectInspector : UserControl
{
    private static readonly (string Hex, string LabelKey)[] Palette =
    [
        ("#44D62C", "LightingStudioColorRazerGreen"),
        ("#00D4D4", "LightingStudioColorCyan"),
        ("#0066FF", "LightingStudioColorBlue"),
        ("#8A2BE2", "LightingStudioColorPurple"),
        ("#FF2B2B", "LightingStudioColorRed"),
        ("#FF7A00", "LightingStudioColorOrange"),
        ("#FFD400", "LightingStudioColorYellow"),
        ("#FFFFFF", "LightingStudioColorWhite"),
    ];

    private StudioEffectParams? _parameters;

    public StudioEffectInspector()
    {
        InitializeComponent();
    }

    public StudioEffectParams? Parameters
    {
        get => _parameters;
        set
        {
            if (ReferenceEquals(_parameters, value)) return;
            _parameters = value;
            Refresh();
        }
    }

    public event EventHandler? Changed;

    public event EventHandler<StudioPresetEditRequest>? EditPresetRequested;

    public void Refresh()
    {
        if (Rows is null) return;
        Rows.Children.Clear();
        if (_parameters is not { } parameters) return;

        if (parameters.Effect == StudioEffectKind.Ambient)
        {
            Rows.Children.Add(BuildAmbientScopeRow());
            Rows.Children.Add(BuildAmbientMappingRow());
        }
        var descriptor = StudioEffectCatalog.Get(parameters.Effect);
        foreach (var field in descriptor.Fields.OrderBy(field => field == StudioParameterField.ScreenRect))
        {
            if (BuildRow(field, descriptor) is { } row)
            {
                row.Tag = field switch
                {
                    StudioParameterField.Color or StudioParameterField.Color2 or
                        StudioParameterField.ColorStops or StudioParameterField.CenterPoint => 2,
                    StudioParameterField.ScreenRect or StudioParameterField.GenerateConfig or
                        StudioParameterField.Preset or StudioParameterField.MediaSrc => int.MaxValue,
                    _ => 1,
                };
                Rows.Children.Add(row);
            }
        }
        ArrangeRows();
    }

    private void RowsSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (Math.Abs(e.NewSize.Width - e.PreviousSize.Width) > 0.5) ArrangeRows();
    }

    private void ArrangeRows()
    {
        var columns = Math.Clamp((int)((Rows.ActualWidth + 12) / 150), 1, 6);
        if (Rows.ColumnDefinitions.Count != columns)
        {
            Rows.ColumnDefinitions.Clear();
            for (var index = 0; index < columns; index++)
                Rows.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        }
        var row = 0;
        var column = 0;
        foreach (var child in Rows.Children.OfType<FrameworkElement>())
        {
            var span = Math.Min(child.Tag is int requested ? requested : 1, columns);
            if (column + span > columns) { row++; column = 0; }
            Grid.SetRow(child, row);
            Grid.SetColumn(child, column);
            Grid.SetColumnSpan(child, span);
            child.VerticalAlignment = VerticalAlignment.Top;
            column += span;
        }
        var count = Rows.Children.Count == 0 ? 0 : row + 1;
        while (Rows.RowDefinitions.Count > count) Rows.RowDefinitions.RemoveAt(Rows.RowDefinitions.Count - 1);
        while (Rows.RowDefinitions.Count < count) Rows.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
    }

    private FrameworkElement? BuildRow(StudioParameterField field, StudioEffectDescriptor descriptor) => field switch
    {
        StudioParameterField.Color => BuildColorRow("LightingStudioParamColor", secondary: false),
        StudioParameterField.Color2 => BuildColorRow("LightingStudioParamColor2", secondary: true),
        StudioParameterField.ColorStops => BuildPaletteRow(),
        StudioParameterField.RandomColor => BuildToggle("LightingStudioParamRandomColor", nameof(StudioEffectParams.RandomColor)),
        StudioParameterField.Duration => BuildDurationRow(descriptor),
        StudioParameterField.Pause => BuildPauseRow(),
        StudioParameterField.Cycles => BuildCyclesRow(),
        StudioParameterField.PlaybackStart => BuildPlaybackRow(
            "LightingStudioParamPlaybackStart", _parameters!.PlaybackStart, value => _parameters.PlaybackStart = value),
        StudioParameterField.PlaybackEnd => BuildPlaybackRow(
            "LightingStudioParamPlaybackEnd", _parameters!.PlaybackEnd, value => _parameters.PlaybackEnd = value),
        StudioParameterField.Speed => BuildRangeSlider("LightingStudioParamSpeed", nameof(StudioEffectParams.Speed), descriptor.Ranges[StudioParameterField.Speed]),
        StudioParameterField.Width => BuildRangeSlider("LightingStudioParamWidth", nameof(StudioEffectParams.Width), descriptor.Ranges[StudioParameterField.Width]),
        StudioParameterField.Angle => BuildRangeSlider("LightingStudioParamAngle", nameof(StudioEffectParams.Angle), descriptor.Ranges[StudioParameterField.Angle], new RoundedIntConverter()),
        StudioParameterField.Split => BuildToggle("LightingStudioParamSplit", nameof(StudioEffectParams.Split), new SplitConverter()),
        StudioParameterField.CenterPoint => BuildCenterPointRow(),
        StudioParameterField.Counterclockwise => BuildToggle("LightingStudioParamCounterclockwise", nameof(StudioEffectParams.Counterclockwise)),
        StudioParameterField.Density => BuildRangeSlider("LightingStudioParamDensity", nameof(StudioEffectParams.Density), descriptor.Ranges[StudioParameterField.Density]),
        StudioParameterField.Seed => BuildRangeSlider("LightingStudioParamSeed", nameof(StudioEffectParams.FireSeed), descriptor.Ranges[StudioParameterField.Seed], new RoundedIntConverter()),
        StudioParameterField.Rate => BuildRangeSlider("LightingStudioParamRate", nameof(StudioEffectParams.FireRate), descriptor.Ranges[StudioParameterField.Rate], new RoundedIntConverter()),
        StudioParameterField.Boost => BuildRangeSlider("LightingStudioParamBoost", nameof(StudioEffectParams.Boost), descriptor.Ranges[StudioParameterField.Boost]),
        StudioParameterField.AutoBoost => BuildToggle("LightingStudioParamAutoBoost", nameof(StudioEffectParams.AutoBoost)),
        StudioParameterField.Decay => BuildRangeSlider("LightingStudioParamDecay", nameof(StudioEffectParams.Decay), descriptor.Ranges[StudioParameterField.Decay]),
        StudioParameterField.Screen => BuildScreenRow(),
        StudioParameterField.ScreenRect => BuildScreenRectRow(),
        StudioParameterField.ScreenMode => BuildScreenModeRow(),
        StudioParameterField.AudioStyle => BuildAudioStyleRow(),
        StudioParameterField.ReactiveStyle => BuildReactiveStyleRow(),
        StudioParameterField.Preset => BuildPresetRow(),
        StudioParameterField.Blur => BuildRangeSlider("LightingStudioParamBlur", nameof(StudioEffectParams.Blur), descriptor.Ranges[StudioParameterField.Blur], new RoundedIntConverter()),
        StudioParameterField.MediaSrc => BuildMediaSourceRow(),
        StudioParameterField.GenerateConfig => BuildGenerateConfigRow(),
        _ => null,
    };

    private FrameworkElement BuildColorRow(string labelKey, bool secondary)
    {
        var swatches = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
        foreach (var (hex, tooltipKey) in Palette)
        {
            var swatch = new Button
            {
                Width = 24,
                Height = 24,
                MinWidth = 24,
                MinHeight = 24,
                Padding = new Thickness(0),
                CornerRadius = new CornerRadius(4),
                BorderThickness = new Thickness(0),
                Background = ToBrush(hex),
            };
            var label = AppStrings.Text(tooltipKey);
            AutomationProperties.SetName(swatch, label);
            ToolTipService.SetToolTip(swatch, label);
            swatch.Click += (_, _) => SetColor(hex, secondary);
            swatches.Children.Add(swatch);
        }

        if (_parameters is not { } parameters)
        {
            return Rowed(labelKey, swatches);
        }

        var custom = new Button
        {
            Content = new FontIcon { Glyph = "\uE790", FontSize = 14 },
            Width = 28,
            Height = 28,
            MinWidth = 28,
            MinHeight = 28,
            Padding = new Thickness(0),
        };
        var flyout = new Flyout { Placement = FlyoutPlacementMode.Top };
        custom.Click += (_, _) =>
        {
            flyout.Content = BuildColorEditor(secondary ? parameters.Secondary : parameters.Primary,
                color => SetColor(color.ToHex(), secondary));
            flyout.ShowAt(custom);
        };
        AutomationProperties.SetAutomationId(custom,
            secondary ? "StudioSecondaryCustomColor" : "StudioPrimaryCustomColor");
        var customLabel = AppStrings.Text("LightingStudioCustomColor");
        AutomationProperties.SetName(custom, customLabel);
        ToolTipService.SetToolTip(custom, customLabel);
        var content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        swatches.VerticalAlignment = VerticalAlignment.Center;
        content.Children.Add(swatches);
        content.Children.Add(custom);
        return Rowed(labelKey, content);
    }

    private FrameworkElement BuildPaletteRow()
    {
        var row = new StackPanel { Spacing = 3 };
        if (_parameters is null) return row;

        var strip = new VariableSizedWrapGrid { Orientation = Orientation.Horizontal, ItemWidth = 28, ItemHeight = 28 };
        var stops = _parameters.ColorStops;
        for (var index = 0; index < stops.Count; index++)
        {
            var stopIndex = index;
            var swatch = new Button
            {
                Width = 24,
                Height = 24,
                MinWidth = 24,
                MinHeight = 24,
                Padding = new Thickness(0),
                CornerRadius = new CornerRadius(4),
                BorderThickness = new Thickness(0),
                Background = ToBrush(stops[index].Color),
            };
            swatch.Flyout = new Flyout
            {
                Placement = FlyoutPlacementMode.Left,
                Content = BuildColorEditor(stops[index].Color, color =>
                {
                    if (stopIndex >= _parameters.ColorStops.Count) return;
                    _parameters.ColorStops[stopIndex] = new StudioColorStop(
                        _parameters.ColorStops[stopIndex].Stop, color);
                    _parameters.ColorStopsCustom = true;
                    swatch.Background = ToBrush(color);
                    RaiseChanged();
                }),
            };
            strip.Children.Add(swatch);
        }

        if (stops.Count < 10)
        {
            var add = new Button { Content = "+", Width = 24, Height = 24, MinWidth = 24, MinHeight = 24, Padding = new Thickness(0) };
            add.Click += (_, _) =>
            {
                var color = _parameters.ColorStops.Count == 0
                    ? _parameters.Primary
                    : _parameters.ColorStops[^1].Color;
                _parameters.ColorStops.Add(new StudioColorStop(100, color));
                _parameters.ColorStopsCustom = true;
                RaiseChanged();
                Refresh();
            };
            strip.Children.Add(add);
        }

        if (stops.Count > 1)
        {
            var remove = new Button { Content = "-", Width = 24, Height = 24, MinWidth = 24, MinHeight = 24, Padding = new Thickness(0) };
            remove.Click += (_, _) =>
            {
                _parameters.ColorStops.RemoveAt(_parameters.ColorStops.Count - 1);
                _parameters.ColorStopsCustom = true;
                RaiseChanged();
                Refresh();
            };
            strip.Children.Add(remove);
        }

        var reset = new Button
        {
            Content = new FontIcon { Glyph = "\uE72C", FontSize = 12 },
            Width = 24,
            Height = 24,
            MinWidth = 24,
            MinHeight = 24,
            Padding = new Thickness(0),
            HorizontalAlignment = HorizontalAlignment.Right,
        };
        AutomationProperties.SetName(reset, AppStrings.Text("LightingStudioResetPalette"));
        ToolTipService.SetToolTip(reset, AppStrings.Text("LightingStudioResetPalette"));
        reset.Click += (_, _) =>
        {
            var defaults = StudioEffectCatalog.CreateDefault(_parameters.Effect);
            _parameters.ColorStops.Clear();
            _parameters.ColorStops.AddRange(defaults.ColorStops);
            _parameters.ColorStopsCustom = defaults.ColorStopsCustom;
            RaiseChanged();
            Refresh();
        };
        var header = new Grid();
        header.Children.Add(CreateLabel(AppStrings.Text("LightingStudioParamColorStops")));
        header.Children.Add(reset);
        row.Children.Add(header);
        row.Children.Add(strip);
        return row;
    }

    private FrameworkElement BuildToggle(string labelKey, string path, IValueConverter? converter = null)
    {
        var toggle = new CheckBox { Content = AppStrings.Text(labelKey), VerticalAlignment = VerticalAlignment.Bottom };
        Bind(toggle, ToggleButton.IsCheckedProperty, path, converter);
        toggle.Click += (_, _) => RaiseChanged();
        return toggle;
    }

    private FrameworkElement BuildDurationRow(StudioEffectDescriptor descriptor)
    {
        var values = descriptor.Effect switch
        {
            StudioEffectKind.Breathing => new[] { 28_000, 14_000, 6_000 },
            StudioEffectKind.Reactive => new[] { 2_000, 1_500, 500 },
            StudioEffectKind.Starlight => new[] { 3_000, 1_700, 500 },
            _ => null,
        };
        if (values is not null)
        {
            return Rowed("LightingStudioParamDuration", CreateDurationCombo(values));
        }

        return BuildRangeSlider(
            "LightingStudioParamDuration",
            nameof(StudioEffectParams.DurationMs),
            descriptor.Ranges[StudioParameterField.Duration],
            new RoundedIntConverter(),
            step: 1000);
    }

    private ComboBox CreateDurationCombo(IReadOnlyList<int> values)
    {
        var options = values
            .Select(value => new KeyValuePair<int, string>(value, FormatSeconds(value)))
            .ToList();
        if (_parameters is { } parameters && !values.Contains(parameters.DurationMs))
        {
            options.Add(new KeyValuePair<int, string>(parameters.DurationMs, FormatSeconds(parameters.DurationMs)));
        }

        var combo = new ComboBox
        {
            ItemsSource = options,
            DisplayMemberPath = "Value",
            SelectedValuePath = "Key",
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        Bind(combo, Selector.SelectedValueProperty, nameof(StudioEffectParams.DurationMs));
        combo.SelectionChanged += (_, _) => RaiseChanged();
        return combo;
    }

    private FrameworkElement BuildPauseRow()
    {
        var slider = new Slider
        {
            Minimum = 0,
            Maximum = 60,
            StepFrequency = 1,
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        Bind(slider, RangeBase.ValueProperty, nameof(StudioEffectParams.PauseMs), new PauseSecondsConverter());
        slider.ValueChanged += (_, _) => RaiseChanged();
        return Rowed("LightingStudioParamPause", slider);
    }

    private FrameworkElement BuildCyclesRow()
    {
        var box = new NumberBox
        {
            Minimum = -1,
            Maximum = 100,
            SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Hidden,
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        Bind(box, NumberBox.ValueProperty, nameof(StudioEffectParams.Cycles), new RoundedIntConverter());
        box.ValueChanged += (_, _) => RaiseChanged();
        return Rowed("LightingStudioParamCycles", box);
    }

    private FrameworkElement BuildPlaybackRow<T>(
        string labelKey,
        T value,
        Action<T> setValue) where T : struct, Enum
    {
        var combo = CreateEnumPicker(value, setValue);
        combo.SelectionChanged += (_, _) => RaiseChanged();
        return Rowed(labelKey, combo);
    }

    private static ComboBox CreateEnumPicker<T>(T selected, Action<T> changed)
        where T : struct, Enum
    {
        var values = Enum.GetValues<T>();
        var combo = new ComboBox
        {
            ItemsSource = values
                .Select(item => AppStrings.Text($"LightingStudio{typeof(T).Name}{item}"))
                .ToArray(),
            SelectedIndex = Array.IndexOf(values, selected),
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        combo.SelectionChanged += (_, _) =>
        {
            if (combo.SelectedIndex >= 0 && combo.SelectedIndex < values.Length)
            {
                changed(values[combo.SelectedIndex]);
            }
        };
        return combo;
    }

    private FrameworkElement BuildScreenRow()
    {
        var options = new List<KeyValuePair<string, string>>
        {
            new("full", AppStrings.Text("LightingStudioScreenFull")),
            new("left", AppStrings.Text("LightingStudioScreenLeft")),
            new("top", AppStrings.Text("LightingStudioScreenTop")),
            new("right", AppStrings.Text("LightingStudioScreenRight")),
            new("bottom", AppStrings.Text("LightingStudioScreenBottom")),
            new("custom", AppStrings.Text("LightingStudioScreenCustom")),
        };
        var combo = new ComboBox
        {
            ItemsSource = options,
            DisplayMemberPath = "Value",
            SelectedValuePath = "Key",
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        Bind(combo, Selector.SelectedValueProperty, nameof(StudioEffectParams.Screen));
        combo.SelectionChanged += (_, _) => RaiseChanged();
        return Rowed("LightingStudioParamScreen", combo);
    }

    private FrameworkElement BuildCenterPointRow()
    {
        var row = new StackPanel { Spacing = 3 };
        row.Children.Add(CreateLabel(AppStrings.Text("LightingStudioParamCenterPoint")));
        if (_parameters is null) return row;

        var wheel = _parameters.Effect == StudioEffectKind.Wheel;
        var center = StudioEffectParams.WheelCenterMaximum / 2;
        var maximum = wheel ? StudioEffectParams.WheelCenterMaximum : 10_000d;
        var step = wheel ? 1d : 40d;
        var first = CenterBox(
            AppStrings.Text(wheel ? "LightingStudioParamCenterRow" : "LightingStudioParamCenterX"),
            wheel ? Effective(_parameters.CenterRow, center) : _parameters.CenterPointX,
            maximum,
            step);
        var second = CenterBox(
            AppStrings.Text(wheel ? "LightingStudioParamCenterCol" : "LightingStudioParamCenterY"),
            wheel ? Effective(_parameters.CenterCol, center) : _parameters.CenterPointY,
            maximum,
            step);

        void Apply()
        {
            if (_parameters is null || double.IsNaN(first.Value) || double.IsNaN(second.Value)) return;
            if (wheel)
            {
                _parameters.CenterRow = (int)Math.Round(Math.Clamp(first.Value, 0, maximum));
                _parameters.CenterCol = (int)Math.Round(Math.Clamp(second.Value, 0, maximum));
            }
            else
            {
                _parameters.CenterPointX = Math.Clamp(first.Value, 0, maximum);
                _parameters.CenterPointY = Math.Clamp(second.Value, 0, maximum);
            }

            RaiseChanged();
        }

        first.ValueChanged += (_, _) => Apply();
        second.ValueChanged += (_, _) => Apply();

        var grid = new Grid { ColumnSpacing = 4 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.Children.Add(first);
        Grid.SetColumn(second, 1);
        grid.Children.Add(second);
        var reset = new Button
        {
            Content = new FontIcon { Glyph = "\uE72C", FontSize = 12 },
            Width = 28,
            Height = 32,
            MinWidth = 28,
            Padding = new Thickness(0),
            VerticalAlignment = VerticalAlignment.Bottom,
        };
        AutomationProperties.SetName(reset, AppStrings.Text("LightingStudioParamCenterPointReset"));
        ToolTipService.SetToolTip(reset, AppStrings.Text("LightingStudioParamCenterPointReset"));
        reset.Click += (_, _) =>
        {
            first.Value = wheel ? center : 5_000;
            second.Value = wheel ? center : 5_000;
        };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(reset, 2);
        grid.Children.Add(reset);
        row.Children.Add(grid);
        return row;
    }

    private static double Effective(int value, int fallback) => value < 0 ? fallback : value;

    private static NumberBox CenterBox(string header, double value, double maximum, double step)
    {
        var box = new NumberBox
        {
            Header = CreateLabel(header),
            Minimum = 0,
            Maximum = maximum,
            SmallChange = step,
            SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Hidden,
            Value = value,
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        AutomationProperties.SetName(box, header);
        return box;
    }

    private FrameworkElement BuildRangeSlider(
        string labelKey,
        string path,
        StudioParameterRange range,
        IValueConverter? converter = null,
        double? step = null)
    {
        var slider = new Slider
        {
            Minimum = range.Minimum,
            Maximum = range.Maximum,
            StepFrequency = step ?? range.Step,
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        Bind(slider, RangeBase.ValueProperty, path, converter);
        slider.ValueChanged += (_, _) => RaiseChanged();
        return Rowed(labelKey, slider);
    }

    private void Bind(
        FrameworkElement target,
        DependencyProperty property,
        string path,
        IValueConverter? converter = null,
        UpdateSourceTrigger trigger = UpdateSourceTrigger.Default)
    {
        if (_parameters is null) return;

        var binding = new Binding
        {
            Path = new PropertyPath(path),
            Source = _parameters,
            Mode = BindingMode.TwoWay,
            UpdateSourceTrigger = trigger,
        };
        if (converter is not null)
        {
            binding.Converter = converter;
        }

        target.SetBinding(property, binding);
    }

    private void SetColor(string hex, bool secondary)
    {
        if (_parameters is null) return;
        var color = StudioRgb.FromHex(hex);
        if (secondary)
        {
            _parameters.Secondary = color;
        }
        else
        {
            _parameters.Primary = color;
        }

        RaiseChanged();
    }

    private void RaiseChanged() => Changed?.Invoke(this, EventArgs.Empty);

    private static string FormatSeconds(int milliseconds) =>
        AppStrings.FormatText("LightingStudioSeconds", milliseconds / 1000d);

    private static StackPanel Rowed(string labelKey, FrameworkElement control)
    {
        var label = AppStrings.Text(labelKey);
        var row = new StackPanel { Spacing = 3 };
        row.Children.Add(CreateLabel(label));
        AutomationProperties.SetName(control, label);
        row.Children.Add(control);
        return row;
    }

    private static TextBlock CreateLabel(string text) => new()
    {
        Text = text,
        FontSize = 12,
        Foreground = MutedBrush,
    };

    private static Brush MutedBrush =>
        (Brush)Application.Current.Resources["MutedBrush"];

    private static SolidColorBrush ToBrush(string hex) => ToBrush(StudioRgb.FromHex(hex));

    private static Color ToColor(StudioRgb color) =>
        Color.FromArgb(255, color.R, color.G, color.B);

    private static SolidColorBrush ToBrush(StudioRgb color) =>
        new(Color.FromArgb(255, color.R, color.G, color.B));

    private sealed class PauseSecondsConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, string language) =>
            value is int milliseconds ? Math.Clamp(milliseconds / 1000d, 0, 60) : 0d;

        public object ConvertBack(object value, Type targetType, object parameter, string language) =>
            value is double seconds ? (int)Math.Round(Math.Clamp(seconds, 0, 60) * 1000) : 0;
    }

    private sealed class SplitConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, string language) =>
            value is double split && split >= 50;

        public object ConvertBack(object value, Type targetType, object parameter, string language) =>
            value is true ? 100d : 0d;
    }

    private sealed class RoundedIntConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, string language) =>
            value is int integer ? (double)integer : 0d;

        public object ConvertBack(object value, Type targetType, object parameter, string language) =>
            value is double number && !double.IsNaN(number) ? (int)Math.Round(number) : 0;
    }
}
