using OpenSynapse.Core.Lighting;

namespace OpenSynapse.App.ViewModels;

public sealed partial class LightingStudioViewModel
{
    private readonly StudioDocumentSession _documents;
    private StudioProject? _replay => _playback._replay;
    private StudioProfile? _replaySelected => _playback._replaySelected;
    private StudioProfile? _replayProfile => _playback._replayProfile;
    private StudioScene? _replayScene => _playback._replayScene;
    private int _editorLoadedAt;
    private bool _editorFromPlayback;
    internal bool EditorReady { get; set; } = true;
    internal Action<string>? StudioLog { set { _documents.Log = value; _playback.Log = value; } }
    internal static bool HasAppliedProject => StudioDocumentSession.Files.HasPlayback;
    internal bool HasStartupReplay => _playback.HasStartupReplay;
    public bool HasSavedProject => StudioDocumentSession.Files.HasEditor;
    private StudioProject PlaybackProject => _replay ?? _project;
    internal StudioProfile? OutputSnapshot => _playback.OutputSnapshot;

    private void QueueEditorSave()
    {
        if (EditorReady && !_updatingOnboardSlotSelection) _documents.Edited(_project);
    }

    public async Task SaveAsync()
    {
        if (EditorReady && await _documents.SaveAsync(_project, manual: true))
            StatusText = AppStrings.FormatText("LightingStudioStatusSaved", StudioDocumentSession.Files.EditorPath);
    }

    public Task<bool> LoadAsync() => LoadDocumentAsync(playback: false);

    internal async Task<bool> LoadDocumentAsync(bool playback)
    {
        if (_onboardSlotWritePending) return false;
        if (!HasSavedProject)
        {
            StatusText = AppStrings.Text("LightingStudioStatusNoSave");
            return false;
        }
        try
        {
            if (await _documents.LoadAsync(playback) is not { } loaded || _onboardSlotWritePending ||
                _disposed != 0 || playback && StartupReplaySuperseded) return false;
            var (project, source) = loaded;
            ReconcileKeyboards(project);
            if (playback)
            {
                _playback.UseManualSnapshot(project, fromDisk: true);
            }
            else
            {
                _editorFromPlayback = source.StartsWith(StudioDocumentSession.Files.PlaybackPath, StringComparison.OrdinalIgnoreCase);
                _editorLoadedAt = _documents.Revision;
                ApplyProject(project);
                StatusText = AppStrings.FormatText("LightingStudioStatusLoaded", source);
            }
            _documents.Log?.Invoke($"Loaded {Path.GetFileName(source)}: profiles={project.Profiles.Count}, bindings={project.OnboardProfileBindings.Count}.");
            return true;
        }
        catch (Exception error) when (IsExpected(error))
        {
            StatusText = AppStrings.FormatText("LightingStudioStatusLoadFailed", error.Message);
            _documents.Log?.Invoke($"Studio load failed (playback={playback}): {error.Message}");
            return false;
        }
    }

    private void SelectPlaybackProfile(StudioProfile? profile) => _playback.SelectPlaybackProfile(profile);
    private void EndReplay() => _playback.EndReplay();
    private async Task SaveAppliedProjectAsync()
    {
        await _documents.SaveAsync(_project);
        await _playback.PersistAppliedAsync();
    }
}
