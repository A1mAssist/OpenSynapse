using OpenSynapse.Core.Lighting;
using OpenSynapse.Windows.Lighting;

namespace OpenSynapse.App.ViewModels;

public sealed partial class LightingStudioViewModel
{
    private bool _previewActive;
    private readonly Guid _previewInputOwner = Guid.NewGuid();
    private StudioInputSources _previewSources;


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
        _previewSources = _inputSampler is not null && _disposed == 0 && _previewActive && HasPreviewTarget &&
            !RuleOwnsLighting && _profileLighting is null && IsExternalLightingActive?.Invoke() != true
                ? RequiredInputSources(CurrentProfile) : StudioInputSources.None;
        return _playback.SetPreviewSourcesAsync(_previewInputOwner, _previewSources);
    }
}
