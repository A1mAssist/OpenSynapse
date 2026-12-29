using OpenSynapse.Core.Lighting;
using OpenSynapse.Windows.Lighting;

namespace OpenSynapse.App.ViewModels;

public sealed partial class LightingStudioViewModel
{
    private bool _previewActive;
    private bool _applyingOutput;
    private StudioInputSources _previewSources;
    private Task? _inputStop;

    private bool HasPreviewTarget => Devices.Any(device => device.HasMatrix && ScopeIncludes(PendingScope, device));

    private StudioEffectInput SamplePreviewInput(int rows, int columns) =>
        _previewSources == StudioInputSources.None ? default : _inputSampler!.Sample(rows, columns, _previewSources);

    private static StudioInputSources RequiredInputSources(StudioProfile? profile)
    {
        var sources = StudioInputSources.None;
        if (profile is null) return sources;
        foreach (var layer in profile.EnumerateLayers())
        {
            if (layer.IsGroup || !layer.Visible || layer.Opacity <= 0) continue;
            if (layer.Regions.Count == 0) sources |= StudioInputSampler.RequiredSources(layer.Params);
            foreach (var region in layer.Regions)
                if (region.Devices.Count != 0) sources |= StudioInputSampler.RequiredSources(region.Params);
        }
        return sources;
    }

    internal void SetPreviewActive(bool active)
    {
        if (_disposed != 0 || _previewActive == active) return;
        _previewActive = active;
        UpdateOnboardProfileWatch();
        if (active) _ = LoadDeviceImagesAsync();
        else _imagesCancellation?.Cancel();
        if (OutputSnapshot is not null && _profileLighting is null) _ = EnsureMediaSamplerAsync();
        _ = EnsureInputAsync();
    }

    private Task EnsureInputAsync()
    {
        if (_inputSampler is null || _disposed != 0) return Task.CompletedTask;
        // The preview can remain visible behind a game. It must not reopen the
        // old project's capture after a lighting rule has taken over.
        var sources = _previewSources = StudioInputSources.None;
        if (!RuleOwnsLighting && IsExternalLightingActive?.Invoke() != true)
        {
            var live = _applyingOutput || (IsApplied && HasAvailableOutput(_activeScope));
            if (live) sources = RequiredInputSources(OutputSnapshot ?? CurrentProfile);
            if (_previewActive && _profileLighting is null && HasPreviewTarget)
                _previewSources = live && OutputSnapshot is null ? sources : RequiredInputSources(CurrentProfile);
            sources |= _previewSources;
        }
        if (sources != StudioInputSources.None)
        {
            _inputStop = null;
            return _inputSampler.StartAsync(sources, CancellationToken.None).AsTask();
        }
        // Edits without a capture consumer must not repeatedly tear down both adapters.
        if (_inputStop is { IsFaulted: false, IsCanceled: false }) return _inputStop;
        return _inputStop = _inputSampler.StopAsync().AsTask();
    }
}
