using System.ComponentModel;
using System.Globalization;
using System.Runtime.InteropServices;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using OpenSynapse.App.ViewModels;

namespace OpenSynapse.App.Views;

public sealed class NagaViewPreview(string id, string name) : INotifyPropertyChanged
{
    public string Id => id;
    public string Name => name;
    private ImageSource? _image;
    public ImageSource? Image
    {
        get => _image;
        set { _image = value; PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Image))); }
    }
    public event PropertyChangedEventHandler? PropertyChanged;
}

public sealed partial class RazerMappingView
{
    private IReadOnlyList<NagaMappingView> _nagaViews = [];
    private NagaMappingView? SelectedNagaView => _nagaViews.ElementAtOrDefault(NagaViewSelector.SelectedIndex);
    private readonly Dictionary<string, Task<ImageSource?>> _nagaImages = new(StringComparer.Ordinal);
    private RazerHidMappingViewModel? _nagaMapping;
    private CancellationTokenSource? _nagaLoadCancellation;
    private int _nagaDrawVersion;
    private bool _updatingNaga;
    private readonly List<RazerHidMappingRowViewModel> _nagaObservedRows = [];
    private NagaViewPreview[] _nagaPreviews = [];
    private bool? _nagaWideLayout;

    private void NagaLayoutChanged(object sender, SizeChangedEventArgs args)
    {
        var wide = args.NewSize.Width >= 960;
        if (_nagaWideLayout == wide) return;
        _nagaWideLayout = wide;
        Grid.SetColumn(NagaVisual, wide ? 1 : 0);
        Grid.SetColumnSpan(NagaVisual, wide ? 1 : 2);
        Grid.SetRow(NagaEditor, wide ? 0 : 1);
        Grid.SetColumnSpan(NagaEditor, wide ? 1 : 2);
        NagaEditor.Width = wide ? 230 : double.NaN;
        NagaEditor.MaxWidth = wide ? 230 : 580;
    }

    private void NagaPreviewContainerChanging(ListViewBase sender, ContainerContentChangingEventArgs args)
    {
        if (args.InRecycleQueue)
        {
            args.ItemContainer.ClearValue(AutomationProperties.NameProperty);
            args.ItemContainer.ClearValue(AutomationProperties.AutomationIdProperty);
        }
        else if (args.Item is NagaViewPreview preview)
        {
            AutomationProperties.SetName(args.ItemContainer, preview.Name);
            AutomationProperties.SetAutomationId(args.ItemContainer, "NagaView_" + preview.Id);
        }
    }

    private void NagaViewsLoaded(object sender, RoutedEventArgs args) => UpdateNagaViews();

    private void NagaViewsUnloaded(object sender, RoutedEventArgs args) => ReleaseNagaImages();

    private void ReleaseNagaImages()
    {
        ++_nagaDrawVersion;
        _nagaLoadCancellation?.Cancel();
        _nagaLoadCancellation?.Dispose();
        _nagaLoadCancellation = null;
        _nagaMapping = null;
        foreach (var row in _nagaObservedRows) row.PropertyChanged -= NagaRowChanged;
        _nagaObservedRows.Clear();
        foreach (var preview in _nagaPreviews) preview.Image = null;
        _nagaPreviews = [];
        _nagaImages.Clear();
        NagaDiagram.Hotspots = null;
        NagaDiagram.DeviceImage = null;
        NagaDiagram.Visibility = Visibility.Collapsed;
        NagaImageLoading.IsActive = false;
        NagaImageLoading.Visibility = Visibility.Collapsed;
    }

    private void UpdateNagaViews()
    {
        if (_updatingNaga) return;
        var mapping = Mapping;
        var isNaga = RazerNagaMappingViews.IsNaga(mapping?.ProductId ?? 0);
        NagaViewsPanel.Visibility = isNaga ? Visibility.Visible : Visibility.Collapsed;
        DefaultEditorHost.Visibility = isNaga ? Visibility.Collapsed : Visibility.Visible;
        if (!isNaga)
        {
            ReleaseNagaImages();
            _nagaViews = [];
            NagaViewSelector.ItemsSource = null;
            MappingStage.Visibility = mapping?.StageVisibility ?? Visibility.Collapsed;
            FallbackMappingTable.Visibility = mapping?.TableVisibility ?? Visibility.Collapsed;
            return;
        }
        _updatingNaga = true;
        try
        {
            if (!ReferenceEquals(_nagaMapping, mapping))
            {
                ReleaseNagaImages();
                _nagaMapping = mapping;
                _nagaLoadCancellation = new CancellationTokenSource();
                _nagaViews = RazerNagaMappingViews.ForProduct(mapping!.ProductId);
                _nagaPreviews = _nagaViews.Select(view => new NagaViewPreview(view.Id, AppStrings.Text(view.NameKey))).ToArray();
                NagaViewSelector.ItemsSource = _nagaPreviews;
                NagaViewSelector.SelectedIndex = _nagaViews.Count > 0 ? 0 : -1;
                NagaViewSelector.Visibility = _nagaViews.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
                NagaAllButtonsExpander.IsExpanded = _nagaViews.Count == 0;
                _ = LoadNagaPreviewsAsync(mapping, _nagaLoadCancellation.Token);
            }
            MappingStage.Visibility = Visibility.Collapsed;
            FallbackMappingTable.Visibility = Visibility.Collapsed;
            if (!mapping!.IsBusy)
            {
                ObserveNagaRows(mapping);
                DrawNagaView();
            }
        }
        finally { _updatingNaga = false; }
    }

    private void NagaViewChanged(object sender, SelectionChangedEventArgs args)
    {
        if (!_updatingNaga) DrawNagaView();
    }

