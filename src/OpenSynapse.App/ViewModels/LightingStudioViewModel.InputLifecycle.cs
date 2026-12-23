using OpenSynapse.Core.Lighting;
using OpenSynapse.Windows.Lighting;

namespace OpenSynapse.App.ViewModels;

public sealed partial class LightingStudioViewModel
{
    private bool _previewActive;
    private bool _applyingOutput;

    private static StudioInputSources RequiredInputSources(StudioProfile? profile)
    {
        var sources = StudioInputSources.None;
        if (profile is null) return sources;
        foreach (var layer in profile.EnumerateLayers().Where(layer => !layer.IsGroup))
        {
            sources |= StudioInputSampler.RequiredSources(layer.Params);
            foreach (var region in layer.Regions)
                sources |= StudioInputSampler.RequiredSources(region.Params);
        }
        return sources;
    }

    internal void SetPreviewActive(bool active)
    {
        if (_previewActive == active) return;
        _previewActive = active;
        if (OutputSnapshot is not null && _profileLighting is null) _ = EnsureMediaSamplerAsync();
        _ = EnsureInputAsync();
    }

    private async Task EnsureInputAsync()
    {
        if (_inputSampler is null || _disposed != 0) return;
        // The preview can remain visible behind a game. It must not reopen the
        // old project's capture after a lighting rule has taken over.
        var sources = StudioInputSources.None;
        if (!RuleOwnsLighting && IsExternalLightingActive?.Invoke() != true)
        {
            var live = _applyingOutput || (IsApplied && HasAvailableOutput(_activeScope));
            if (live) sources = RequiredInputSources(OutputSnapshot ?? CurrentProfile);
            if (_previewActive && _profileLighting is null && (!live || OutputSnapshot is not null))
                sources |= RequiredInputSources(CurrentProfile);
        }
        if (sources != StudioInputSources.None)
        {
            await _inputSampler.StartAsync(sources, CancellationToken.None);
        }
        else
        {
            await _inputSampler.StopAsync();
        }
    }
}
