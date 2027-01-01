using OpenSynapse.Core.Lighting;
using OpenSynapse.Core.Profiles;
using OpenSynapse.Windows.Lighting;

namespace OpenSynapse.App.ViewModels;

/// <summary>Serializes manual playback, startup replay and temporary lighting owners.</summary>
public sealed partial class LightingStudioViewModel
{
    private StudioOutputScope? _suspendedOutputScope => _playback._suspendedOutputScope;
    private bool _waitingForDevices => _playback._waitingForDevices;
    private ProfileStudioLighting? _profileLighting => _playback._profileLighting;
    private StudioProfile? _profileEffect => _playback._profileEffect;
    internal bool HasSuspendedOutput => _playback.HasSuspendedOutput;
    internal bool HasProfileEffect => _playback.HasProfileEffect;
    internal bool HasManualOutput => _playback.HasManualOutput;
    internal bool StartupReplaySuperseded => _playback.StartupReplaySuperseded;
    internal bool IsManualReplayPending => _playback.IsManualReplayPending;
    internal Func<bool>? IsRuleLightingActive { get => _playback.IsRuleLightingActive; set => _playback.IsRuleLightingActive = value; }
    internal Func<bool>? IsExternalLightingActive { get => _playback.IsExternalLightingActive; set => _playback.IsExternalLightingActive = value; }
    private bool RuleOwnsLighting => IsRuleLightingActive?.Invoke() == true && _profileEffect is null;
    internal Func<Task>? BeforeApply { get => _playback.BeforeApply; set => _playback.BeforeApply = value; }

    public async Task ApplyAsync(bool userInitiated = false)
    {
        if (userInitiated && !EditorReady) return;
        var project = _project;
        var profile = SelectedProfile;
        var snapshot = userInitiated ? StudioProjectCodec.Deserialize(
            StudioProjectCodec.SerializePlayback(project, PendingScope, _activeScene)) : null;
        if (userInitiated && BeforeApply is { } before) await before();
        if (_disposed != 0 || userInitiated && (project != _project || profile != SelectedProfile)) return;
        _playback.OnboardBindingTarget = OnboardBindingTarget;
        await _playback.ApplyAsync(snapshot, userInitiated);
        if (!userInitiated || project != _project || _disposed != 0) return;
        foreach (var binding in _playback.PlaybackProject.OnboardProfileBindings)
            if (_project.Profiles.Any(p => p.Id == binding.StudioProfileId))
                _project.SetOnboardBinding(binding.DeviceId, binding.ProductId, binding.OnboardProfileId, binding.StudioProfileId);
        await _documents.SaveAsync(_project);
        NotifyOnboardBindingChanged();
    }

    internal Task RebindManualOutputAsync(bool retryOnly = false) => _playback.RebindManualOutputAsync(retryOnly);
    internal Task<bool> RearmOutputAfterWakeAsync() => _playback.RearmOutputAfterWakeAsync();
    internal Task<string?> SetProfileLightingAsync(ProfileStudioLighting? lighting, bool defer) => _playback.SetProfileLightingAsync(lighting, defer);
    internal Task SuspendForExternalAsync() => _playback.SuspendForExternalAsync();
    internal Task SuspendOutputAsync() => _playback.SuspendOutputAsync();
    internal Task ResumeAfterExternalAsync() => _playback.ResumeAfterExternalAsync();
    internal void DiscardSuspendedOutput() => _playback.DiscardSuspendedOutput();
    public async Task StopAsync()
    {
        if (_editorFromPlayback && !await _documents.SaveAsync(_project)) return;
        await _playback.StopAsync();
    }
    internal Task RestoreOwnedTargetsAsync(IReadOnlyCollection<string> ids) => _playback.RestoreOwnedTargetsAsync(ids);

    private void OnPlaybackChanged()
    {
        if (_disposed != 0) return;
        if (!string.IsNullOrEmpty(_playback.StatusText)) StatusText = _playback.StatusText;
        OnPropertyChanged(nameof(IsApplied));
        OnPropertyChanged(nameof(IsPlaying));
        OnPropertyChanged(nameof(IsBusy));
        UpdateOnboardProfileWatch();
        NotifyOutputScope();
        NotifyOnboardBindingChanged();
    }

    private void OnPlaybackFollowed(string profileId, bool switched)
    {
        if (_disposed != 0 || (_studioPageVisible && _documents.Revision != _editorLoadedAt && !switched)) return;
        if (_project.Profiles.FirstOrDefault(p => p.Id == profileId) is not { } selected || selected == SelectedProfile) return;
        var previous = SelectedProfile;
        _project.SelectedProfileId = selected.Id;
        LoadProfile(previous, edited: false);
    }
}
