using System.ComponentModel;
using System.Diagnostics;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using OpenSynapse.App.ViewModels;
using OpenSynapse.Core.Devices;
using OpenSynapse.Core.Lighting;
using OpenSynapse.Core.Profiles;
using OpenSynapse.Windows.Lighting;
using OpenSynapse.Windows.Protocols;
using Windows.ApplicationModel.DataTransfer;
using Windows.Foundation;
using Windows.Storage.Pickers;
using Windows.UI;

namespace OpenSynapse.App.Views;

public sealed partial class LightingStudioPage : UserControl
{
    private const double CellSize = 28;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(1000d / 60d) };
    private readonly DispatcherTimer _historyTimer = new() { Interval = TimeSpan.FromMilliseconds(250) };
    private readonly Stopwatch _clock = new();
    private StudioRgb[] _fallbackColors = [];
    private SolidColorBrush[] _brushes = [];
    private (int Rows, int Columns) _previewSize;
    private LightingStudioViewModel? _viewModel;
    private StudioInputSampler? _inputSampler;
    private StudioLayerItem? _draggedLayer;
    private StudioLayerRow? _dropRow;
    private LayerDropPlacement _dropPlacement;
    private Border? _dropHint;
    private ScrollViewer? _layerScrollViewer;
    private ComboBoxItem? _customZoomItem;
    private bool _canvasFitted;
    private Task<bool>? _editorLoad;
    private bool _bindingInspector;
    private bool _fitting;
    private bool _fitOnResizePending;
    private bool _userAdjustedView;
    private bool _syncingZoomPicker;
#if DEBUG
    private StudioCanvasBenchmark? _studioBenchmark;
    private bool _studioBenchmarkOwnsCanvas;
    private bool _studioSelectionQa;
