using System.Collections.Specialized;
using System.ComponentModel;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using OpenSynapse.App.Runtime;
using OpenSynapse.App.ViewModels;
using OpenSynapse.Core.Lighting;
using OpenSynapse.Windows.Protocols;
using Windows.Foundation;
using Windows.UI;
using Path = Microsoft.UI.Xaml.Shapes.Path;

namespace OpenSynapse.App.Views;

public sealed partial class RazerMappingView : UserControl
{
    private RazerHidMappingViewModel? _mapping;
    private bool _connectorsPending;
    private bool _loadRequested;
    private readonly Dictionary<string, Path> _keyboardKeyPaths = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<byte, Path> _keyboardPathsByButton = new();

    public RazerMappingView()
    {
        InitializeComponent();
        NagaDiagram.HotspotSelected += NagaHotspotSelected;
        DataContextChanged += MappingDataContextChanged;
        Loaded += MappingLoaded;
        Unloaded += MappingUnloaded;
        SizeChanged += MappingSizeChanged;
        LayoutUpdated += MappingLayoutUpdated;
    }

    private RazerHidMappingViewModel? Mapping => DataContext as RazerHidMappingViewModel;
    private async void ApplyActuationClick(object sender, RoutedEventArgs e) =>
        await (Mapping?.ApplyActuationAsync() ?? Task.CompletedTask);

    private async void ApplyAllActuationsClick(object sender, RoutedEventArgs e) =>
        await (Mapping?.ApplyActuationAsync(allKeys: true) ?? Task.CompletedTask);

