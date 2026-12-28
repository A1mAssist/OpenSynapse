using System.Globalization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Data;
using OpenSynapse.Core.Lighting;
using Windows.Storage.Pickers;

namespace OpenSynapse.App.Views;

public sealed partial class StudioEffectInspector
{
    private static readonly string[] Patterns =
        Enumerable.Range(1, 9).Select(value => value.ToString(CultureInfo.InvariantCulture)).ToArray();

    private FrameworkElement BuildMediaSourceRow()
    {
        var box = new TextBox
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        Bind(box, TextBox.TextProperty, nameof(StudioEffectParams.MediaSrc),
            trigger: UpdateSourceTrigger.PropertyChanged);
        box.TextChanged += (_, _) => RaiseChanged();

        var browse = new Button
        {
            Content = AppStrings.Text("LightingStudioBrowse"),
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        browse.Click += async (_, _) =>
        {
            var parameters = _parameters;
            if (parameters is null ||
                XamlRoot?.ContentIslandEnvironment is not { } environment) return;

            var picker = new FileOpenPicker
            {
                SuggestedStartLocation = PickerLocationId.DocumentsLibrary,
            };
            if (parameters.Effect == StudioEffectKind.ChromaFile)
            {
                picker.FileTypeFilter.Add(".chroma");
            }
            else
            {
                picker.FileTypeFilter.Add("*");
            }
            WinRT.Interop.InitializeWithWindow.Initialize(
                picker,
                Microsoft.UI.Win32Interop.GetWindowFromWindowId(environment.AppWindowId));

            var file = await picker.PickSingleFileAsync();
            if (file is null || string.IsNullOrWhiteSpace(file.Path) ||
                !ReferenceEquals(_parameters, parameters)) return;

            parameters.MediaSrc = file.Path;
            box.Text = file.Path;
        };

        var content = new Grid { ColumnSpacing = 8 };
        content.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        content.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        content.Children.Add(box);
        Grid.SetColumn(browse, 1);
        content.Children.Add(browse);
        return Rowed("LightingStudioParamMediaSrc", content);
    }

    private FrameworkElement BuildGenerateConfigRow()
    {
        var config = Normalize(StudioGenerateConfig.Parse(_parameters?.CurrentConfigJson));
        var panel = new StackPanel { Spacing = 8 };
        var history = StudioGeneratePresets.Read(_parameters?.EffectConfigListJson);
        var selected = history.Count == 0
            ? -1
            : Math.Clamp(_parameters?.CurrentConfigId ?? -1, -1, history.Count - 1);
        var randomize = new Button
        {
            Content = AppStrings.Text("LightingStudioGenerateRandomize"),
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        var previous = new Button
        {
            Content = AppStrings.Text("LightingStudioGeneratePrevious"),
            IsEnabled = selected > 0,
        };
        var next = new Button
        {
            Content = AppStrings.Text("LightingStudioGenerateNext"),
            IsEnabled = selected < history.Count - 1,
        };
        randomize.Click += (_, _) => GenerateRandomPreset();
        previous.Click += (_, _) => StepGeneratePreset(-1);
        next.Click += (_, _) => StepGeneratePreset(1);

        var offsetX = NumberField(AppStrings.Text("LightingStudioGenerateOffsetX"), config.OffsetX, 0, 10, 0.1);
        var offsetY = NumberField(AppStrings.Text("LightingStudioGenerateOffsetY"), config.OffsetY, 0, 10, 0.1);
        var rotation = NumberField(AppStrings.Text("LightingStudioGenerateRotation"), config.Rotation, -180, 180, 1);
        var scaleX = NumberField(AppStrings.Text("LightingStudioGenerateScaleX"), config.ScaleX, 0.1, 10, 0.1);
        var scaleY = NumberField(AppStrings.Text("LightingStudioGenerateScaleY"), config.ScaleY, 0.1, 10, 0.1);

        var mirrorX = Toggle(AppStrings.Text("LightingStudioGenerateMirrorX"), config.MirrorX);
        var mirrorY = Toggle(AppStrings.Text("LightingStudioGenerateMirrorY"), config.MirrorY);
        var flipX = Toggle(AppStrings.Text("LightingStudioGenerateFlipX"), config.FlipX);
        var flipY = Toggle(AppStrings.Text("LightingStudioGenerateFlipY"), config.FlipY);

        var pattern = new ComboBox
        {
            Header = CreateLabel(AppStrings.Text("LightingStudioGeneratePattern")),
            ItemsSource = Patterns,
            SelectedItem = config.Pattern.ToString(CultureInfo.InvariantCulture),
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        var blend = CreateEnumPicker(() => config.Blend, value => Commit(current => current with { Blend = value }));
        blend.Header = CreateLabel(AppStrings.Text("LightingStudioGenerateBlend"));
        AutomationProperties.SetName(pattern, AppStrings.Text("LightingStudioGeneratePattern"));
        AutomationProperties.SetName(blend, AppStrings.Text("LightingStudioGenerateBlend"));
        var spread = NumberField(AppStrings.Text("LightingStudioGenerateSpread"), config.PatternSpread, 1, 50, 0.1);
        var speed = NumberField(AppStrings.Text("LightingStudioGenerateSpeed"), config.PatternSpeed, -10, 10, 0.1);

        void Commit(Func<StudioGenerateConfig, StudioGenerateConfig> update)
        {
            if (_parameters is not { } parameters) return;
            var json = StudioGeneratePresets.Format(Normalize(update(
                StudioGenerateConfig.Parse(parameters.CurrentConfigJson))));
            parameters.CurrentConfigJson = json;
            parameters.EffectConfigListJson = StudioGeneratePresets.Replace(
                parameters.EffectConfigListJson, parameters.CurrentConfigId, json);
            RaiseChanged();
        }

        offsetX.ValueChanged += (_, _) => Commit(current => current with
        {
            OffsetX = ReadNumber(offsetX, current.OffsetX, 0, 10),
        });
        offsetY.ValueChanged += (_, _) => Commit(current => current with
        {
            OffsetY = ReadNumber(offsetY, current.OffsetY, 0, 10),
        });
        rotation.ValueChanged += (_, _) => Commit(current => current with
        {
            Rotation = ReadNumber(rotation, current.Rotation, -180, 180),
        });
        scaleX.ValueChanged += (_, _) => Commit(current => current with
        {
            ScaleX = ReadNumber(scaleX, current.ScaleX, 0.1, 10),
        });
        scaleY.ValueChanged += (_, _) => Commit(current => current with
        {
            ScaleY = ReadNumber(scaleY, current.ScaleY, 0.1, 10),
        });
        spread.ValueChanged += (_, _) => Commit(current => current with
        {
            PatternSpread = ReadNumber(spread, current.PatternSpread, 1, 50),
        });
        speed.ValueChanged += (_, _) => Commit(current => current with
        {
            PatternSpeed = ReadNumber(speed, current.PatternSpeed, -10, 10),
        });

        mirrorX.Click += (_, _) => Commit(current => current with { MirrorX = mirrorX.IsChecked == true });
        mirrorY.Click += (_, _) => Commit(current => current with { MirrorY = mirrorY.IsChecked == true });
        flipX.Click += (_, _) => Commit(current => current with { FlipX = flipX.IsChecked == true });
        flipY.Click += (_, _) => Commit(current => current with { FlipY = flipY.IsChecked == true });

        pattern.SelectionChanged += (_, _) =>
        {
            if (pattern.SelectedItem is string text &&
                int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value))
            {
                Commit(current => current with { Pattern = value });
            }
        };
        var historyHeader = new Grid { ColumnSpacing = 8 };
        historyHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        historyHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        historyHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        historyHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var position = CreateLabel(
            history.Count == 0
                ? AppStrings.Text("LightingStudioGenerateHistoryEmpty")
                : AppStrings.FormatText(
                    "LightingStudioGenerateHistoryPosition",
                    selected + 1,
                    history.Count));
        position.VerticalAlignment = VerticalAlignment.Center;
        historyHeader.Children.Add(position);
        Grid.SetColumn(previous, 1);
        Grid.SetColumn(next, 2);
        Grid.SetColumn(randomize, 3);
        historyHeader.Children.Add(previous);
        historyHeader.Children.Add(next);
        historyHeader.Children.Add(randomize);
        panel.Children.Add(historyHeader);

        var ai = new CheckBox
        {
            Content = AppStrings.Text("LightingStudioGenerateAi"),
            IsChecked = false,
            IsEnabled = false,
        };
        panel.Children.Add(GridOf(5, offsetX, offsetY, rotation, scaleX, scaleY,
            pattern, blend, spread, speed, Rowed("LightingStudioGenerateColorSource", ai)));
        panel.Children.Add(GridOf(4, mirrorX, mirrorY, flipX, flipY));
        return panel;
    }

    private void GenerateRandomPreset()
    {
        if (_parameters is not { } parameters) return;
        var json = StudioGeneratePresets.Format(StudioGeneratePresets.Create(Random.Shared));
        parameters.EffectConfigListJson = StudioGeneratePresets.Append(
            parameters.EffectConfigListJson, json, out var currentConfigId);
        parameters.CurrentConfigId = currentConfigId;
        parameters.CurrentConfigJson = json;
        RaiseChanged();
        Refresh();
    }

    private void StepGeneratePreset(int direction)
    {
        if (_parameters is not { } parameters) return;
        var presets = StudioGeneratePresets.Read(parameters.EffectConfigListJson);
        var target = StudioGeneratePresets.Step(presets.Count, parameters.CurrentConfigId, direction);
        if (target < 0) return;
        parameters.CurrentConfigId = target;
        parameters.CurrentConfigJson = presets[target];
        RaiseChanged();
        Refresh();
    }

    private static NumberBox NumberField(
        string header,
        double value,
        double minimum,
        double maximum,
        double step)
    {
        var box = new NumberBox
        {
            Header = CreateLabel(header),
            Minimum = minimum,
            Maximum = maximum,
            SmallChange = step,
            LargeChange = step * 10,
            SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Compact,
            Value = double.IsFinite(value) ? Math.Clamp(value, minimum, maximum) : minimum,
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        AutomationProperties.SetName(box, header);
        return box;
    }

    private static CheckBox Toggle(string label, bool value) => new()
    {
        Content = label,
        IsChecked = value,
    };

    private static Grid GridOf(int columns, params FrameworkElement[] children)
    {
        var grid = new Grid { ColumnSpacing = 8, RowSpacing = 6 };
        var rows = (children.Length + columns - 1) / columns;
        for (var column = 0; column < columns; column++)
        {
            grid.ColumnDefinitions.Add(new ColumnDefinition
            {
                Width = new GridLength(1, GridUnitType.Star),
            });
        }
        for (var row = 0; row < rows; row++)
        {
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        }
        for (var index = 0; index < children.Length; index++)
        {
            Grid.SetColumn(children[index], index % columns);
            Grid.SetRow(children[index], index / columns);
            grid.Children.Add(children[index]);
        }

        return grid;
    }

    private static double ReadNumber(NumberBox box, double fallback, double minimum, double maximum) =>
        double.IsFinite(box.Value) ? Math.Clamp(box.Value, minimum, maximum) : fallback;

    private static StudioGenerateConfig Normalize(StudioGenerateConfig config) => config with
    {
        OffsetX = Math.Clamp(config.OffsetX, 0, 10),
        OffsetY = Math.Clamp(config.OffsetY, 0, 10),
        Rotation = Math.Clamp(config.Rotation, -180, 180),
        ScaleX = Math.Clamp(config.ScaleX, 0.1, 10),
        ScaleY = Math.Clamp(config.ScaleY, 0.1, 10),
        PatternSpread = Math.Clamp(config.PatternSpread, 1, 50),
        PatternSpeed = Math.Clamp(config.PatternSpeed, -10, 10),
        Pattern = Math.Clamp(config.Pattern, 1, 9),
    };
}