#endif

    internal MainWindow Host { get; set; } = null!;

    private enum LayerDropPlacement
    {
        None,
        Before,
        After,
        IntoGroup,
    }

    public LightingStudioPage()
    {
        InitializeComponent();
        ToolPicker.SetOptions(new("LightingStudioToolSelect", Glyph: "\uE1E3", IconOnly: true),
            new("LightingStudioToolPen", Glyph: "\uE104", IconOnly: true),
            new("LightingStudioToolBucket", Glyph: "\uE790", IconOnly: true),
            new("LightingStudioToolMove", Glyph: "\uE7C2", IconOnly: true));
        SetIconButtonLabels();
        DeviceCanvas.DeviceInvoked += SelectCanvasDevice;
        // ListViewBase has its own drag plumbing, so keep receiving these even if it handles them.
        LayerList.AddHandler(DragOverEvent, new DragEventHandler(LayerDragOver), true);
        LayerList.AddHandler(DropEvent, new DragEventHandler(LayerDrop), true);
        Inspector.CaptureRegionChanged += OnCaptureRegionChanged;
        Inspector.AmbientScopeRequested += AmbientScopeRequested;
        Inspector.EditPresetRequested += (_, request) =>
            Host?.OpenPresetEditorWindow(request.Parameters, request.Preset);
        Inspector.Changed += (_, _) =>
        {
            if (_bindingInspector || _viewModel?.IsEditing != true || Inspector.Parameters != _viewModel.SelectedParams) return;
            _viewModel.NotifyEdited(captureHistory: false);
            _historyTimer.Stop();
            _historyTimer.Start();
        };
        DeviceCanvas.DeviceMoved += OnDeviceMoved;
        DeviceCanvas.LedShiftClicked += (_, row, column) => _viewModel?.SetTidalCenter(row, column);
        DeviceCanvas.BucketClicked += (instanceId, row, column) =>
        {
            if (_viewModel?.BucketSelection(instanceId, row, column) is { Count: > 0 } cells)
                DeviceCanvas.SelectLeds(cells);
        };
        DeviceCanvas.ZoomChanged += (_, _) =>
        {
            if (!_fitting) _userAdjustedView = true;
            SyncZoomPicker();
        };
        DeviceCanvas.ViewPanned += (_, _) => _userAdjustedView = true;
        DeviceCanvas.SizeChanged += (_, _) => QueueCanvasFitOnResize();
        _timer.Tick += (_, _) => RenderPreview();
        _historyTimer.Tick += (_, _) =>
        {
            _historyTimer.Stop();
            _viewModel?.CommitHistory();
        };
        _captureSaveTimer.Tick += (_, _) => SavePendingCaptureRegion();
        long toolChangedToken = 0;
        Loaded += (_, _) =>
        {
            toolChangedToken = ToolPicker.RegisterPropertyChangedCallback(Controls.SegmentedControl.SelectedIndexProperty, ToolChanged);
            ToolChanged(ToolPicker, Controls.SegmentedControl.SelectedIndexProperty);
            UpdatePreviewActivity();
        };
        RegisterPropertyChangedCallback(VisibilityProperty, static (page, _) => ((LightingStudioPage)page).UpdatePreviewActivity());
        Unloaded += (_, _) =>
        {
            ToolPicker.UnregisterPropertyChangedCallback(Controls.SegmentedControl.SelectedIndexProperty, toolChangedToken);
            PausePreview();
            if (_historyTimer.IsEnabled)
            {
                _historyTimer.Stop();
                _viewModel?.CommitHistory();
            }
            SavePendingCaptureRegion();
        };
    }

    internal LightingStudioViewModel? ViewModel => _viewModel;

    private void RailScrollSizeChanged(object sender, SizeChangedEventArgs e)
    {
        // Keep star rows filling the viewport, while letting the rail itself scroll
        // when the project expander or a short window leaves no room for the layer list.
        RailContent.MinHeight = Math.Max(0, e.NewSize.Height);
    }

    internal void RefreshPresetInspector() => RequestPreview(inspector: true);

    internal void RefreshLocalization()
    {
        SetIconButtonLabels();
        UpdateProfileMenuState();
        UpdatePlayButton();
        _viewModel?.RefreshLocalization();
        RequestPreview(inspector: true);
    }

    /// <summary>
    /// Applies one decoded Blade key to the studio. The hardware frame source
    /// runs on its own clock; the preview uses this page's preview clock.
    /// </summary>
    internal void HandleMappingInput(BladeMappingInputEvent input)
    {
        if (_viewModel?.HandleMappingInput(input, _clock.Elapsed) > 0) RequestPreview();
    }

    internal void Initialize(
        IBladeLightingController? lighting,
        Func<IReadOnlyList<DeviceDescriptor>> devices,
        Func<IReadOnlyList<StudioDeviceOption>>? matrixDevices = null,
        StudioHidOutputRouter? hidRouter = null,
        StudioInputSampler? inputSampler = null,
        StudioArgbOutputRouter? argbRouter = null,
        StudioHeadsetOutputRouter? headsetRouter = null,
        StudioChromaStandardOutputRouter? chromaRouter = null,
        Func<IReadOnlyCollection<string>, Task>? restoreAfterExternal = null,
        StudioIotOutputRouter? iotRouter = null,
        StudioASRockOutputRouter? asrockRouter = null,
        Func<string, ushort, CancellationToken, Task<byte?>>? onboardProfileReader = null,
        StudioCoolingPadOutputRouter? coolingPadRouter = null)
    {
        if (_viewModel is not null) Shutdown();
        _editorLoad = null;
        ResetCanvasFit();
        _inputSampler = inputSampler;
        _viewModel = new LightingStudioViewModel(
            lighting, devices, matrixDevices, hidRouter, inputSampler, argbRouter,
            headsetRouter, chromaRouter, restoreAfterExternal, iotRouter, asrockRouter,
            onboardProfileReader, coolingPadRouter) { EditorReady = false };
        RefreshDevicesWithTiming("initialize");
        _ = RefreshDevicesFromHostAsync();
        _viewModel.DocumentChanged += OnDocumentChanged;
        _viewModel.PropertyChanged += OnStudioPropertyChanged;
        DataContext = _viewModel;
        UpdateProfileMenuState();
        UpdatePlayButton();
        if (_inputSampler is not null && Host is not null)
        {
            _inputSampler.SetCaptureRegion(Host.BehaviorSettings.AmbientCaptureRegion);
        }
        ApplyEditingState();
        _viewModel.SetStudioPageActive(_studioPageActive);
        UpdatePreviewActivity();
    }

    private void OnDocumentChanged(object? sender, EventArgs args) => RequestPreview();

    private void OnStudioPropertyChanged(object? sender, PropertyChangedEventArgs args)
    {
        StudioTimingOnPropertyChanged(args.PropertyName);
        switch (args.PropertyName)
        {
            case nameof(LightingStudioViewModel.DeviceVisuals):
                RequestPreview(canvas: true, inspector: true);
                break;
            case nameof(LightingStudioViewModel.Profile):
                RequestPreview(canvas: true);
                break;
            case nameof(LightingStudioViewModel.SelectedRegionChoice):
            case nameof(LightingStudioViewModel.RegionChoices):
                RequestPreview(region: true);
                break;
            case nameof(LightingStudioViewModel.SelectedDevice):
                if (CanPreview) DeviceCanvas.SetActiveDevice(_viewModel?.SelectedDevice?.EffectiveInstanceId);
                RequestPreview(inspector: true);
                break;
            case nameof(LightingStudioViewModel.SelectedParams):
                RequestPreview(inspector: true);
                break;
            case nameof(LightingStudioViewModel.SelectedEffectChoice):
                if (_previewSuspended) break;
                // One-shot effects have no visible frames at t=0.
                if (_viewModel?.SelectedParams?.Effect is StudioEffectKind.Ripple or StudioEffectKind.Reactive or StudioEffectKind.Radiate)
                    StartPreview();
                _viewModel?.TriggerPreviewEffect(_clock.Elapsed.TotalSeconds);
                RequestPreview(inspector: true);
                break;
            case nameof(LightingStudioViewModel.IsEditing):
                ApplyEditingState();
                break;
            case nameof(LightingStudioViewModel.CanRemoveProfile):
                UpdateProfileMenuState();
                break;
        }
    }

    private void QueueCanvasFitOnResize()
    {
        if (!_canvasFitted || _userAdjustedView || _fitOnResizePending || !CanPreview) return;
        _fitOnResizePending = true;
        if (!DispatcherQueue.TryEnqueue(() =>
        {
            try { FitCanvasNow(); }
            finally { _fitOnResizePending = false; }
        })) _fitOnResizePending = false;
    }

    private void FitCanvasNow()
    {
        if (!_canvasFitted || _userAdjustedView || !CanPreview || DeviceCanvas.Visibility != Visibility.Visible) return;
        _fitting = true;
        try
        {
            DeviceCanvas.UpdateLayout();
            DeviceCanvas.FitToView();
        }
        finally
        {
            _fitting = false;
        }
    }

    internal void OnNavigatedTo()
    {
        _studioPageActive = true;
        _viewModel?.SetStudioPageActive(true);
        UpdatePreviewActivity();
        StudioTimingMark("navigate-enter");
        // Entering the page always starts in browse mode; the editor is one click away.
        if (_viewModel?.IsEditing == true) _viewModel.ToggleEditing();
        else ApplyEditingState();
        _editorLoad ??= LoadSavedProjectAsync();
        RefreshDevicesWithTiming("navigate");
        _ = RefreshDevicesFromHostAsync();
        _viewModel?.EnsureLayerRows();
        if (_viewModel?.IsPlaying == true) StartPreview();

#if DEBUG
        AttachStudioSelectionDump();
        if (StartStudioSelectionQaIfRequested() || StartStudioBenchmarkIfRequested()) return;
        _ = RunStudioViewportQaIfRequestedAsync();
#endif
        StudioTimingMark("navigate-exit");
    }

    private async Task<bool> LoadSavedProjectAsync()
    {
        if (_viewModel is not { } studio) return false;
        if (!studio.HasSavedProject)
        {
            studio.EditorReady = true;
            return true;
        }
        ResetCanvasFit();
        var loaded = await studio.LoadAsync();
        if (_viewModel != studio) return false;
        studio.EditorReady = true;
        return loaded;
    }

    internal async Task<ProfileStudioLighting?> CaptureProfileStudioLightingAsync(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (_viewModel is null) return null;
        if (_editorLoad is null && !_viewModel.HasSavedProject) return null;
        var studio = _viewModel;
        if (!await (_editorLoad ??= LoadSavedProjectAsync())) throw new InvalidOperationException(studio.StatusText);
        if (_viewModel != studio) return null;
        token.ThrowIfCancellationRequested();
        _viewModel.CommitHistory();
        return _viewModel.CaptureProfileLighting();
    }

    internal void OnNavigatedFrom()
    {
        _studioPageActive = false;
        PausePreview();
        _viewModel?.SetStudioPageActive(false);
        _animatePreview = false;
        _historyTimer.Stop();
        // The hardware pump keeps running off-page on purpose; Studio effects
        // continue while the user browses other tabs. The device page suspends
        // it only when another lighting surface actually takes over.
    }

    internal Task SuspendAppliedEffectAsync() =>
        _viewModel?.SuspendOutputAsync() ?? Task.CompletedTask;

    private void BuildPreview()
    {
        var rows = _viewModel?.PreviewRows ?? BladeLightingLayout.LogicalRows;
        var columns = _viewModel?.PreviewColumns ?? BladeLightingLayout.LogicalColumns;
        if (_previewSize == (rows, columns)) return;

        PreviewCanvas.Children.Clear();
        _previewSize = (rows, columns);
        _fallbackColors = new StudioRgb[rows * columns];
        _brushes = new SolidColorBrush[rows * columns];
        PreviewCanvas.Width = columns * CellSize;
        PreviewCanvas.Height = rows * CellSize;
        for (var row = 0; row < rows; row++)
        {
            for (var column = 0; column < columns; column++)
            {
                var index = row * columns + column;
                var brush = new SolidColorBrush(Color.FromArgb(255, 0, 0, 0));
                var cell = new Rectangle
                {
                    Width = Math.Max(1, CellSize - 1),
                    Height = Math.Max(1, CellSize - 1),
                    Fill = brush,
                    RadiusX = 3,
                    RadiusY = 3,
                };
                Canvas.SetLeft(cell, column * CellSize);
                Canvas.SetTop(cell, row * CellSize);
                PreviewCanvas.Children.Add(cell);
                _brushes[index] = brush;
            }
        }
    }

    private void ResetCanvasFit()
    {
        _canvasFitted = false;
        _canvasLayout = null;
        _userAdjustedView = false;
        DeviceCanvas.CancelPendingZoomView();
    }

    private void RenderPreview()
    {
#if DEBUG
        if (_studioBenchmarkOwnsCanvas || _studioSelectionQa)
        {
            _timer.Stop();
            return;
        }
#endif
        if (!PreparePreview() || _viewModel is null) return;
        if (DeviceCanvas.Visibility == Visibility.Visible)
        {
            DeviceCanvas.SetFrames(_viewModel.RenderDeviceFrames(_clock.Elapsed));
            StudioTimingMarkFrameApplied();
            return;
        }

        var frame = _viewModel.RenderPreview(_clock.Elapsed);
        BuildPreview();
        for (var index = 0; index < frame.Length && index < _brushes.Length; index++)
        {
            var color = frame[index];
            if (_fallbackColors[index] == color) continue;
            _brushes[index].Color = Color.FromArgb(255, color.R, color.G, color.B);
            _fallbackColors[index] = color;
        }
    }

    private void SelectAllClick(object sender, RoutedEventArgs e) => DeviceCanvas.SelectAll();

    private void ApplySelectionClick(object sender, RoutedEventArgs e)
    {
        if (_viewModel?.ApplySelectionToLayer(DeviceCanvas.Selection) == true)
            DeviceCanvas.ClearSelection();
    }

    private void ClearSelectionClick(object sender, RoutedEventArgs e) => DeviceCanvas.ClearSelection();

    private void PresetEditorClick(object sender, RoutedEventArgs e) =>
        DispatcherQueue.TryEnqueue(OpenPresetEditorForSelection);

    private void OpenPresetEditorForSelection()
    {
        if (_viewModel?.SelectedParams is { Effect: StudioEffectKind.Preset } parameters &&
            (parameters.PresetDefinition ?? StudioPresetLibrary.Find(parameters.Preset)) is { } preset)
        {
            Host?.OpenPresetEditorWindow(parameters, preset);
            return;
        }

        Host?.OpenPresetEditorWindow();
    }

    private void AddLayerClick(object sender, RoutedEventArgs e) => _viewModel?.AddLayer();

    private void AddGroupClick(object sender, RoutedEventArgs e) => _viewModel?.AddGroup();

    private void DuplicateLayerClick(object sender, RoutedEventArgs e) => _viewModel?.DuplicateLayer();

    private void MoveIntoGroupClick(object sender, RoutedEventArgs e) => _viewModel?.MoveIntoGroup();

    private void MoveToRootClick(object sender, RoutedEventArgs e) => _viewModel?.MoveToRoot();

    private void LayerDragStarting(object sender, DragItemsStartingEventArgs e)
    {
        var layer = e.Items.Count == 1 && e.Items[0] is StudioLayerRow row ? row.Layer : null;
        if (layer is null || _viewModel?.CanDragLayer(layer) != true)
        {
            e.Cancel = true;
            return;
        }

        e.Data.RequestedOperation = DataPackageOperation.Move;
        _draggedLayer = layer;
    }

    private void LayerDragOver(object sender, DragEventArgs e)
    {
        var hit = DropHitUnderPointer(e);
        var placement = ResolveDropPlacement(hit);
        e.AcceptedOperation = placement == LayerDropPlacement.None
            ? DataPackageOperation.None : DataPackageOperation.Move;
        SetDropTarget(placement == LayerDropPlacement.None ? null : hit?.Row, placement);
        ScrollLayersWhileDragging(e.GetPosition(LayerList));
        e.Handled = true;
    }

    private void LayerDrop(object sender, DragEventArgs e)
    {
        var layer = _draggedLayer;
        var hit = DropHitUnderPointer(e);
        var placement = ResolveDropPlacement(hit);
        ClearDropTarget();
        _draggedLayer = null;
        e.Handled = true;
        if (layer is null || _viewModel is not { } viewModel || hit is not { } target ||
            placement == LayerDropPlacement.None)
        {
            e.AcceptedOperation = DataPackageOperation.None;
            return;
        }

        var moved = placement switch
        {
            LayerDropPlacement.IntoGroup => viewModel.MoveLayerIntoGroup(layer, target.Row.Layer),
            LayerDropPlacement.Before => viewModel.MoveLayerRelativeTo(layer, target.Row.Layer, after: false),
            LayerDropPlacement.After => viewModel.MoveLayerRelativeTo(layer, target.Row.Layer, after: true),
            _ => false,
        };
        e.AcceptedOperation = moved ? DataPackageOperation.Move : DataPackageOperation.None;
    }

    private void LayerDragCompleted(object sender, DragItemsCompletedEventArgs args)
    {
        ClearDropTarget();
        _draggedLayer = null;
    }

    private LayerDropPlacement ResolveDropPlacement((StudioLayerRow Row, double Fraction)? hit)
    {
        if (hit is not { } target || _draggedLayer is not { } layer || _viewModel is not { } viewModel)
            return LayerDropPlacement.None;
        if (target.Row.IsGroup)
        {
            if (target.Fraction <= 0.25)
                return viewModel.CanReorderLayer(layer, target.Row.Layer)
                    ? LayerDropPlacement.Before : LayerDropPlacement.None;
            if (target.Fraction >= 0.75)
                return viewModel.CanReorderLayer(layer, target.Row.Layer)
                    ? LayerDropPlacement.After : LayerDropPlacement.None;
            return viewModel.CanDropIntoGroup(layer, target.Row.Layer)
                ? LayerDropPlacement.IntoGroup : LayerDropPlacement.None;
        }
        if (!viewModel.CanReorderLayer(layer, target.Row.Layer)) return LayerDropPlacement.None;
        return target.Fraction < 0.5 ? LayerDropPlacement.Before : LayerDropPlacement.After;
    }

    private (StudioLayerRow Row, double Fraction)? DropHitUnderPointer(DragEventArgs e)
    {
        var point = e.GetPosition(LayerList);
        for (var index = 0; index < LayerList.Items.Count; index++)
        {
            if (LayerList.ContainerFromIndex(index) is not ListViewItem container) continue;
            var bounds = container.TransformToVisual(LayerList)
                .TransformBounds(new Rect(0, 0, container.ActualWidth, container.ActualHeight));
            if (!bounds.Contains(point) || container.DataContext is not StudioLayerRow row) continue;
            var fraction = bounds.Height <= 0 ? 0.5 : (point.Y - bounds.Y) / bounds.Height;
            return (row, Math.Clamp(fraction, 0, 1));
        }

        return null;
    }

    private void SetDropTarget(StudioLayerRow? row, LayerDropPlacement placement)
    {
        if (ReferenceEquals(row, _dropRow) && _dropPlacement == placement) return;
        ClearDropTarget();
        if (row is null || placement == LayerDropPlacement.None ||
            LayerList.ContainerFromItem(HighlightRowForDrop(row, placement)) is not ListViewItem container)
            return;
        _dropRow = row;
        _dropPlacement = placement;
        _dropHint = FindDropHint(container);
        if (_dropHint is null) return;
        _dropHint.BorderBrush = (Brush)Application.Current.Resources["AccentBrush"];
        _dropHint.BorderThickness = placement switch
        {
            LayerDropPlacement.Before => new Thickness(0, 2, 0, 0),
            LayerDropPlacement.After => new Thickness(0, 0, 0, 2),
            _ => new Thickness(1),
        };
    }

    private StudioLayerRow HighlightRowForDrop(StudioLayerRow row, LayerDropPlacement placement)
    {
        if (!row.IsGroup || placement != LayerDropPlacement.After) return row;
        var rows = LayerList.Items.OfType<StudioLayerRow>().ToList();
        var index = rows.IndexOf(row);
        if (index < 0) return row;
        while (index + 1 < rows.Count && rows[index + 1].Depth > row.Depth) index++;
        return rows[index];
    }

    private void ClearDropTarget()
    {
        if (_dropHint is not null)
        {
            _dropHint.BorderBrush = null;
            _dropHint.BorderThickness = new Thickness(1);
        }
        _dropHint = null;
        _dropRow = null;
        _dropPlacement = LayerDropPlacement.None;
    }

    private void ScrollLayersWhileDragging(Point point)
    {
        _layerScrollViewer ??= FindVisualChild<ScrollViewer>(LayerList);
        if (_layerScrollViewer is not { ScrollableHeight: > 0 } viewer) return;
        const double edge = 24d;
        const double step = 28d;
        var offset = point.Y < edge
            ? Math.Max(0, viewer.VerticalOffset - step)
            : point.Y > LayerList.ActualHeight - edge
                ? Math.Min(viewer.ScrollableHeight, viewer.VerticalOffset + step)
                : viewer.VerticalOffset;
        if (Math.Abs(offset - viewer.VerticalOffset) >= 0.5)
            viewer.ChangeView(null, offset, null, disableAnimation: true);
    }

    private static T? FindVisualChild<T>(DependencyObject root) where T : DependencyObject
    {
        if (root is T match) return match;
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++)
        {
            if (FindVisualChild<T>(VisualTreeHelper.GetChild(root, index)) is { } found) return found;
        }
        return null;
    }

    private static Border? FindDropHint(DependencyObject root)
    {
        if (root is Border { Tag: "RowDropHint" } hint) return hint;
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++)
        {
            if (FindDropHint(VisualTreeHelper.GetChild(root, index)) is { } found) return found;
        }

        return null;
    }

    private void AddProfileClick(object sender, RoutedEventArgs e) => _viewModel?.AddProfile();

    private void DuplicateProfileClick(object sender, RoutedEventArgs e) => _viewModel?.DuplicateProfile();

    private void RemoveProfileClick(object sender, RoutedEventArgs e) => _viewModel?.RemoveProfile();

    private void UpdateProfileMenuState() =>
        RemoveProfileMenuItem.IsEnabled = _viewModel?.CanRemoveProfile == true;

    private void UndoClick(object sender, RoutedEventArgs e)
    {
        _historyTimer.Stop();
        _viewModel?.CommitHistory();
        _viewModel?.Undo();
    }

    private void RedoClick(object sender, RoutedEventArgs e)
    {
        _historyTimer.Stop();
        _viewModel?.CommitHistory();
        _viewModel?.Redo();
    }

    private void ToolChanged(DependencyObject sender, DependencyProperty property) =>
        DeviceCanvas.Tool = ToolPicker.SelectedIndex switch
        {
            1 => StudioCanvasTool.Pen,
            2 => StudioCanvasTool.Bucket,
            3 => StudioCanvasTool.Move,
            _ => StudioCanvasTool.Select,
        };

    private void ZoomStepChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_syncingZoomPicker) return;
        // The toolbar may initialize before the canvas it controls.
        if (sender is not ComboBox picker || DeviceCanvas is null) return;
        if (ReferenceEquals(picker.SelectedItem, _customZoomItem)) return;
        if (picker.SelectedIndex >= 0) DeviceCanvas.SetZoomStep(picker.SelectedIndex);
    }

    private void SyncZoomPicker()
    {
        if (_syncingZoomPicker) return;
        _syncingZoomPicker = true;
        try
        {
            var step = DeviceCanvas.ZoomStepIndex;
            if (step >= 0)
            {
                if (_customZoomItem is not null)
                {
                    // Removing the selected item leaves the ComboBox in a broken state.
                    if (ReferenceEquals(ZoomPicker.SelectedItem, _customZoomItem)) ZoomPicker.SelectedIndex = -1;
                    ZoomPicker.Items.Remove(_customZoomItem);
                    _customZoomItem = null;
                }
                if (ZoomPicker.SelectedIndex != step) ZoomPicker.SelectedIndex = step;
                return;
            }

            // Updating Content on the selected item does not refresh the closed
            // ComboBox, so replace the item to show the new zoom percent.
            if (_customZoomItem is not null)
            {
                if (ReferenceEquals(ZoomPicker.SelectedItem, _customZoomItem)) ZoomPicker.SelectedIndex = -1;
                ZoomPicker.Items.Remove(_customZoomItem);
            }
            _customZoomItem = new ComboBoxItem { Content = $"{DeviceCanvas.ZoomPercent:0.#}%" };
            ZoomPicker.Items.Add(_customZoomItem);
            ZoomPicker.SelectedItem = _customZoomItem;
        }
        finally
        {
            _syncingZoomPicker = false;
        }
    }

    private void OnDeviceMoved(string instanceId, double x, double y)
    {
        // Drag moved the host directly; undo can now match the old layout but not the canvas.
        _canvasLayout = null;
        _viewModel?.MoveDevice(instanceId, x, y);
    }

    private void RemoveLayerClick(object sender, RoutedEventArgs e) => _viewModel?.RemoveLayer();

    private void MoveUpClick(object sender, RoutedEventArgs e) => _viewModel?.MoveLayerUp();

    private void MoveDownClick(object sender, RoutedEventArgs e) => _viewModel?.MoveLayerDown();

    private async void SaveClick(object sender, RoutedEventArgs e)
    {
        if (_viewModel is null) return;
        await _viewModel.SaveAsync();
    }

    private async void LoadClick(object sender, RoutedEventArgs e)
    {
        if (_viewModel is null) return;
        if (_editorLoad is { IsCompleted: false }) return;
        if (_viewModel.HasSavedProject) await (_editorLoad = LoadSavedProjectAsync());
        else await _viewModel.LoadAsync();
    }

    private async void ImportClick(object sender, RoutedEventArgs e)
    {
        if (_viewModel is null) return;
        var picker = new FileOpenPicker
        {
            SuggestedStartLocation = PickerLocationId.DocumentsLibrary,
        };
        picker.FileTypeFilter.Add(OpenSynapse.Core.Lighting.StudioChromaFileService.Extension);
        picker.FileTypeFilter.Add(StudioPresetCodec.Extension);
        picker.FileTypeFilter.Add(".json");
        picker.FileTypeFilter.Add(".zip");
        picker.FileTypeFilter.Add(".xml");
        Host.InitializePicker(picker);
        var file = await picker.PickSingleFileAsync();
        if (file is not null && !string.IsNullOrWhiteSpace(file.Path))
        {
            if (string.Equals(System.IO.Path.GetExtension(file.Path), StudioPresetCodec.Extension,
                    StringComparison.OrdinalIgnoreCase))
            {
                _viewModel.CommitHistory();
                await _viewModel.ImportPresetAsync(file.Path);
                return;
            }

            ResetCanvasFit();
            var imported = await _viewModel.ImportChromaAsync(file.Path);
            if (imported is { Issues.Count: > 0 })
            {
                await ShowImportIssuesAsync(imported);
            }
        }
    }
    /// <summary>Chroma shows what import changed; a bare count hides dropped or remapped devices.</summary>
    private async Task ShowImportIssuesAsync(OpenSynapse.Core.Lighting.StudioImportResult result)
    {
        var lines = result.Issues
            .GroupBy(issue => issue.Kind)
            .Select(group => AppStrings.FormatText(
                "LightingStudioImportIssueLine",
                AppStrings.Text($"LightingStudioImportIssue{group.Key}"),
                group.Count()))
            .ToArray();
        var dialog = new ContentDialog
        {
            Title = AppStrings.FormatText("LightingStudioImportIssuesTitle", result.Issues.Count),
            Content = new TextBlock
            {
                Text = string.Join(Environment.NewLine, lines),
                TextWrapping = TextWrapping.Wrap,
            },
            CloseButtonText = AppStrings.Text("LightingStudioImportIssuesClose"),
            XamlRoot = XamlRoot,
        };
        await dialog.ShowAsync();
    }
    private async void ExportChromaClick(object sender, RoutedEventArgs e)
    {
        if (_viewModel is null) return;
        var profileIds = await PickExportProfilesAsync();
        if (profileIds is null) return;
        var picker = new FileSavePicker
        {
            SuggestedStartLocation = PickerLocationId.DocumentsLibrary,
            SuggestedFileName = "chroma-studio-profiles",
        };
        picker.FileTypeChoices.Add(
            AppStrings.Text("LightingStudioChromaFileType"),
            [OpenSynapse.Core.Lighting.StudioChromaFileService.Extension]);
        Host.InitializePicker(picker);
        var file = await picker.PickSaveFileAsync();
        if (file is not null && !string.IsNullOrWhiteSpace(file.Path))
        {
            _viewModel.ExportChroma(file.Path, profileIds);
        }
    }
    /// <summary>Chroma exports the profiles the user ticks; a single profile needs no dialog.</summary>
    private async Task<IReadOnlyList<string>?> PickExportProfilesAsync()
    {
        if (_viewModel is null) return null;
        var profiles = _viewModel.Profiles;
        if (profiles.Count <= 1) return profiles.Select(profile => profile.Id).ToArray();
        var boxes = profiles
            .Select(profile => new CheckBox { Content = profile.Title, IsChecked = true, Tag = profile.Id })
            .ToArray();
        var panel = new StackPanel { Spacing = 6 };
        foreach (var box in boxes) panel.Children.Add(box);
        var dialog = new ContentDialog
        {
            Title = AppStrings.Text("LightingStudioExportProfilesTitle"),
            Content = new ScrollViewer { Content = panel, MaxHeight = 360 },
            PrimaryButtonText = AppStrings.Text("LightingStudioExportProfilesConfirm"),
            CloseButtonText = AppStrings.Text("LightingStudioImportIssuesClose"),
            DefaultButton = ContentDialogButton.Primary,
            XamlRoot = XamlRoot,
        };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary) return null;
        var ids = boxes.Where(box => box.IsChecked == true).Select(box => (string)box.Tag).ToArray();
        return ids.Length == 0 ? null : ids;
    }
    private void NewClick(object sender, RoutedEventArgs e) => _viewModel?.NewDocument();

    private void BindInspector()
    {
        if (_viewModel?.IsEditing != true || InspectorPanel.Visibility != Visibility.Visible) return;
        _bindingInspector = true;
        try
        {
            var parameters = _viewModel.SelectedParams;
            if (parameters?.Effect == StudioEffectKind.Ambient)
            {
                Inspector.AmbientLayerScope = _viewModel.AmbientLayerScope;
                Inspector.CanUseCurrentAmbientDevice = _viewModel.CanUseCurrentAmbientDevice;
            }
            if (Host is not null) Inspector.CaptureRegion = _captureSavePending
                ? _pendingCaptureRegion : Host.BehaviorSettings.AmbientCaptureRegion;
            if (ReferenceEquals(Inspector.Parameters, parameters)) Inspector.Refresh();
            else Inspector.Parameters = parameters;
        }
        finally { _bindingInspector = false; }
    }
}