    private void AddGamepadCurvePointClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: RazerHidMappingRowViewModel row })
            row.AddGamepadCurvePoint();
    }

    private void RemoveGamepadCurvePointClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: RazerHidMappingRowViewModel row })
            row.RemoveGamepadCurvePoint();
    }

    internal void ExpandEditor()
    {
        MappingBody.Visibility = Visibility.Visible;
        CollapseButton.Content = AppStrings.Text("RazerMappingCollapse");
        Mapping?.StartVisualLoad();
        RequestConnectors();
    }

    private async void ReadClick(object sender, RoutedEventArgs e)
    {
        // An explicit read must retry a table the session cache marked unavailable.
        await (Mapping?.ReadAsync(force: true) ?? Task.CompletedTask);
        RequestConnectors();
    }

    private async void ApplyClick(object sender, RoutedEventArgs e) =>
        await (Mapping?.ApplyAsync() ?? Task.CompletedTask);

    private async void RestoreDefaultsClick(object sender, RoutedEventArgs e)
    {
        if (Mapping is not { CanRestoreDefaults: true } mapping) return;
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = AppStrings.Text("RazerMappingRestoreDefaultsConfirmTitle"),
            Content = AppStrings.Text("RazerMappingRestoreDefaultsConfirmBody"),
            PrimaryButtonText = AppStrings.Text("RazerMappingRestoreDefaultsConfirmAction"),
            CloseButtonText = AppStrings.Text("Text_949856B3"),
            DefaultButton = ContentDialogButton.Close,
        };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;
        if (!ReferenceEquals(Mapping, mapping) || !mapping.CanRestoreDefaults) return;
        await mapping.RestoreDefaultsAsync();
    }

    private async void RestoreNormalModeClick(object sender, RoutedEventArgs e) =>
        await (Mapping?.RestoreNormalModeAsync() ?? Task.CompletedTask);

    private async void AddKeymapClick(object sender, RoutedEventArgs e) =>
        await (Mapping?.AddKeymapAsync() ?? Task.CompletedTask);

    private async void RenameKeymapClick(object sender, RoutedEventArgs e) =>
        await (Mapping?.RenameKeymapAsync() ?? Task.CompletedTask);

    private async void RemoveKeymapClick(object sender, RoutedEventArgs e) =>
        await (Mapping?.RemoveKeymapAsync() ?? Task.CompletedTask);

    private void CollapseClick(object sender, RoutedEventArgs e)
    {
        var collapse = MappingBody.Visibility == Visibility.Visible;
        MappingBody.Visibility = collapse ? Visibility.Collapsed : Visibility.Visible;
        CollapseButton.Content = AppStrings.Text(collapse ? "RazerMappingExpand" : "RazerMappingCollapse");
        if (collapse)
        {
            Mapping?.ReleaseVisual();
        }
        else
        {
            Mapping?.StartVisualLoad();
            RequestConnectors();
        }
        MemoryTrace.Snapshot(collapse ? "mapping-collapse" : "mapping-expand");
    }

    private void CalloutClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: RazerHidMappingRowViewModel row } &&
            Mapping is { } mapping)
        {
            mapping.SelectedRow = row;
        }
    }

    private void CloseEditorClick(object sender, RoutedEventArgs e)
    {
        if (Mapping is { } mapping)
        {
            mapping.SelectedRow = null;
        }
    }

    private void CalloutLoaded(object sender, RoutedEventArgs e) => UpdateCalloutSelection();

    private void UpdateCalloutSelection()
    {
        void Update(DependencyObject element)
        {
            if (element is Button { DataContext: RazerHidMappingRowViewModel row } button)
            {
                var selected = ReferenceEquals(row, Mapping?.SelectedRow);
                button.BorderBrush = Application.Current.Resources[selected ? "AccentBrush" : "LineBrush"] as Brush;
                button.BorderThickness = new Thickness(selected ? 2 : 1);
            }
            for (var index = 0; index < VisualTreeHelper.GetChildrenCount(element); index++)
                Update(VisualTreeHelper.GetChild(element, index));
        }
        Update(LeftCalloutControl);
        Update(RightCalloutControl);
    }

    private void MappingDataContextChanged(FrameworkElement sender, DataContextChangedEventArgs args)
    {
        var previous = _mapping;
        BindRows();
        UpdateNagaViews();
        if (!ReferenceEquals(previous, _mapping))
        {
            previous?.ReleaseVisual();
        }
        Mapping?.StartVisualLoad();
        RequestConnectors();
        _loadRequested = false;
        RequestLoadIfVisible();
    }

    private void MappingLoaded(object sender, RoutedEventArgs e)
    {
        Mapping?.StartVisualLoad();
        BindRows();
        RequestConnectors();
        RequestLoadIfVisible();
    }

    private void RequestLoadIfVisible()
    {
        if (_loadRequested || !IsInVisibleTree())
        {
            return;
        }

        _loadRequested = true;
        _ = EnsureMappingLoadedAsync();
    }

    private async Task EnsureMappingLoadedAsync()
    {
        // The card stays in the visual tree while collapsed for a non-mapping
        // device; loading it would probe a device that has no button table.
        if (!IsInVisibleTree() || Mapping is not { } mapping) return;
        try
        {
            // Binding changes happen on every device refresh, not only when the user
            // opens the mapping page. Respect the session negative cache here; the
            // explicit Read button is the path that may retry a rejected table.
            await mapping.EnsureLoadedAsync();
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception exception) when (RuntimeErrors.IsExpected(exception))
        {
            // The mapping view model owns the user-facing error; a canceled
            // selection or a device rejection must not escape the view event.
        }
    }

    private bool IsInVisibleTree()
    {
        for (DependencyObject? element = this; element is not null;
            element = VisualTreeHelper.GetParent(element))
        {
            if (element is UIElement { Visibility: Visibility.Collapsed }) return false;
        }

        return true;
    }

    private void MappingUnloaded(object sender, RoutedEventArgs e)
    {
        _loadRequested = false;
        Mapping?.ReleaseVisual();
        UnbindRows();
        ConnectorCanvas.Children.Clear();
    }

    private void MappingSizeChanged(object sender, SizeChangedEventArgs e)
    {
        RequestLoadIfVisible();
        DrawConnectors();
    }

    private void MappingLayoutUpdated(object? sender, object e)
    {
        if (_connectorsPending)
        {
            DrawConnectors();
        }
    }

    private void BindRows()
    {
        var mapping = Mapping;
        if (ReferenceEquals(_mapping, mapping))
        {
            return;
        }

        UnbindRows();
        _mapping = mapping;
        if (_mapping is not null)
        {
            _mapping.Rows.CollectionChanged += RowsChanged;
            _mapping.LeftRows.CollectionChanged += RowsChanged;
            _mapping.RightRows.CollectionChanged += RowsChanged;
            _mapping.PropertyChanged += MappingPropertyChanged;
            DrawKeyboard();
            UpdateKeyboardSelection();
            UpdateKeypadWidgets();
            UpdateNagaViews();
        }
    }

    private void UnbindRows()
    {
        if (_mapping is null)
        {
            return;
        }

        _mapping.Rows.CollectionChanged -= RowsChanged;
        _mapping.LeftRows.CollectionChanged -= RowsChanged;
        _mapping.RightRows.CollectionChanged -= RowsChanged;
        _mapping.PropertyChanged -= MappingPropertyChanged;
        _mapping = null;
        KeyboardCanvas.Children.Clear();
        KeypadConnectorCanvas.Children.Clear();
        foreach (var button in KeypadWidgetButtons())
        {
            button.Content = null;
            button.Tag = null;
            button.Visibility = Visibility.Collapsed;
        }
        _keyboardKeyPaths.Clear();
        _keyboardPathsByButton.Clear();
        NagaDiagram.Hotspots = null;
        NagaDiagram.DeviceImage = null;
    }

    private void RowsChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        UpdateNagaViews();
        UpdateKeyboardSelection();
        UpdateKeypadWidgets();
        RequestConnectors();
    }

    private void MappingPropertyChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName == nameof(RazerHidMappingViewModel.KeyboardLayout))
        {
            DrawKeyboard();
            UpdateKeyboardSelection();
            UpdateKeypadWidgets();
        }
        else if (args.PropertyName == nameof(RazerHidMappingViewModel.SelectedRow))
        {
            UpdateKeyboardSelection();
            UpdateKeypadWidgetSelection();
            UpdateNagaSelection(followSelection: true);
            UpdateCalloutSelection();
        }
        else if (args.PropertyName == nameof(RazerHidMappingViewModel.CanApply))
        {
            UpdateKeyboardSelection();
        }
        else if (args.PropertyName == nameof(RazerHidMappingViewModel.LayerIndex))
        {
            NagaDiagram.IsHypershift = Mapping?.LayerIndex != 0;
        }
        else if (args.PropertyName == nameof(RazerHidMappingViewModel.IsBusy) && Mapping?.IsBusy == false)
        {
            UpdateNagaViews();
        }
        else if (args.PropertyName == nameof(RazerHidMappingViewModel.KeypadWidgetsVisibility))
        {
            UpdateKeypadWidgets();
        }
        else if (args.PropertyName is nameof(RazerHidMappingViewModel.TableVisibility) or
            nameof(RazerHidMappingViewModel.LayoutImage) or
            nameof(RazerHidMappingViewModel.Layout))
        {
            UpdateNagaViews();
            RequestConnectors();
        }
    }

    private void DrawKeyboard()
    {
        KeyboardCanvas.Children.Clear();
        _keyboardKeyPaths.Clear();
        _keyboardPathsByButton.Clear();
        if (Mapping?.KeyboardLayout is not { } layout)
        {
            return;
        }

        KeyboardCanvas.Width = layout.Visual.Width;
        KeyboardCanvas.Height = layout.Visual.Height;
        var ledKeys = layout.Visual.Paths
            .Where(path => path.Role == StudioSvgRole.Led && !string.IsNullOrWhiteSpace(path.KeyName))
            .Select(path => path.KeyName!)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        foreach (var source in layout.Visual.Paths.OrderBy(path => StudioCanvasGeometry.RoleOrder(path.Role)))
        {
            if (source.Role == StudioSvgRole.Selection &&
                source.KeyName is { Length: > 0 } selectedKey &&
                ledKeys.Contains(selectedKey))
            {
                continue;
            }

            if (StudioCanvas.ConvertGeometry(source.Data) is not { } geometry)
            {
                continue;
            }

            var element = new Path
            {
                Data = geometry,
                IsHitTestVisible = false,
                Opacity = double.IsFinite(source.Opacity) ? Math.Clamp(source.Opacity, 0, 1) : 1,
            };
            if (StudioCanvasGeometry.ParseColor(source.Fill ?? string.Empty) is { } fill)
            {
                element.Fill = new SolidColorBrush(fill);
            }

            if (StudioCanvasGeometry.ParseColor(source.Stroke ?? string.Empty) is { } stroke)
            {
                element.Stroke = new SolidColorBrush(stroke);
                element.StrokeThickness = 1;
            }

            if (source.Role is StudioSvgRole.Led or StudioSvgRole.Selection)
            {
                element.Fill = new SolidColorBrush(Color.FromArgb(0, 0, 0, 0));
                element.Stroke = Application.Current.Resources["LineStrongBrush"] as Brush;
                element.StrokeThickness = 0.6;
            }

            if (source.Role is StudioSvgRole.Led or StudioSvgRole.Selection &&
                source.KeyName is { Length: > 0 } keyName)
            {
                element.IsHitTestVisible = true;
                element.Tag = keyName;
                element.PointerPressed += KeyboardKeyPressed;
                AutomationProperties.SetName(element, keyName);
                ToolTipService.SetToolTip(element, keyName);
                _keyboardKeyPaths[keyName] = element;
                if (layout.ButtonIdsByKeyName.TryGetValue(keyName, out var buttonId))
                {
                    _keyboardPathsByButton[buttonId] = element;
                }
            }

            KeyboardCanvas.Children.Add(element);
            if (Mapping.ShowKeypadLabels && source.KeyName is { } label &&
                layout.ButtonIdsByKeyName.TryGetValue(label, out var labelId) &&
                OpenSynapse.Core.Devices.RazerKeypadKeyCatalog.TartarusV2ProMappingIds.Contains(labelId))
            {
                var bounds = geometry.Bounds;
                var text = new TextBlock
                {
                    Text = label, FontSize = 12,
                    Foreground = Application.Current.Resources["DataBrush"] as Brush,
                    Width = bounds.Width, TextAlignment = TextAlignment.Center,
                    IsHitTestVisible = false,
                };
                Canvas.SetLeft(text, bounds.X);
                Canvas.SetTop(text, bounds.Y + Math.Max(0, (bounds.Height - 18) / 2));
                KeyboardCanvas.Children.Add(text);
            }
        }
        DrawKeyboardMediaButtons(layout);
    }

    private void KeyboardKeyPressed(object sender, Microsoft.UI.Xaml.Input.PointerRoutedEventArgs e)
    {
        if (sender is not Path { Tag: string keyName } ||
            Mapping is not { KeyboardLayout: { } layout } mapping ||
            !layout.ButtonIdsByKeyName.TryGetValue(keyName, out var buttonId))
        {
            return;
        }

        var row = mapping.Rows.FirstOrDefault(item => item.ButtonId == buttonId);
        if (row is not null)
        {
            mapping.SelectedRow = row;
        }
    }

    private void UpdateKeyboardSelection()
    {
        var mapping = Mapping;
        if (mapping?.KeyboardLayout is not { } layout)
        {
            return;
        }

        var accent = Application.Current.Resources["AccentBrush"] as Brush ??
            new SolidColorBrush(Color.FromArgb(255, 0x44, 0xD6, 0x2C));
        var accentColor = accent is SolidColorBrush solid
            ? solid.Color
            : Color.FromArgb(255, 0x44, 0xD6, 0x2C);
        var selected = mapping.SelectedRow?.ButtonId;
        var macroButtons = mapping.Rows
            .Where(row => row.Group == RazerHidMappingGroup.Macro &&
                row.OptionIndex >= 0 && row.OptionIndex < row.OptionNames.Count ||
                row.Group == RazerHidMappingGroup.Keep && row.AssignedMacroSlot is not null)
            .Select(row => row.ButtonId).ToHashSet();
        var macroFill = new SolidColorBrush(Color.FromArgb(36, accentColor.R, accentColor.G, accentColor.B));
        var selectedFill = new SolidColorBrush(Color.FromArgb(72, accentColor.R, accentColor.G, accentColor.B));
        var emptyFill = new SolidColorBrush(Color.FromArgb(0, 0, 0, 0));
        foreach (var (keyName, element) in _keyboardKeyPaths)
        {
            var hasButton = layout.ButtonIdsByKeyName.TryGetValue(keyName, out var mapped);
            var isSelected = hasButton && selected == mapped;
            element.Fill = isSelected
                ? selectedFill
                : hasButton && macroButtons.Contains(mapped) ? macroFill : emptyFill;
            element.Stroke = isSelected
                ? accent
                : Application.Current.Resources["LineStrongBrush"] as Brush;
            element.StrokeThickness = isSelected ? 1.8 : 0.6;
        }
    }

    private void RequestConnectors()
    {
        _connectorsPending = true;
        DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, DrawConnectors);
    }

    private void DrawConnectors()
    {
        _connectorsPending = false;
        ConnectorCanvas.Children.Clear();
        if (Mapping is not { } mapping ||
            MappingStage.Visibility != Visibility.Visible ||
            mapping.Layout is not { } layout ||
            DeviceImage.ActualWidth <= 0 ||
            DeviceImage.ActualHeight <= 0)
        {
            return;
        }

        var imageBounds = DeviceImage.TransformToVisual(MappingStage).TransformBounds(
            new Rect(0, 0, DeviceImage.ActualWidth, DeviceImage.ActualHeight));
        var scale = Math.Min(
            DeviceImage.ActualWidth / layout.SourceWidth,
            DeviceImage.ActualHeight / layout.SourceHeight);
        if (!(scale > 0))
        {
            return;
        }

        var drawWidth = layout.SourceWidth * scale;
        var drawHeight = layout.SourceHeight * scale;
        var drawLeft = imageBounds.X + (imageBounds.Width - drawWidth) / 2;
        var drawTop = imageBounds.Y + (imageBounds.Height - drawHeight) / 2;
        var accent = Application.Current.Resources["AccentBrush"] as Brush ??
            new SolidColorBrush(Color.FromArgb(255, 0x44, 0xD6, 0x2C));

        DrawSide(mapping.LeftRows, LeftCalloutControl, true, layout, drawLeft, drawTop, scale, accent);
        DrawSide(mapping.RightRows, RightCalloutControl, false, layout, drawLeft, drawTop, scale, accent);
    }

    private void DrawSide(
        IReadOnlyList<RazerHidMappingRowViewModel> rows,
        ItemsControl control,
        bool left,
        RazerMappingImageLayout layout,
        double drawLeft,
        double drawTop,
        double scale,
        Brush accent)
    {
        foreach (var row in rows)
        {
            if (!layout.Hotspots.TryGetValue(row.ButtonId, out var hotspot))
            {
                continue;
            }

            if (control.ContainerFromItem(row) is not FrameworkElement container ||
                container.ActualHeight <= 0)
            {
                _connectorsPending = true;
                continue;
            }

            var target = new Point(
                drawLeft + hotspot.X * scale,
                drawTop + hotspot.Y * scale);
            var labelEdge = container.TransformToVisual(MappingStage)
                .TransformPoint(new Point(
                    left ? container.ActualWidth : 0,
                    container.ActualHeight / 2));
            var start = new Point(labelEdge.X + (left ? 8 : -8), labelEdge.Y);
            var corner = new Point(start.X + (left ? 53 : -53), start.Y);
            AddConnector(ConnectorCanvas, start, corner, target, accent);
            AddDot(ConnectorCanvas, start, 5, accent, 0.65);
            AddDot(ConnectorCanvas, target, 7, accent, 0.95);
            AddRing(ConnectorCanvas, target, 13, accent, 0.55);
        }
    }

    private static void AddConnector(
        Canvas canvas,
        Point start,
        Point corner,
        Point target,
        Brush accent,
        double opacity = 1)
    {
        foreach (var (thickness, lineOpacity) in new[] { (4.0, 0.12), (1.1, 0.72) })
        {
            canvas.Children.Add(new Polyline
            {
                Points = new PointCollection { start, corner, target },
                Stroke = accent,
                StrokeThickness = thickness,
                Opacity = lineOpacity * opacity,
                StrokeLineJoin = PenLineJoin.Round,
                IsHitTestVisible = false,
            });
        }
    }

    private static void AddRing(Canvas canvas, Point point, double size, Brush brush, double opacity)
    {
        var ring = new Ellipse
        {
            Width = size,
            Height = size,
            Stroke = brush,
            StrokeThickness = 1.5,
            Opacity = opacity,
            IsHitTestVisible = false,
        };
        Canvas.SetLeft(ring, point.X - size / 2);
        Canvas.SetTop(ring, point.Y - size / 2);
        canvas.Children.Add(ring);
    }

    private static void AddDot(Canvas canvas, Point point, double size, Brush brush, double opacity)
    {
        var dot = new Ellipse
        {
            Width = size,
            Height = size,
            Fill = brush,
            Opacity = opacity,
            IsHitTestVisible = false,
        };
        Canvas.SetLeft(dot, point.X - size / 2);
        Canvas.SetTop(dot, point.Y - size / 2);
        canvas.Children.Add(dot);
    }
}
