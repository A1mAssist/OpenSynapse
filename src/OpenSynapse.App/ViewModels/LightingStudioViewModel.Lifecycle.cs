namespace OpenSynapse.App.ViewModels;

public sealed partial class LightingStudioViewModel
{
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        _importCancellation?.Cancel();
        _documents.Shutdown();
        _playback.Changed -= OnPlaybackChanged;
        _playback.InputObserved -= OnHidInputObserved;
        _playback.OnboardFollowed -= OnPlaybackFollowed;
        _ = _playback.SetPreviewSourcesAsync(_previewInputOwner, OpenSynapse.Windows.Lighting.StudioInputSources.None);
        StopOnboardProfileWatch();
        if (_onboardProfileTimer is { } timer) timer.Tick -= OnOnboardProfileTimerTick;
        _onboardSlotWriteCancellation?.Cancel();
        ClearPendingOnboardApply();
        DetachProfile(_project.SelectedProfile);
        foreach (var row in LayerRows) row.Layer.PropertyChanged -= OnLayerPropertyChanged;
        CancelMediaLoads();
        CancelVisualLoad(ref _visualCancellation);
        CancelVisualLoad(ref _visualsCancellation);
        Interlocked.Exchange(ref _imagesCancellation, null)?.Cancel();
        _visualLoader.Dispose();
        _layerCache.Clear();
        _previewLayers = [];
        _previewKeys.Clear();
        _hiddenWorldKeys.Clear();
        _previewClocks.Clear();
        _world.Update(null);
        if (_ownsPlayback) _ = _playback.DisposeAsync().AsTask();
    }

    private static void CancelVisualLoad(ref CancellationTokenSource? source)
    {
        using var previous = Interlocked.Exchange(ref source, null);
        previous?.Cancel();
    }


}
