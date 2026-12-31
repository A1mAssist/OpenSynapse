using System.Diagnostics;
using Microsoft.UI.Xaml;
using OpenSynapse.Core.Lighting;

namespace OpenSynapse.App.Views;

public sealed partial class LightingStudioPage
{
    private bool _canvasFitted;
    private bool _fitting;
    private bool _fitOnResizePending;
    private bool _userAdjustedView;
    private (string? ProfileId, (string Id, double X, double Y, int Rotation)[] Placements)? _canvasLayout;

    private void SelectCanvasDevice(string instanceId)
    {
        if (_viewModel is not { } studio || string.IsNullOrEmpty(instanceId)) return;
        if (studio.Devices.FirstOrDefault(option =>
            StudioLedSelection.SameInstance(option.EffectiveInstanceId, instanceId)) is { } device)
            studio.SelectedDevice = device;
    }

    private void RefreshCanvas()
    {
        if (_viewModel is null) return;
        var timingStarted = Stopwatch.GetTimestamp();
        var visuals = _viewModel.DeviceVisuals;
#if DEBUG
        var dumpPath = Environment.GetEnvironmentVariable("OPENSSYNAPSE_STUDIO_DUMP");
        if (!string.IsNullOrEmpty(dumpPath))
        {
            File.AppendAllText(dumpPath,
                $"{Environment.NewLine}page visuals={visuals.Count} selected={_viewModel.SelectedDevice?.Name} canvas={DeviceCanvas.Visibility}");
        }
#endif
        if (visuals.Count == 0)
        {
            _canvasLayout = null;
            DeviceCanvas.Visibility = Visibility.Collapsed;
            FallbackPreview.Visibility = Visibility.Visible;
            StudioTimingMarkRefresh(timingStarted, visuals, "empty");
            return;
        }

        var profile = _viewModel.Profile;
        DeviceCanvas.Profile = profile;
        var placements = profile?.Devices.Select(placement =>
            (placement.InstanceId, placement.X, placement.Y, placement.Rotation)).ToArray() ?? [];
        if (DeviceCanvas.Visibility == Visibility.Visible &&
            _canvasLayout is { } previous && previous.ProfileId == profile?.Id &&
            previous.Placements.AsSpan().SequenceEqual(placements) &&
            DeviceCanvas.Devices.SequenceEqual(visuals, ReferenceEqualityComparer.Instance))
        {
            DeviceCanvas.SetActiveDevice(_viewModel.SelectedDevice?.EffectiveInstanceId);
            return;
        }

        DeviceCanvas.Devices = visuals.ToArray();
        DeviceCanvas.Refresh();
        DeviceCanvas.SetActiveDevice(_viewModel.SelectedDevice?.EffectiveInstanceId);
        _canvasLayout = (profile?.Id, placements);
        DeviceCanvas.Visibility = Visibility.Visible;
        FallbackPreview.Visibility = Visibility.Collapsed;
        StudioTimingMarkRefresh(timingStarted, visuals, "build");
        // Layout, resize and resume share one queued fit; manual pan/zoom wins.
        _canvasFitted = true;
        QueueCanvasFitOnResize();
    }

    private void ResetCanvasFit()
    {
        _canvasFitted = false;
        _canvasLayout = null;
        _userAdjustedView = false;
        DeviceCanvas.CancelPendingZoomView();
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

    private void ApplyRegionHighlight()
    {
        if (_viewModel is null)
        {
            DeviceCanvas.ClearRegionHighlight();
            return;
        }

        if (_viewModel.SelectedRegionChoice?.Region is not { } region)
        {
            DeviceCanvas.ClearRegionHighlight();
            return;
        }

        var cells = new List<StudioLedRef>();
        foreach (var target in region.Devices)
        {
            var visual = _viewModel.DeviceVisuals.FirstOrDefault(item =>
                StudioLedSelection.SameInstance(item.InstanceId, target.InstanceId));
            if (visual is null) continue;
            foreach (var led in target.Leds)
            {
                var cell = StudioLedSelection.CellFor(visual, led.Row, led.Col);
                if (StudioLedSelection.IndexOfCell(cells, cell) < 0) cells.Add(cell);
            }
        }

        DeviceCanvas.HighlightRegion(cells);
    }
}
