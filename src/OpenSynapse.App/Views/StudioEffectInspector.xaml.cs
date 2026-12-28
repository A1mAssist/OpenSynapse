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
    private readonly List<Action> _updateRows = [];
    private (StudioEffectKind Effect, string Language, int Stops)? _layout;
    private int _rowVersion;
    private bool _refreshing;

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
            _layout = null;
            Refresh();
        }
    }

    public event EventHandler? Changed;

    public event EventHandler<StudioPresetEditRequest>? EditPresetRequested;

    public void Refresh()
    {
        if (Rows is null) return;
        _refreshing = true;
        try
        {
            if (_parameters is not { } parameters)
            {
                ClearRows();
                return;
            }

            var layout = (parameters.Effect, AppLanguageSettings.Effective, parameters.ColorStops.Count);
            // Capture, media history and the external preset library aren't described by the effect alone.
            if (_layout != layout || parameters.Effect is StudioEffectKind.Ambient or StudioEffectKind.ChromaGenerate or
                StudioEffectKind.ChromaFile or StudioEffectKind.Preset)
            {
                ClearRows();
                BuildRows(parameters);
                _layout = layout;
            }
            foreach (var update in _updateRows) update();
        }
        finally { _refreshing = false; }
    }

    private void ClearRows()
    {
        _layout = null;
        _rowVersion++;
        _updateRows.Clear();
        CloseColorEditor();
        Rows.Children.Clear();
    }

    private bool CanEdit(int version) => !_refreshing && version == _rowVersion &&
        _layout is { } layout && _parameters is { } parameters &&
        parameters.Effect == layout.Effect && parameters.ColorStops.Count == layout.Stops;

    private void BuildRows(StudioEffectParams parameters)
    {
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
        StudioParameterField.RandomColor => BuildToggle("LightingStudioParamRandomColor",
            p => p.RandomColor, (p, v) => p.RandomColor = v),
        StudioParameterField.Duration => BuildDurationRow(descriptor),
        StudioParameterField.Pause => BuildRangeSlider("LightingStudioParamPause", new(0, 60, 1, 0),
            p => Math.Clamp(p.PauseMs / 1000d, 0, 60), (p, v) => p.PauseMs = Rounded(Math.Clamp(v, 0, 60) * 1000)),
        StudioParameterField.Cycles => BuildCyclesRow(),
        StudioParameterField.PlaybackStart => BuildPlaybackRow(
            "LightingStudioParamPlaybackStart", p => p.PlaybackStart, (p, v) => p.PlaybackStart = v),
        StudioParameterField.PlaybackEnd => BuildPlaybackRow(
            "LightingStudioParamPlaybackEnd", p => p.PlaybackEnd, (p, v) => p.PlaybackEnd = v),
        StudioParameterField.Speed => BuildRangeSlider("LightingStudioParamSpeed", descriptor.Ranges[field],
            p => p.Speed, (p, v) => p.Speed = v),
        StudioParameterField.Width => BuildRangeSlider("LightingStudioParamWidth", descriptor.Ranges[field],
            p => p.Width, (p, v) => p.Width = v),
        StudioParameterField.Angle => BuildRangeSlider("LightingStudioParamAngle", descriptor.Ranges[field],
            p => p.Angle, (p, v) => p.Angle = Rounded(v)),
        StudioParameterField.Split => BuildToggle("LightingStudioParamSplit", p => p.Split >= 50, (p, v) => p.Split = v ? 100 : 0),
        StudioParameterField.CenterPoint => BuildCenterPointRow(),
        StudioParameterField.Counterclockwise => BuildToggle("LightingStudioParamCounterclockwise",
            p => p.Counterclockwise, (p, v) => p.Counterclockwise = v),
        StudioParameterField.Density => BuildRangeSlider("LightingStudioParamDensity", descriptor.Ranges[field],
            p => p.Density, (p, v) => p.Density = v),
        StudioParameterField.Seed => BuildRangeSlider("LightingStudioParamSeed", descriptor.Ranges[field],
            p => p.FireSeed, (p, v) => p.FireSeed = Rounded(v)),
        StudioParameterField.Rate => BuildRangeSlider("LightingStudioParamRate", descriptor.Ranges[field],
            p => p.FireRate, (p, v) => p.FireRate = Rounded(v)),
        StudioParameterField.Boost => BuildRangeSlider("LightingStudioParamBoost", descriptor.Ranges[field],
            p => p.Boost, (p, v) => p.Boost = v),
        StudioParameterField.AutoBoost => BuildToggle("LightingStudioParamAutoBoost", p => p.AutoBoost, (p, v) => p.AutoBoost = v),
        StudioParameterField.Decay => BuildRangeSlider("LightingStudioParamDecay", descriptor.Ranges[field],
            p => p.Decay, (p, v) => p.Decay = v),
        StudioParameterField.Screen => BuildScreenRow(),
        StudioParameterField.ScreenRect => BuildScreenRectRow(),
        StudioParameterField.ScreenMode => BuildScreenModeRow(),
        StudioParameterField.AudioStyle => BuildAudioStyleRow(),
        StudioParameterField.ReactiveStyle => BuildReactiveStyleRow(),
        StudioParameterField.Preset => BuildPresetRow(),
        StudioParameterField.Blur => BuildRangeSlider("LightingStudioParamBlur", descriptor.Ranges[field],
            p => p.Blur, (p, v) => p.Blur = Rounded(v)),
        StudioParameterField.MediaSrc => BuildMediaSourceRow(),
        StudioParameterField.GenerateConfig => BuildGenerateConfigRow(),
        _ => null,
    };

    private static Button ColorSwatch(Brush brush) => new()
    {
        Width = 24, Height = 24, MinWidth = 24, MinHeight = 24,
        Padding = new Thickness(0), CornerRadius = new CornerRadius(4), BorderThickness = new Thickness(0),
        Background = brush,
    };

    private FrameworkElement BuildColorRow(string labelKey, bool secondary)
    {
        var parameters = _parameters!;
        var version = _rowVersion;
        void SetColor(StudioRgb color)
        {
            if (secondary) parameters.Secondary = color;
            else parameters.Primary = color;
            RaiseChanged();
        }

        var swatches = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
        foreach (var (hex, tooltipKey) in Palette)
        {
            var color = StudioRgb.FromHex(hex);
            var swatch = ColorSwatch(ToBrush(color));
            var label = AppStrings.Text(tooltipKey);
            AutomationProperties.SetName(swatch, label);
            ToolTipService.SetToolTip(swatch, label);
            swatch.Click += (_, _) => { if (CanEdit(version)) SetColor(color); };
            swatches.Children.Add(swatch);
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
        BindColorEditor(custom, FlyoutPlacementMode.Top,
            () => secondary ? parameters.Secondary : parameters.Primary, SetColor);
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
        if (_parameters is not { } parameters) return row;

        var version = _rowVersion;
        var strip = new VariableSizedWrapGrid { Orientation = Orientation.Horizontal, ItemWidth = 28, ItemHeight = 28 };
        var stops = parameters.ColorStops;
        for (var index = 0; index < stops.Count; index++)
        {
            var stopIndex = index;
            var brush = ToBrush(stops[index].Color);
            var swatch = ColorSwatch(brush);
            BindColorEditor(swatch, FlyoutPlacementMode.Left, () => stops[stopIndex].Color, color =>
            {
                stops[stopIndex] = stops[stopIndex] with { Color = color };
                parameters.ColorStopsCustom = true;
                RaiseChanged();
            }, brush);
            strip.Children.Add(swatch);
        }

        if (stops.Count < 10)
        {
            var add = new Button { Content = "+", Width = 24, Height = 24, MinWidth = 24, MinHeight = 24, Padding = new Thickness(0) };
            add.Click += (_, _) =>
            {
                if (!CanEdit(version) || stops.Count >= 10) return;
                var color = stops.Count == 0 ? parameters.Primary : stops[^1].Color;
                stops.Add(new StudioColorStop(100, color));
                parameters.ColorStopsCustom = true;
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
                if (!CanEdit(version) || stops.Count <= 1) return;
                stops.RemoveAt(stops.Count - 1);
                parameters.ColorStopsCustom = true;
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
            if (!CanEdit(version)) return;
            CloseColorEditor();
            var defaults = StudioEffectCatalog.CreateDefault(parameters.Effect);
            stops.Clear();
            stops.AddRange(defaults.ColorStops);
            parameters.ColorStopsCustom = defaults.ColorStopsCustom;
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

    private static int Rounded(double value) => double.IsNaN(value) ? 0 : (int)Math.Round(value);

    // StudioEffectParams doesn't notify. Only cross into WinUI when the displayed value changes.
    private Action<T> BindValue<T>(Func<StudioEffectParams, T> read, Action<StudioEffectParams, T> write, Action<T> display)
    {
        var parameters = _parameters!;
        var version = _rowVersion;
        var displayed = read(parameters);
        display(displayed);
        _updateRows.Add(() =>
        {
            var next = read(parameters);
            if (EqualityComparer<T>.Default.Equals(displayed, next)) return;
            display(next);
            displayed = next;
        });
        return value =>
        {
            if (!CanEdit(version) || EqualityComparer<T>.Default.Equals(displayed, value)) return;
            displayed = value;
            write(parameters, value);
            RaiseChanged();
        };
    }

    private FrameworkElement BuildToggle(string labelKey, Func<StudioEffectParams, bool> read, Action<StudioEffectParams, bool> write)
    {
        var toggle = new CheckBox { Content = AppStrings.Text(labelKey), VerticalAlignment = VerticalAlignment.Bottom };
        var edit = BindValue(read, write, value => toggle.IsChecked = value);
        toggle.Checked += (_, _) => edit(true);
        toggle.Unchecked += (_, _) => edit(false);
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
            descriptor.Ranges[StudioParameterField.Duration],
            p => p.DurationMs, (p, v) => p.DurationMs = Rounded(v),
            step: 1000);
    }

    private ComboBox CreateDurationCombo(IReadOnlyList<int> values)
    {
        var combo = new ComboBox
        {
            DisplayMemberPath = "Value",
            SelectedValuePath = "Key",
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        var edit = BindValue(p => p.DurationMs, (p, v) => p.DurationMs = v, duration =>
        {
            var options = values.Select(value => new KeyValuePair<int, string>(value, FormatSeconds(value))).ToList();
            if (!values.Contains(duration)) options.Add(new(duration, FormatSeconds(duration)));
            combo.ItemsSource = options;
            combo.SelectedValue = duration;
        });
        combo.SelectionChanged += (_, _) => { if (combo.SelectedValue is int value) edit(value); };
        return combo;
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
        var edit = BindValue(p => (double)p.Cycles, (p, v) => p.Cycles = Rounded(v), value => box.Value = value);
        box.ValueChanged += (_, args) => edit(args.NewValue);
        return Rowed("LightingStudioParamCycles", box);
    }

    private FrameworkElement BuildPlaybackRow<T>(
        string labelKey,
        Func<StudioEffectParams, T> read,
        Action<StudioEffectParams, T> write) where T : struct, Enum
    {
        var parameters = _parameters!;
        return Rowed(labelKey, CreateEnumPicker(() => read(parameters), value =>
        {
            write(parameters, value);
            RaiseChanged();
        }));
    }

    private ComboBox CreateEnumPicker<T>(Func<T> read, Action<T> changed) where T : struct, Enum
    {
        var version = _rowVersion;
        var values = Enum.GetValues<T>();
        var combo = new ComboBox
        {
            ItemsSource = values.Select(item => AppStrings.Text($"LightingStudio{typeof(T).Name}{item}")).ToArray(),
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        _updateRows.Add(() =>
        {
            var index = Array.IndexOf(values, read());
            if (combo.SelectedIndex != index) combo.SelectedIndex = index;
        });
        combo.SelectionChanged += (_, _) =>
        {
            if (CanEdit(version) && combo.SelectedIndex >= 0 && combo.SelectedIndex < values.Length)
                changed(values[combo.SelectedIndex]);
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
        if (_parameters is not { } parameters) return row;

        var version = _rowVersion;
        var wheel = parameters.Effect == StudioEffectKind.Wheel;
        var center = StudioEffectParams.WheelCenterMaximum / 2;
        var maximum = wheel ? StudioEffectParams.WheelCenterMaximum : 10_000d;
        var step = wheel ? 1d : 40d;
        var first = CenterBox(AppStrings.Text(wheel ? "LightingStudioParamCenterRow" : "LightingStudioParamCenterX"),
            maximum, step);
        var second = CenterBox(AppStrings.Text(wheel ? "LightingStudioParamCenterCol" : "LightingStudioParamCenterY"),
            maximum, step);
        _updateRows.Add(() =>
        {
            var a = wheel ? Effective(parameters.CenterRow, center) : parameters.CenterPointX;
            var b = wheel ? Effective(parameters.CenterCol, center) : parameters.CenterPointY;
            if (first.Value != a) first.Value = a;
            if (second.Value != b) second.Value = b;
        });

        void Apply()
        {
            if (!CanEdit(version) || double.IsNaN(first.Value) || double.IsNaN(second.Value)) return;
            if (wheel)
            {
                parameters.CenterRow = (int)Math.Round(Math.Clamp(first.Value, 0, maximum));
                parameters.CenterCol = (int)Math.Round(Math.Clamp(second.Value, 0, maximum));
            }
            else
            {
                parameters.CenterPointX = Math.Clamp(first.Value, 0, maximum);
                parameters.CenterPointY = Math.Clamp(second.Value, 0, maximum);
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

    private static NumberBox CenterBox(string header, double maximum, double step)
    {
        var box = new NumberBox
        {
            Header = CreateLabel(header),
            Minimum = 0,
            Maximum = maximum,
            SmallChange = step,
            SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Hidden,
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        AutomationProperties.SetName(box, header);
        return box;
    }

    private FrameworkElement BuildRangeSlider(
        string labelKey,
        StudioParameterRange range,
        Func<StudioEffectParams, double> read,
        Action<StudioEffectParams, double> write,
        double? step = null)
    {
        var slider = new Slider
        {
            Minimum = range.Minimum,
            Maximum = range.Maximum,
            StepFrequency = step ?? range.Step,
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        var edit = BindValue(read, write, value => slider.Value = value);
        slider.ValueChanged += (_, args) => edit(args.NewValue);
        return Rowed(labelKey, slider);
    }

    private void Bind(
        FrameworkElement target,
        DependencyProperty property,
        string path,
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
        target.SetBinding(property, binding);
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

    private static Color ToColor(StudioRgb color) =>
        Color.FromArgb(255, color.R, color.G, color.B);

    private static SolidColorBrush ToBrush(StudioRgb color) => new(ToColor(color));
}
