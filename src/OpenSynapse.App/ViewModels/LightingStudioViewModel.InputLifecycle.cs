using OpenSynapse.Windows.Lighting;

namespace OpenSynapse.App.ViewModels;

public sealed partial class LightingStudioViewModel
{
    private bool _previewActive;
    private bool _applyingOutput;

    private StudioInputSources RequiredInputSources()
    {
        var sources = StudioInputSources.None;
        if ((_profileEffect ?? CurrentProfile) is not { } profile) return sources;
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
        _ = EnsureInputAsync();
    }

    private async Task EnsureInputAsync()
    {
        if (_inputSampler is null || _disposed != 0) return;
        // The preview can remain visible behind a game. It must not reopen the
        // old project's capture after a lighting rule has taken over.
        var liveOutput = IsApplied && HasAvailableOutput(_activeScope);
        var sources = !RuleOwnsLighting && IsExternalLightingActive?.Invoke() != true &&
            ((_previewActive && _profileLighting is null) || liveOutput || _applyingOutput)
            ? RequiredInputSources() : StudioInputSources.None;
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
