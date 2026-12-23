using OpenSynapse.App.ViewModels;

namespace OpenSynapse.App.Views;

public sealed partial class LightingStudioPage
{
    /// <summary>
    /// Replays the effect that was live when the app last exited. The page stays
    /// hidden; the hardware pump does not need the window.
    /// </summary>
    internal async Task<bool> RestoreAppliedEffectAsync()
    {
        if (_viewModel is null || !LightingStudioViewModel.HasAppliedProject)
        {
            return false;
        }

        var studio = _viewModel;
        if (!await studio.LoadDocumentAsync(playback: true) || studio != _viewModel) return false;
        await (_editorLoad ??= LoadSavedProjectAsync());
        if (studio != _viewModel || !studio.HasStartupReplay) return false;
        await studio.ApplyAsync();
        return studio.IsApplied || studio.HasSuspendedOutput;
    }
}
