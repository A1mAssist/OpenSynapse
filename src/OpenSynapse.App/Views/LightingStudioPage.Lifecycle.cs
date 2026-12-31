using Microsoft.UI.Xaml;

namespace OpenSynapse.App.Views;

public sealed partial class LightingStudioPage
{
    private bool _previewSuspended = true;
    private bool _windowPreviewSuspended;
    private bool _studioPageActive;
    private bool _animatePreview;
    private bool _previewDirty;
    private bool _canvasDirty;
    private bool _regionDirty;
    private bool _inspectorDirty;

    private bool IsPreviewVisible => _studioPageActive && !_windowPreviewSuspended && IsLoaded &&
        Visibility == Visibility.Visible && Host?.IsMainWindowVisible != false;

    private bool CanPreview => !_previewSuspended && IsPreviewVisible;

    private void StartPreview()
    {
        _clock.Restart();
        _animatePreview = true;
        RequestPreview();
    }

    // A single edit or discovery pass can raise many notifications. Rebuild only the final state.
    private void RequestPreview(bool canvas = false, bool region = false, bool inspector = false)
    {
#if OPENSYNAPSE_PRIVATE_QA
        if (_studioBenchmarkOwnsCanvas || _studioSelectionQa) return;
#endif
        if (!CanPreview) return;
        _canvasDirty |= canvas;
        _regionDirty |= canvas || region;
        _inspectorDirty |= inspector;
        _previewDirty = true;
        if (!_timer.IsEnabled) _timer.Start();
    }

    private bool PreparePreview()
    {
        if (_viewModel is null || !CanPreview)
        {
            PausePreview();
            return false;
        }
        if (!_previewDirty) return true;
        _previewDirty = false;
        if (!_animatePreview || !_viewModel.NeedsPreviewTimer) _timer.Stop();
        if (_canvasDirty)
        {
            _canvasDirty = false;
            RefreshCanvas();
        }
        if (_regionDirty)
        {
            _regionDirty = false;
            ApplyRegionHighlight();
        }
        if (_inspectorDirty)
        {
            _inspectorDirty = false;
            BindInspector();
        }
        return true;
    }

    /// <summary>
    /// Hiding to the tray does not unload the cached page, so the 60fps preview
    /// clock would keep the UI thread busy with no visible consumer.
    /// </summary>
    internal void SetPreviewSuspended(bool suspended)
    {
        _windowPreviewSuspended = suspended;
        UpdatePreviewActivity();
    }

    private void PausePreview()
    {
        if (_previewSuspended) return;
        _previewSuspended = true;
        _timer.Stop();
        StopStudioTiming();
#if OPENSYNAPSE_PRIVATE_QA
        _studioBenchmark?.Stop();
#endif
        _viewModel?.SetPreviewActive(false);
    }

    private void UpdatePreviewActivity()
    {
        if (!IsPreviewVisible)
        {
            PausePreview();
            return;
        }

        if (!_previewSuspended || _viewModel is null) return;
        _previewSuspended = false;
        _viewModel.SetPreviewActive(true);
        StartStudioTimingIfRequested();
        StudioTimingAttachViewModel();
        RequestPreview(canvas: true, inspector: true);
        QueueCanvasFitOnResize();
    }

    internal void Shutdown()
    {
        PausePreview();
        _animatePreview = false;
        _clock.Reset();
        _historyTimer.Stop();
        SavePendingCaptureRegion();
        if (_viewModel is { } viewModel)
        {
            viewModel.CommitHistory();
            viewModel.DocumentChanged -= OnDocumentChanged;
            viewModel.PropertyChanged -= OnStudioPropertyChanged;
            viewModel.Dispose();
        }
        _viewModel = null;
        _inputSampler = null;
        DataContext = null;
        Inspector.Parameters = null;
    }
}
