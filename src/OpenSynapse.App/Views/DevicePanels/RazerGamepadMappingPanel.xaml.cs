using System.ComponentModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Data;
using Microsoft.UI.Xaml.Media;
using OpenSynapse.App.ViewModels;

namespace OpenSynapse.App.Views.DevicePanels;

public sealed partial class RazerGamepadMappingPanel : UserControl
{
    private RazerGamepadViewModel? _model;
    private RazerGamepadButtonAssignmentRowViewModel? _observedRow;
    private CancellationTokenSource? _operationLifetime;
    private bool _isLoaded;
    private int _imageVersion;
    private Task<(ImageSource? Image, ImageSource? Overlay)>? _artworkTask;

    public RazerGamepadMappingPanel()
    {
        InitializeComponent();
        Diagram.HotspotSelected += inputId => _model?.SelectMappingInput(inputId);
    }

    private void InputListContainerContentChanging(ListViewBase sender, ContainerContentChangingEventArgs args)
    {
        if (args.InRecycleQueue)
        {
            args.ItemContainer.ClearValue(AutomationProperties.NameProperty);
            args.ItemContainer.ClearValue(AutomationProperties.AutomationIdProperty);
        }
        else if (args.Item is RazerGamepadButtonAssignmentRowViewModel row)
        {
            args.ItemContainer.SetBinding(AutomationProperties.NameProperty, new Binding
            {
                Source = row, Path = new PropertyPath(nameof(row.ButtonName)), Mode = BindingMode.OneWay,
            });
            AutomationProperties.SetAutomationId(args.ItemContainer, row.MappingInputId);
        }
    }

    private void PanelLoaded(object sender, RoutedEventArgs args)
    {
        _isLoaded = true;
        AttachModel();
    }

    private void PanelDataContextChanged(FrameworkElement sender, DataContextChangedEventArgs args)
    {
        if (_isLoaded) AttachModel();
    }

    private void PanelUnloaded(object sender, RoutedEventArgs args)
    {
        _isLoaded = false;
        DetachModel();
    }

    private void DetachModel()
    {
        ++_imageVersion;
        _operationLifetime?.Cancel();
        _operationLifetime?.Dispose();
        _operationLifetime = null;
        _artworkTask = null;
        Diagram.DeviceImage = null;
        Diagram.SetOverlay(null);
        Diagram.SelectedId = null;
        VisualPanel.Visibility = Visibility.Collapsed;
        FallbackHint.Visibility = Visibility.Collapsed;
        if (_model is not null) _model.PropertyChanged -= ModelPropertyChanged;
        if (_observedRow is not null) _observedRow.PropertyChanged -= RowPropertyChanged;
        _observedRow = null;
        _model = null;
    }

    private void AttachModel()
    {
        if (ReferenceEquals(_model, DataContext)) return;
        DetachModel();
        _model = DataContext as RazerGamepadViewModel;
        if (_model is not null)
        {
            _operationLifetime = new CancellationTokenSource();
            _model.PropertyChanged += ModelPropertyChanged;
            _artworkTask = LoadArtworkAsync(_model.MappingProductId, _operationLifetime.Token);
        }
        ObserveSelection();
        _ = RefreshDiagramAsync();
    }

