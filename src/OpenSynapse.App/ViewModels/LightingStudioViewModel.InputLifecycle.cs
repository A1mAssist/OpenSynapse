using OpenSynapse.Windows.Lighting;

namespace OpenSynapse.App.ViewModels;

public sealed partial class LightingStudioViewModel
{
    private bool _previewActive;
    private bool _applyingOutput;

    internal void SetPreviewActive(bool active)
    {
        if (_previewActive == active) return;
        _previewActive = active;
        _ = EnsureInputAsync();
    }

    private async Task EnsureInputAsync()
    {
        if (_inputSampler is null || _disposed != 0) return;
        // Hardware output shares this sampler and must survive a hidden preview.
        var sources = _previewActive || IsApplied || _applyingOutput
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