    private void DrawNagaView() => _ = DrawNagaViewAsync();

    private Task<ImageSource?> GetNagaImageAsync(ushort productId, NagaMappingView view, CancellationToken token)
    {
        if (_nagaImages.TryGetValue(view.Id, out var image)) return image;
        return _nagaImages[view.Id] = LoadNagaImageAsync(productId, view.Id, token);
    }

    private async Task LoadNagaPreviewsAsync(RazerHidMappingViewModel mapping, CancellationToken token)
    {
        var views = _nagaViews;
        var previews = _nagaPreviews;
        for (var index = 0; index < views.Count; index++)
        {
            var image = await GetNagaImageAsync(mapping.ProductId, views[index], token);
            if (token.IsCancellationRequested || !ReferenceEquals(mapping, _nagaMapping)) return;
            previews[index].Image = image;
        }
    }

    private void ObserveNagaRows(RazerHidMappingViewModel mapping)
    {
        if (_nagaObservedRows.SequenceEqual(mapping.Rows)) return;
        foreach (var row in _nagaObservedRows) row.PropertyChanged -= NagaRowChanged;
        _nagaObservedRows.Clear();
        _nagaObservedRows.AddRange(mapping.Rows);
        foreach (var row in _nagaObservedRows) row.PropertyChanged += NagaRowChanged;
    }

    private void NagaRowChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (sender is RazerHidMappingRowViewModel row &&
            (string.IsNullOrEmpty(args.PropertyName) || args.PropertyName == nameof(row.SelectedActionText)))
            NagaDiagram.UpdateDetail(row.ButtonId.ToString(CultureInfo.InvariantCulture), row.SelectedActionText);
    }

    private async Task DrawNagaViewAsync()
    {
        if (Mapping is not { } mapping || SelectedNagaView is not { } view ||
            _nagaLoadCancellation is null) return;
        var version = ++_nagaDrawVersion;
        var cancellationToken = _nagaLoadCancellation.Token;
        NagaDiagram.Visibility = Visibility.Collapsed;
        NagaDiagram.Hotspots = null;
        NagaDiagram.DeviceImage = null;
        var loading = GetNagaImageAsync(mapping.ProductId, view, cancellationToken);
        NagaImageLoading.IsActive = !loading.IsCompleted;
        NagaImageLoading.Visibility = loading.IsCompleted ? Visibility.Collapsed : Visibility.Visible;
        var image = await loading.ConfigureAwait(true);
        if (version != _nagaDrawVersion || cancellationToken.IsCancellationRequested ||
            !ReferenceEquals(mapping, Mapping)) return;
        NagaImageLoading.IsActive = false;
        NagaImageLoading.Visibility = Visibility.Collapsed;
        if (image is null)
        {
            _nagaImages.Remove(view.Id);
            NagaAllButtonsExpander.IsExpanded = true;
            return;
        }
        NagaDiagram.SourceWidth = RazerNagaMappingViews.SourceWidth;
        NagaDiagram.SourceHeight = RazerNagaMappingViews.SourceHeight;
        NagaDiagram.DeviceImage = image;
        NagaDiagram.IsHypershift = mapping.LayerIndex != 0;
        var rows = mapping.Rows.ToDictionary(row => row.ButtonId);
        NagaDiagram.Hotspots = view.Keys.Where(key => rows.ContainsKey(key.ButtonId)).Select(key =>
        {
            var geometry = RazerNagaMappingGeometry.Resolve(mapping.ProductId, view.Id, key.ButtonId);
            var row = rows[key.ButtonId];
            var showLeader = geometry?.AnchorX is not null || geometry?.Outline is null;
            return new MappingDiagramHotspot(key.ButtonId.ToString(CultureInfo.InvariantCulture), showLeader ? row.ButtonName : key.Label,
                key.X, key.Y, key.Width, key.Height, row.SelectedActionText, geometry?.Outline,
                geometry?.AnchorX, geometry?.AnchorY, geometry?.LabelOnLeft, geometry?.LabelOrder ?? 0, showLeader);
        }).ToArray();
        UpdateNagaSelection();
        NagaDiagram.Visibility = Visibility.Visible;
    }

    private static async Task<ImageSource?> LoadNagaImageAsync(
        ushort productId, string viewId, CancellationToken cancellationToken)
    {
        try
        {
            var layout = await RazerMappingAssetService.Shared.GetNagaViewAsync(productId, viewId, cancellationToken)
                .ConfigureAwait(true);
            if (layout is null || cancellationToken.IsCancellationRequested) return null;
            return await RazerMappingImageLoader.LoadAsync(layout.ImageUri, 600).ConfigureAwait(true);
        }
        catch (Exception exception) when (exception is OperationCanceledException or IOException or
            UnauthorizedAccessException or HttpRequestException or ArgumentException or NotSupportedException or COMException)
        {
            return null;
        }
    }

    private void UpdateNagaSelection(bool followSelection = false)
    {
        var selected = Mapping?.SelectedRow?.ButtonId;
        NagaDiagram.SelectedId = selected?.ToString(CultureInfo.InvariantCulture);
        if (!followSelection || selected is not { } id || SelectedNagaView is not { } view ||
            view.Keys.Any(key => key.ButtonId == id)) return;
        for (var index = 0; index < _nagaViews.Count; index++)
            if (_nagaViews[index].Keys.Any(key => key.ButtonId == id))
            {
                NagaViewSelector.SelectedIndex = index;
                break;
            }
    }

    private void NagaHotspotSelected(string id)
    {
        if (Mapping is { } mapping && byte.TryParse(id, out var buttonId) &&
            mapping.Rows.FirstOrDefault(row => row.ButtonId == buttonId) is { } row)
            mapping.SelectedRow = row;
    }
}
