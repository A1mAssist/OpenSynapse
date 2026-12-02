using Microsoft.UI.Xaml;

namespace OpenSynapse.App.Views;

public sealed partial class LightingStudioPage
{
    private bool _previewSuspended;
    private bool _resumePreviewTimer;

    private bool CanPreview => IsLoaded && Visibility == Visibility.Visible &&
        !_previewSuspended && Host?.IsMainWindowVisible != false;

    private void StartPreviewTimer()
    {
        if (CanPreview) _timer.Start();
        else _resumePreviewTimer = true;
    }

    /// <summary>
    /// Hiding to the tray does not unload the cached page, so the 60fps preview
    /// clock would keep the UI thread busy with no visible consumer.
    /// </summary>
    internal void SetPreviewSuspended(bool suspended)
    {
        if (suspended || !IsLoaded || Visibility != Visibility.Visible)
        {
            if (!_previewSuspended) _resumePreviewTimer = _timer.IsEnabled;
            _previewSuspended = true;
            _viewModel?.SetPreviewActive(false);
            StopStudioTiming();
            _timer.Stop();
            return;
        }

        _previewSuspended = false;
        _viewModel?.SetPreviewActive(CanPreview);
        if (!CanPreview || _viewModel is null) return;
        StartStudioTimingIfRequested();
        StudioTimingAttachViewModel();
        if (_resumePreviewTimer)
        {
            _resumePreviewTimer = false;
            StartPreviewTimer();
        }
        RenderPreview();
    }

    internal void Shutdown()
    {
        StopStudioTiming();
        _timer.Stop();
        _historyTimer.Stop();
        _captureSaveTimer.Stop();
        if (_viewModel is { } viewModel)
        {
            viewModel.CommitHistory();
            viewModel.Dispose();
        }
        _viewModel = null;
        _inputSampler = null;
    }
}
