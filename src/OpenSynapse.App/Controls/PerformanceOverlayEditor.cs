using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using OpenSynapse.App.ViewModels;
using OpenSynapse.Core.Storage;

namespace OpenSynapse.App.Controls;

internal sealed class PerformanceOverlayEditor : UserControl
{
    private readonly Dictionary<PerformanceOverlayMetric, CheckBox> _metrics = [];
    private readonly Dictionary<string, (string Name, CheckBox Choice)> _batteries = new(StringComparer.OrdinalIgnoreCase);
    private readonly ComboBox _preset = new() { HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly ComboBox _layout = new() { HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly CheckBox _graph = new();
    private readonly Slider _scale = new()
    {
        Minimum = PerformanceOverlaySettings.MinimumScale, Maximum = PerformanceOverlaySettings.MaximumScale,
        StepFrequency = 5, TickFrequency = 10, IsThumbToolTipEnabled = true,
    };
    private readonly TextBlock _scaleLabel = new();
    private readonly Slider _transparency = new()
    {
        Minimum = 0, Maximum = 100, StepFrequency = 1, TickFrequency = 10, IsThumbToolTipEnabled = true,
    };
    private readonly TextBlock _transparencyLabel = new();
    private readonly CheckBox _textColorChoice = new();
    private readonly ColorPicker _textColorPicker = new()
    {
        Width = 280, HorizontalAlignment = HorizontalAlignment.Left,
        IsAlphaEnabled = false, IsColorChannelTextInputVisible = false,
        IsHexInputVisible = true, IsMoreButtonVisible = false,
    };
    private readonly TextBlock _error = new() { TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed };
    private readonly PerformanceOverlayCard _preview = new();
    private readonly Viewbox _previewScale = new() { Stretch = Stretch.Uniform, HorizontalAlignment = HorizontalAlignment.Left };
    private bool _updating;

    internal PerformanceOverlaySettings Options { get; private set; }
    internal event Action<PerformanceOverlaySettings>? OptionsChanged;

    internal PerformanceOverlayEditor(MainViewModel model, PerformanceOverlaySettings options)
    {
        Options = options;
        _preview.Initialize(model, options);
        _previewScale.Child = _preview;
        var content = new StackPanel { Spacing = 10, Width = 544 };
        content.Children.Add(Text("PerformanceOverlayCustomizeDescription"));
        _preset.Items.Add(AppStrings.Text("PerformanceOverlayPresetCustom"));
        _preset.Items.Add(AppStrings.Text("PerformanceOverlayPresetCompact"));
        _preset.Items.Add(AppStrings.Text("PerformanceOverlayPresetDetailed"));
        AutomationProperties.SetAutomationId(_preset, "OverlayPreset");
        AutomationProperties.SetName(_preset, AppStrings.Text("PerformanceOverlayPresetLabel"));
        _preset.Header = AppStrings.Text("PerformanceOverlayPresetLabel");
        _preset.SelectionChanged += (_, _) =>
        {
            if (_updating || _preset.SelectedIndex <= 0) return;
            var preset = PerformanceOverlaySettings.Preset(_preset.SelectedIndex == 2);
            SetOptions(Options with { Metrics = preset.Metrics, ShowGraph = preset.ShowGraph });
            OptionsChanged?.Invoke(Options);
        };
        content.Children.Add(_preset);
        _layout.Items.Add(AppStrings.Text("PerformanceOverlayLayoutCompactGrid"));
        _layout.Items.Add(AppStrings.Text("PerformanceOverlayLayoutHorizontalLongBar"));
        _layout.Header = AppStrings.Text("PerformanceOverlayLayoutLabel");
        AutomationProperties.SetAutomationId(_layout, "OverlayLayout");
        AutomationProperties.SetName(_layout, AppStrings.Text("PerformanceOverlayLayoutLabel"));
        _layout.SelectionChanged += ChoiceChanged;
        content.Children.Add(_layout);
        var grid = new Grid { ColumnSpacing = 12, RowSpacing = 2 };
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        var items = new[] { PerformanceOverlayMetric.PerformanceMode }
            .Concat(PerformanceOverlayCard.MetricBindings.Select(item => item.Metric));
        var index = 0;
        foreach (var metric in items)
        {
            if (index % 2 == 0) grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var choice = new CheckBox { Content = AppStrings.Text("PerformanceOverlayMetric" + metric) };
            AutomationProperties.SetAutomationId(choice, "OverlayChoose" + metric);
            choice.Checked += ChoiceChanged;
            choice.Unchecked += ChoiceChanged;
            Grid.SetRow(choice, index / 2);
            Grid.SetColumn(choice, index % 2);
            grid.Children.Add(choice);
            _metrics.Add(metric, choice);
            index++;
        }
        content.Children.Add(grid);
        _graph.Content = AppStrings.Text("PerformanceOverlayShowGraph");
        AutomationProperties.SetAutomationId(_graph, "OverlayShowGraph");
        _graph.Checked += ChoiceChanged;
        _graph.Unchecked += ChoiceChanged;
        content.Children.Add(_graph);
        content.Children.Add(Text("PerformanceOverlayBatteryLabel", 16));
        var choices = new StackPanel { Spacing = 2 };
        var connected = model.Tray.ConnectedBatteries.ToDictionary(item => item.Key, StringComparer.OrdinalIgnoreCase);
        var saved = options.Batteries.ToDictionary(item => item.Key, StringComparer.OrdinalIgnoreCase);
        foreach (var key in saved.Keys.Concat(connected.Keys).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var name = connected.TryGetValue(key, out var battery) ? battery.Name : saved[key].Name;
            var caption = battery is null
                ? $"{name} · {AppStrings.Text("PerformanceOverlayBatteryOffline")}" : name;
            var choice = new CheckBox
            {
                Content = new TextBlock { Text = caption, TextWrapping = TextWrapping.Wrap },
                HorizontalAlignment = HorizontalAlignment.Stretch,
            };
            AutomationProperties.SetAutomationId(choice, "OverlayChooseBattery:" + key);
            choice.Checked += ChoiceChanged;
            choice.Unchecked += ChoiceChanged;
            choices.Children.Add(choice);
            _batteries.Add(key, (name, choice));
        }
        if (_batteries.Count == 0) choices.Children.Add(Text("PerformanceOverlayNoBatteries"));
        content.Children.Add(new ScrollViewer { Content = choices, MaxHeight = 120, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled });
        content.Children.Add(_scaleLabel);
        AutomationProperties.SetAutomationId(_scale, "OverlayScale");
        AutomationProperties.SetName(_scale, AppStrings.Text("PerformanceOverlayScale"));
        _scale.ValueChanged += ScaleChanged;
        content.Children.Add(_scale);
        content.Children.Add(_transparencyLabel);
        AutomationProperties.SetAutomationId(_transparency, "OverlayBackgroundTransparency");
        AutomationProperties.SetName(_transparency, AppStrings.Text("PerformanceOverlayBackgroundTransparency"));
        _transparency.ValueChanged += ScaleChanged;
        content.Children.Add(_transparency);
        _textColorChoice.Content = Text("PerformanceOverlayCustomTextColor");
        AutomationProperties.SetAutomationId(_textColorChoice, "OverlayCustomTextColor");
        _textColorChoice.Checked += ChoiceChanged;
        _textColorChoice.Unchecked += ChoiceChanged;
        content.Children.Add(_textColorChoice);
        _textColorPicker.ColorChanged += TextColorChanged;
        content.Children.Add(_textColorPicker);
        content.Children.Add(Text("PerformanceOverlayPreview", 16));
        content.Children.Add(new ScrollViewer
        {
            Content = _previewScale, MaxHeight = 250, HorizontalScrollMode = ScrollMode.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
        });
        _error.Foreground = (Brush)Application.Current.Resources["WarningBrush"];
        AutomationProperties.SetLiveSetting(_error, AutomationLiveSetting.Polite);
        content.Children.Add(_error);
        Content = new ScrollViewer
        {
            Content = content, MaxHeight = 600, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
        };
        SetOptions(options);
        Unloaded += (_, _) => _preview.Stop();
    }

    private static TextBlock Text(string key, double size = 14) => new()
    {
        Text = AppStrings.Text(key), FontSize = size, TextWrapping = TextWrapping.Wrap,
    };

    private void SetOptions(PerformanceOverlaySettings options)
    {
        _updating = true;
        Options = options;
        foreach (var (metric, choice) in _metrics) choice.IsChecked = options.Shows(metric);
        foreach (var (key, item) in _batteries)
            item.Choice.IsChecked = options.Batteries.Any(battery => StringComparer.OrdinalIgnoreCase.Equals(battery.Key, key));
        _graph.IsChecked = options.ShowGraph;
        _layout.SelectedIndex = (int)options.Layout;
        _scale.Value = options.ScalePercent;
        _transparency.Value = options.BackgroundTransparencyPercent;
        var hasTextColor = PerformanceOverlaySettings.TryGetTextColor(options.TextColor, out var red, out var green, out var blue);
        var textColor = global::Windows.UI.Color.FromArgb(0xFF, red, green, blue);
        _textColorChoice.IsChecked = hasTextColor;
        _textColorPicker.Color = hasTextColor ? textColor : Microsoft.UI.Colors.White;
        _textColorPicker.IsEnabled = hasTextColor;
        UpdatePreset();
        _updating = false;
        UpdatePreview();
    }

    private void ChoiceChanged(object sender, RoutedEventArgs args) => Changed();
    private void ScaleChanged(object sender, RangeBaseValueChangedEventArgs args) => Changed();
    private void TextColorChanged(ColorPicker sender, ColorChangedEventArgs args) => Changed();

    private void Changed()
    {
        if (_updating) return;
        var metrics = PerformanceOverlayMetric.None;
        foreach (var (metric, choice) in _metrics) if (choice.IsChecked == true) metrics |= metric;
        Options = Options with
        {
            Metrics = metrics, Layout = (PerformanceOverlayLayout)Math.Max(0, _layout.SelectedIndex),
            ShowGraph = _graph.IsChecked == true, ScalePercent = (int)Math.Round(_scale.Value),
            BackgroundTransparencyPercent = (int)Math.Round(_transparency.Value),
            TextColor = _textColorChoice.IsChecked == true ? ToHex(_textColorPicker.Color) : null,
            Batteries = _batteries.Where(item => item.Value.Choice.IsChecked == true)
                .Select(item => new PerformanceOverlayBatteryPreference(item.Key, item.Value.Name)).ToList(),
        };
        _updating = true;
        UpdatePreset();
        _updating = false;
        _error.Visibility = Visibility.Collapsed;
        UpdatePreview();
        OptionsChanged?.Invoke(Options);
    }

    private void UpdatePreview()
    {
        _scaleLabel.Text = AppStrings.FormatText("PerformanceOverlayScalePercent", Options.ScalePercent);
        _transparencyLabel.Text = AppStrings.FormatText("PerformanceOverlayBackgroundTransparencyPercent", Options.BackgroundTransparencyPercent);
        _textColorChoice.IsEnabled = true;
        _textColorPicker.IsEnabled = _textColorChoice.IsChecked == true;
        _preview.UpdateOptions(Options);
        var width = PerformanceOverlayCard.CardWidthFor(Options);
        _preview.Measure(new global::Windows.Foundation.Size(width, double.PositiveInfinity));
        _previewScale.Width = width * Options.ScalePercent / 100d;
        _previewScale.Height = Math.Ceiling(_preview.DesiredSize.Height * Options.ScalePercent / 100d);
    }

    private void UpdatePreset() => _preset.SelectedIndex =
        Options.Metrics == PerformanceOverlayMetric.All && Options.ShowGraph ? 2 :
        Options.Metrics == PerformanceOverlaySettings.Preset(false).Metrics && !Options.ShowGraph ? 1 : 0;

    private static string ToHex(global::Windows.UI.Color color) => $"#{color.R:X2}{color.G:X2}{color.B:X2}";

    internal void ShowError(string text)
    {
        _error.Text = text;
        _error.Visibility = Visibility.Visible;
    }
}
