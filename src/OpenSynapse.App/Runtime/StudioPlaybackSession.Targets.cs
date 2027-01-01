using System.Collections.ObjectModel;
using System.Diagnostics;
using Microsoft.UI.Dispatching;
using OpenSynapse.App.ViewModels;
using OpenSynapse.Core.Devices;
using OpenSynapse.Core.Lighting;
using OpenSynapse.Core.Profiles;
using OpenSynapse.Core.Storage;
using OpenSynapse.Windows.Devices;
using OpenSynapse.Windows.Lighting;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.App.Runtime;

internal sealed partial class StudioPlaybackSession
{
    internal StudioOutputScope _appliedScope = new() { Mode = StudioOutputScopeMode.Selected };
    internal StudioOutputScope _activeScope = new() { Mode = StudioOutputScopeMode.Selected };
    internal readonly HashSet<string> _onboardDetachedDevices = new(StringComparer.OrdinalIgnoreCase);
    internal readonly Dictionary<string, string> _appliedNames = new(StringComparer.OrdinalIgnoreCase);
    private string? _bladeRestoreId;
    private bool _retryingRestores;

    private StudioOutputScope PendingScope => _project.SelectedProfile?.OutputScope ?? new();

    internal bool AppliedOutputIncludes(string instanceId) =>
        IsApplied && _activeScope.Includes(instanceId);

