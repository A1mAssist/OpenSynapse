using OpenSynapse.Core.Lighting;

namespace OpenSynapse.App.ViewModels;

public sealed partial class LightingStudioViewModel
{
    private readonly StudioDocumentSession _documents;
    private StudioProject? _replay;
    private StudioProfile? _replaySelected;
    private StudioProfile? _replayProfile;
    private StudioScene? _replayScene;
    private bool _replayFromDisk;
    private int _editorLoadedAt;
    private bool _editorFromPlayback;
    internal bool EditorReady { get; set; } = true;
    internal Action<string>? StudioLog { set => _documents.Log = value; }
    internal static bool HasAppliedProject => StudioDocumentSession.Files.HasPlayback;
    internal bool HasStartupReplay => _replay is not null;
    public bool HasSavedProject => StudioDocumentSession.Files.HasEditor;
    private StudioProject PlaybackProject => _replay ?? _project;
    internal StudioProfile? OutputSnapshot => _profileEffect ?? _replayProfile;
    private StudioOutputScope ManualScope => _replayProfile?.OutputScope ?? PendingScope;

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
                _replay = project;
                _replayFromDisk = true;
                SelectPlaybackProfile(project.SelectedProfile!);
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

    private void SelectPlaybackProfile(StudioProfile? profile)
    {
        _replaySelected = profile;
        _replayScene = profile is not null && _replay?.SelectedProfile == profile ? _replay.PlaybackScene : null;
        _replayProfile = _replayScene is { } scene ? StudioSceneRenderer.BuildProfile(scene, profile) : profile;
        _layerCache.Clear();
        InvalidateWorld();
        _ = EnsureMediaSamplerAsync();
    }

    private void EndReplay()
    {
        _replay = null;
        _replayFromDisk = false;
        SelectPlaybackProfile(null);
    }

    private void FreezeManualOutput(StudioProject project)
    {
        _replay = project;
        _replayFromDisk = false;
        SelectPlaybackProfile(project.SelectedProfile);
    }

    private async Task SaveAppliedProjectAsync()
    {
        if (_disposed != 0 || _replayFromDisk || _profileLighting is not null) return;
        var snapshot = PlaybackProject;
        var editor = _documents.SaveAsync(_project);
        var playback = _documents.SaveAsync(snapshot, _appliedScope, _replay is not null ? _replayScene : _activeScene);
        await Task.WhenAll(editor, playback);
    }

    private async Task ClearAppliedProjectAsync()
    {
        EndReplay();
        ClearPendingOnboardApply();
        await _documents.StopAsync(_editorFromPlayback ? _project : null);
    }
}
