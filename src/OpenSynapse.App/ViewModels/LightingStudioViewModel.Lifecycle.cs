namespace OpenSynapse.App.ViewModels;

public sealed partial class LightingStudioViewModel
{
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        _importCancellation?.Cancel();
        _packOutputs.Release();
        _documents.Shutdown();
        if (_hidRouter is not null)
        {
            _hidRouter.WriteFailed -= OnOutputWriteFailed;
            _hidRouter.RestoreFailed -= OnHidRestoreFailed;
            _hidRouter.InputObserved -= OnHidInputObserved;
        }
        if (_argbRouter is not null)
        {
            _argbRouter.WriteFailed -= OnOutputWriteFailed;
            _argbRouter.RestoreFailed -= OnHidRestoreFailed;
        }
        if (_headsetRouter is not null)
        {
            _headsetRouter.WriteFailed -= OnOutputWriteFailed;
            _headsetRouter.RestoreFailed -= OnHidRestoreFailed;
        }
        if (_chromaRouter is not null)
        {
            _chromaRouter.WriteFailed -= OnOutputWriteFailed;
            _chromaRouter.RestoreFailed -= OnHidRestoreFailed;
        }
        if (_iotRouter is not null)
        {
            _iotRouter.WriteFailed -= OnOutputWriteFailed;
            _iotRouter.RestoreFailed -= OnHidRestoreFailed;
        }
        if (_asrockRouter is not null)
        {
            _asrockRouter.WriteFailed -= OnOutputWriteFailed;
            _asrockRouter.RestoreFailed -= OnHidRestoreFailed;
        }
        if (_coolingPadRouter is not null)
        {
            _coolingPadRouter.WriteFailed -= OnOutputWriteFailed;
            _coolingPadRouter.RestoreFailed -= OnHidRestoreFailed;
        }
        if (_lighting is not null) _lighting.RestoreFailed -= OnHidRestoreFailed;
        StopOnboardProfileWatch();
        if (_onboardProfileTimer is { } onboardTimer)
        {
            onboardTimer.Tick -= OnOnboardProfileTimerTick;
            _onboardProfileTimer = null;
        }
        _onboardSlotSnapshots.Clear();
        _onboardSlotWriteCancellation?.Cancel();
        ClearPendingOnboardApply();
        DetachProfile(_project.SelectedProfile);
        foreach (var row in LayerRows) row.Layer.PropertyChanged -= OnLayerPropertyChanged;
        CancelMediaLoads();
        CancelVisualLoad(ref _visualCancellation);
        CancelVisualLoad(ref _visualsCancellation);
        Interlocked.Exchange(ref _imagesCancellation, null)?.Cancel();
        _visualLoader.Dispose();
        _ = ReleaseOutputWorldAsync();
        if (_inputSampler is { } sampler) _ = sampler.DisposeAsync().AsTask();
        if (_hidRouter is not null) _ = _hidRouter.DisposeAsync().AsTask();
        if (_argbRouter is not null) _ = _argbRouter.DisposeAsync().AsTask();
        if (_headsetRouter is not null) _ = _headsetRouter.DisposeAsync().AsTask();
        if (_chromaRouter is not null) _ = _chromaRouter.DisposeAsync().AsTask();
        if (_coolingPadRouter is not null) _ = _coolingPadRouter.DisposeAsync().AsTask();
        if (_iotRouter is not null) _ = _iotRouter.DisposeAsync().AsTask();
        if (_asrockRouter is not null) _ = _asrockRouter.DisposeAsync().AsTask();
        _layerCache.Clear();
        _previewLayers = [];
        _previewKeys.Clear();
        _hiddenWorldKeys.Clear();
        _previewClocks.Clear();
        _world.Update(null);
        _loadedMedia.Clear();
        _loadedChroma.Clear();
        _source = null;
        _appliedBlade = null;
    }

    private static void CancelVisualLoad(ref CancellationTokenSource? source)
    {
        using var previous = Interlocked.Exchange(ref source, null);
        previous?.Cancel();
    }

    private async Task ReleaseOutputWorldAsync()
    {
        // Another stop can own the pump after taking its cancellation source; wait for that owner too.
        await _outputLifecycleGate.WaitAsync().ConfigureAwait(false);
        try { await StopOutputPumpAsync().ConfigureAwait(false); }
        catch (Exception exception)
        {
            System.Diagnostics.Debug.WriteLine($"studio output shutdown failed: {exception}");
        }
        finally
        {
            _outputWorld.Update(null);
            _outputLifecycleGate.Release();
        }
    }
}