    /// <summary>
    /// An onboard slot without a Studio binding must stay on the keyboard's own lighting.
    /// Keep the saved output scope intact and remove that keyboard only from live routing.
    /// </summary>
    private StudioOutputScope EffectiveOutputScope(StudioOutputScope logicalScope)
    {
        if (_profileLighting is not null || (_onboardDetachedDevices.Count == 0 &&
            PlaybackProject.OnboardProfileBindings.Count == 0)) return logicalScope.Clone();
        var unverified = PlaybackProject.OnboardProfileBindings.Select(b => b.DeviceId)
            .Where(id => !_onboardSlotSnapshots.ContainsKey(id)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var effective = new StudioOutputScope { Mode = StudioOutputScopeMode.Selected };
        void Add(string id, string name)
        {
            if (string.IsNullOrWhiteSpace(id) || unverified.Contains(id) || _onboardDetachedDevices.Contains(id) ||
                effective.Targets.Any(target =>
                    string.Equals(target.InstanceId, id, StringComparison.OrdinalIgnoreCase)))
            {
                return;
            }
            effective.Targets.Add(new StudioOutputTarget(id, name));
        }

        if (logicalScope.Mode == StudioOutputScopeMode.All)
        {
            foreach (var device in Devices.Where(device => device.HasMatrix &&
                         !device.HasNoPixelOutput &&
                         !string.IsNullOrWhiteSpace(device.EffectiveInstanceId)))
                Add(device.EffectiveInstanceId!, device.Name);
            foreach (var target in logicalScope.Targets) Add(target.InstanceId, target.Name);
        }
        else
        {
            foreach (var target in logicalScope.Targets) Add(target.InstanceId, target.Name);
        }
        return effective;
    }

    private static bool ScopeIncludes(StudioOutputScope scope, StudioDeviceOption device) =>
        device.EffectiveInstanceId is { Length: > 0 } id && scope.Includes(id);

    internal StudioProject? _replay;
    internal StudioProfile? _replaySelected;
    internal StudioProfile? _replayProfile;
    internal StudioScene? _replayScene;
    private bool _replayFromDisk;
    internal bool HasStartupReplay => _replay is not null;
    internal StudioProject PlaybackProject => _replay ?? _project;
    internal StudioProfile? OutputSnapshot => _profileEffect ?? _replayProfile;
    private StudioOutputScope ManualScope => _replayProfile?.OutputScope ?? PendingScope;

    internal void SelectPlaybackProfile(StudioProfile? profile)
    {
        _replaySelected = profile;
        _replayScene = profile is not null && _replay?.SelectedProfile == profile ? _replay.PlaybackScene : null;
        _replayProfile = _replayScene is { } scene ? StudioSceneRenderer.BuildProfile(scene, profile) : profile;
        _layerCache.Clear();
        InvalidateWorld();
        _ = EnsureMediaSamplerAsync();
    }

    internal void EndReplay()
    {
        _replay = null;
        _replayFromDisk = false;
        SelectPlaybackProfile(null);
    }

    internal void FreezeManualOutput(StudioProject project)
    {
        _replay = project;
        _replayFromDisk = false;
        SelectPlaybackProfile(project.SelectedProfile);
    }

    internal void UseManualSnapshot(StudioProject project, bool fromDisk = false)
    {
        _revision++;
        _project = project;
        FreezeManualOutput(project);
        _replayFromDisk = fromDisk;
    }

    internal Task PersistAppliedAsync() => SaveAppliedProjectAsync();

    private void NotifyOutputScope()
    {
        if (IsApplied)
        {
            foreach (var device in Devices.Where(device => !device.HasNoPixelOutput && device.HasMatrix &&
                         ScopeIncludes(_activeScope, device)))
            {
                if (device.PackPort is { } port && !port.Owned) _appliedNames.Remove(port.Id);
                else _appliedNames[device.EffectiveInstanceId!] = device.Name;
            }
        }
        NotifyChanged();
    }

    private async Task SetRouterTargetsAsync(StudioOutputScope scope)
    {
        IReadOnlyCollection<string>? ids = scope.Mode == StudioOutputScopeMode.All
            ? null : scope.Targets.Select(target => target.InstanceId).ToArray();
        async Task ChangeAsync(string name, Func<Task> change)
        {
            try { await change(); }
            catch (Exception error) when (IsExpected(error)) { OnHidRestoreFailed(name, error); }
        }
        if (_hidRouter is not null) await ChangeAsync("HID", () => _hidRouter.SetTargetsAsync(ids));
        if (_argbRouter is not null) await ChangeAsync("ARGB", () => _argbRouter.SetTargetsAsync(ids));
        if (_headsetRouter is not null) await ChangeAsync("Headset", () => _headsetRouter.SetTargetsAsync(ids));
        if (_chromaRouter is not null) await ChangeAsync("Chroma", () => _chromaRouter.SetTargetsAsync(ids));
        if (_coolingPadRouter is not null) await ChangeAsync("Cooling pad", () => _coolingPadRouter.SetTargetsAsync(ids));
        if (_iotRouter is not null) await ChangeAsync("IoT", () => _iotRouter.SetTargetsAsync(ids));
        if (_asrockRouter is not null) await ChangeAsync("ASRock", () => _asrockRouter.SetTargetsAsync(ids));
    }

    private async Task TryReleaseBladeAsync()
    {
        try { await ReleaseBladeAsync(); }
        catch (Exception error) when (IsExpected(error))
        {
            OnHidRestoreFailed(_appliedBlade?.Name ?? "Blade", error);
        }
    }

    private async Task RetryPendingRestoresAsync()
    {
        if (_retryingRestores || _isBusy || _disposed != 0 || _suspendedOutputScope is not null) return;
        var owned = (_hidRouter?.OwnedInstanceIds ?? [])
            .Concat(_argbRouter?.OwnedInstanceIds ?? [])
            .Concat(_headsetRouter?.OwnedInstanceIds ?? [])
            .Concat(_chromaRouter?.OwnedInstanceIds ?? [])
            .Concat(_coolingPadRouter?.OwnedInstanceIds ?? [])
            .Concat(_iotRouter?.OwnedInstanceIds ?? [])
            .Concat(_asrockRouter?.OwnedInstanceIds ?? []);
        if (_bladeRestoreId is null && !owned.Any(id => !_activeScope.Includes(id))) return;
        _retryingRestores = true;
        await _outputUpdateGate.WaitAsync();
        try
        {
            if (_bladeRestoreId is not null) await TryReleaseBladeAsync();
            await SetRouterTargetsAsync(_activeScope);
        }
        finally
        {
            _outputUpdateGate.Release();
            _retryingRestores = false;
        }
    }

    private async Task ReleaseBladeAsync()
    {
        if (_appliedBlade is { } blade)
        {
            _bladeRestoreId = blade.EffectiveInstanceId;
            if (_lighting is not null) await _lighting.StopAsync();
            _source = null;
            _appliedBlade = null;
        }
        if (_bladeRestoreId is { } id)
        {
            if (_restoreAfterExternal is { } restore) await restore([id]);
            _bladeRestoreId = null;
        }
    }

    internal Task RestoreOwnedTargetsAsync(IReadOnlyCollection<string> instanceIds)
    {
        if (_restoreAfterExternal is not { } restore) return Task.CompletedTask;
        if (_dispatcher is null || _dispatcher.HasThreadAccess) return restore(instanceIds);

        // Router retries run on the output thread; card view models belong to the UI thread.
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!_dispatcher.TryEnqueue(async () =>
            {
                try
                {
                    await restore(instanceIds);
                    completion.TrySetResult();
                }
                catch (Exception error) { completion.TrySetException(error); }
            }))
            completion.TrySetException(new InvalidOperationException("The lighting restore dispatcher is unavailable."));
        return completion.Task;
    }

    private bool HasAvailableOutput(StudioOutputScope scope) => Devices.Any(device =>
        device.IsOutputAvailable && !device.HasNoPixelOutput && ScopeIncludes(scope, device));

    internal async Task<bool> RestoreAppliedEffectAsync()
    {
        if (StartupReplaySuperseded || !Files.HasPlayback) return false;
        var revision = _revision;
        var loaded = await Task.Run(() => Files.Load(playback: true));
        if (_disposed != 0 || StartupReplaySuperseded || revision != _revision) return false;
        _project = loaded.Project;
        ReconcileKeyboards(_project);
        _replay = _project;
        _replayFromDisk = true;
        SelectPlaybackProfile(_project.SelectedProfile);
        await ApplyAsync();
        return IsApplied || HasSuspendedOutput;
    }

    private async Task SaveAppliedProjectAsync()
    {
        if (_disposed != 0 || _replayFromDisk || _profileLighting is not null) return;
        var json = StudioProjectCodec.SerializePlayback(PlaybackProject, _appliedScope, _replayScene);
        await Task.Run(() => Files.Save(json, playback: true));
    }

    private async Task ClearAppliedProjectAsync()
    {
        EndReplay();
        ClearPendingOnboardApply();
        await Task.Run(() => Files.ClearPlayback());
    }
}