    private void ModelPropertyChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (string.IsNullOrEmpty(args.PropertyName) || args.PropertyName == nameof(RazerGamepadViewModel.MappingViewIndex))
            _ = RefreshDiagramAsync();
        else if (args.PropertyName == nameof(RazerGamepadViewModel.MappingHotspots))
        {
            Diagram.Hotspots = _model?.MappingHotspots;
            if (Diagram.Hotspots?.Count == 0 && _model is not null) _model.IsMappingListExpanded = true;
        }
        if (string.IsNullOrEmpty(args.PropertyName) || args.PropertyName is
            nameof(RazerGamepadViewModel.SelectedMappingButton) or nameof(RazerGamepadViewModel.IsMappingEditorOpen))
            ObserveSelection();
    }

    private void ObserveSelection()
    {
        if (_observedRow is not null) _observedRow.PropertyChanged -= RowPropertyChanged;
        _observedRow = _model?.SelectedMappingButton;
        if (_observedRow is not null) _observedRow.PropertyChanged += RowPropertyChanged;
        Diagram.SelectedId = _model?.IsMappingEditorOpen == true ? _observedRow?.MappingInputId : null;
        UpdateEditorLayout();
    }

    private void RowPropertyChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (string.IsNullOrEmpty(args.PropertyName) || args.PropertyName == nameof(RazerGamepadButtonAssignmentRowViewModel.AssignmentDisplayText))
        {
            if (_observedRow is { } row) Diagram.UpdateDetail(row.MappingInputId,
                RazerGamepadViewModel.MappingAssignmentText(row.AssignmentDisplayText, row.AssignmentText));
        }
    }

    private async Task RefreshDiagramAsync()
    {
        var version = ++_imageVersion;
        var model = _model;
        if (model is null || model.MappingViews.Count == 0)
        {
            ShowFallback();
            return;
        }
        var view = model.MappingViews[model.MappingViewIndex];
        ViewSelector.Visibility = model.MappingViews.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
        Diagram.Hotspots = model.MappingHotspots;
        Diagram.SelectedId = model.IsMappingEditorOpen ? model.SelectedMappingButton?.MappingInputId : null;
        try
        {
            var artwork = _artworkTask is { } pending ? await pending : default;
            if (version != _imageVersion || !ReferenceEquals(model, _model)) return;
            if (artwork.Image is null || view.Overlay is not null && artwork.Overlay is null)
            {
                ShowFallback();
                return;
            }
            Diagram.SourceWidth = view.Width;
            Diagram.SourceHeight = view.Height;
            Diagram.DeviceImage = artwork.Image;
            if (view.Overlay is { } overlay)
            {
                Diagram.SetOverlay(artwork.Overlay, overlay.X, overlay.Y, overlay.Width, overlay.Height);
            }
            else Diagram.SetOverlay(null);
            VisualPanel.Visibility = Visibility.Visible;
            FallbackHint.Visibility = Visibility.Collapsed;
            if (model.MappingHotspots.Count == 0) model.IsMappingListExpanded = true;
        }
        catch (OperationCanceledException) { }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException or
            NotSupportedException or System.Runtime.InteropServices.COMException)
        {
            if (version == _imageVersion) ShowFallback();
        }
    }

    private void ShowFallback()
    {
        Diagram.DeviceImage = null;
        Diagram.SetOverlay(null);
        VisualPanel.Visibility = Visibility.Collapsed;
        FallbackHint.Visibility = Visibility.Visible;
        if (_model is not null) _model.IsMappingListExpanded = true;
    }

    private static async Task<(ImageSource? Image, ImageSource? Overlay)> LoadArtworkAsync(ushort productId, CancellationToken cancellationToken)
    {
        var artwork = await RazerMappingAssetService.Shared.GetGamepadArtworkAsync(productId, cancellationToken);
        if (artwork is null) return default;
        return (await RazerMappingImageLoader.LoadAsync(artwork.ImageUri, 900),
            artwork.OverlayUri is { } overlay ? await RazerMappingImageLoader.LoadAsync(overlay, 900) : null);
    }

    private void CloseEditorClick(object sender, RoutedEventArgs args)
    {
        if (_model is not null) _model.IsMappingEditorOpen = false;
    }

    private void MappingSizeChanged(object sender, SizeChangedEventArgs args) => UpdateEditorLayout();

    private void UpdateEditorLayout()
    {
        var wide = MappingGrid.ActualWidth >= 1000;
        var showDrawer = wide && _model?.IsMappingEditorOpen == true;
        EditorColumn.Width = new GridLength(showDrawer ? 230 : 0);
        MappingGrid.ColumnSpacing = showDrawer ? 16 : 0;
        Grid.SetColumn(EditorPanel, wide ? 0 : 1);
        Grid.SetRow(EditorPanel, wide ? 0 : 1);
    }

    private void InputListItemClick(object sender, ItemClickEventArgs args)
    {
        if (args.ClickedItem is RazerGamepadButtonAssignmentRowViewModel row)
            _model?.SelectMappingInput(row.MappingInputId);
    }

    private async void RefreshClick(object sender, RoutedEventArgs args)
    {
        if (_model is not { } model || _operationLifetime is not { } lifetime) return;
        var token = lifetime.Token;
        try { await model.RefreshButtonAssignmentsAsync(token); }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
    }

    private async void ApplyClick(object sender, RoutedEventArgs args)
    {
        if (_model is not { } model || _operationLifetime is not { } lifetime ||
            sender is not Button { Tag: RazerGamepadButtonAssignmentRowViewModel row } ||
            !model.ButtonAssignments.Contains(row)) return;
        var token = lifetime.Token;
        try { await model.ApplyButtonAssignmentAsync(row, token); }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
    }
}
