using OpenSynapse.Core.Lighting;
using OpenSynapse.Core.Profiles;
using OpenSynapse.Windows.Lighting;

namespace OpenSynapse.App.ViewModels;

/// <summary>Serializes manual playback, startup replay and temporary lighting owners.</summary>
public sealed partial class LightingStudioViewModel
{
    private readonly SemaphoreSlim _outputLifecycleGate = new(1, 1);
    private StudioOutputScope? _suspendedOutputScope;
    private bool _suspendedWasPlaying;
    private bool _waitingForDevices;
    private StudioOutputScope? _manualOutputScope;
    private bool _manualWasPlaying;
    private ProfileStudioLighting? _profileLighting;
    private StudioProfile? _profileEffect;
    internal bool HasSuspendedOutput => _suspendedOutputScope is not null || _manualOutputScope is not null;
    internal bool HasProfileEffect => _profileEffect is not null && (IsApplied || _suspendedOutputScope is not null);
    internal bool HasManualOutput => _profileLighting is null && (IsApplied || _waitingForDevices);
    internal bool StartupReplaySuperseded { get; private set; }
    internal bool IsManualReplayPending => !StartupReplaySuperseded && HasManualOutput && !IsApplied;
    internal Func<bool>? IsRuleLightingActive { get; set; }
    internal Func<bool>? IsExternalLightingActive { get; set; }
    private bool RuleOwnsLighting => IsRuleLightingActive?.Invoke() == true && _profileEffect is null;
    internal Func<Task>? BeforeApply { get; set; }

    public async Task ApplyAsync(bool userInitiated = false)
    {
        // Hand-back can re-enter the playback gate, so let a manual apply win first.
        if (userInitiated && !EditorReady) return;
        var requestedProject = _project;
        var requestedProfile = SelectedProfile;
        var requested = userInitiated ? StudioProjectCodec.Deserialize(
            StudioProjectCodec.SerializePlayback(_project, PendingScope, _activeScene)) : null;
        if (userInitiated) StartupReplaySuperseded = true;
        if (userInitiated && BeforeApply is { } before) await before();
        await _outputLifecycleGate.WaitAsync();
        try
        {
            if (_disposed != 0 || _onboardSlotWritePending || !userInitiated && StartupReplaySuperseded) return;
            if (userInitiated && (requestedProject != _project || requestedProfile != SelectedProfile)) return;
            if (userInitiated)
            {
                _profileLighting = null;
                _profileEffect = null;
                _manualOutputScope = null;
                ClearPendingOnboardApply();
                if (CanFollowOnboard && await ReadOnboardProfilesAsync(requested!.SelectedProfile!.OutputScope, polling: false,
                        CancellationToken.None, applying: true) is null) return;
                if (requestedProject != _project || requestedProfile != SelectedProfile) return;
                EndReplay();
                // Bindings verified by this apply join the captured content; editor changes do not.
                requested!.OnboardProfileBindings.Clear();
                foreach (var binding in _project.OnboardProfileBindings) requested.OnboardProfileBindings.Add(binding);
                FreezeManualOutput(requested);
                if (RequiredInputSources(CurrentProfile).HasFlag(StudioInputSources.Screen))
                    DisplayCaptureLifecycle.Shared.ResumeByUser();
                InvalidateWorld();
                _layerCache.Clear();
                await EnsureMediaSamplerAsync();
            }
            // Startup may load the manual project after discovery has already selected a profile.
            if (!userInitiated && _profileLighting is not null)
            {
                _manualOutputScope = ManualScope.Clone();
                _manualWasPlaying = IsPlaying;
                return;
            }
            // Freeze the saved selection before the first async attempt. Discovery can
            // finish while that attempt is running, or long after the window is hidden.
            if (!userInitiated || RuleOwnsLighting)
            {
                RememberOutput(ManualScope);
                await ResumeOutputCoreAsync();
                return;
            }
            _waitingForDevices = false;
            _suspendedOutputScope = null;
            await ApplyOutputCoreAsync(null, requested);
        }
        finally { _outputLifecycleGate.Release(); }
    }

    private void RememberOutput(StudioOutputScope scope)
    {
        _suspendedOutputScope = scope.Clone();
        _suspendedWasPlaying = IsPlaying;
    }

    private Task RefreshDevicesOnUiAsync()
    {
        if (_dispatcher is null || _dispatcher.HasThreadAccess)
        {
            RefreshDevices();
            return Task.CompletedTask;
        }
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!_dispatcher.TryEnqueue(() =>
            {
                try
                {
                    if (_disposed == 0) RefreshDevices();
                    completion.TrySetResult();
                }
                catch (Exception exception)
                {
                    completion.TrySetException(exception);
                }
            }))
        {
            System.Diagnostics.Debug.WriteLine("studio device refresh dispatcher is unavailable.");
            completion.TrySetResult();
        }
        return completion.Task;
    }

    internal async Task RebindManualOutputAsync(bool retryOnly = false)
    {
        await _outputLifecycleGate.WaitAsync();
        try
        {
            // Stop, a device-page hand-off or a profile switch can win the gate
            // while the host is refreshing the device list.
            if (_disposed != 0 || !HasManualOutput || RuleOwnsLighting ||
                IsExternalLightingActive?.Invoke() == true) return;
            if (retryOnly && (IsApplied || _suspendedOutputScope is not { } scope || !HasAvailableOutput(scope)))
                return;
            if (!retryOnly) await RefreshDevicesOnUiAsync().ConfigureAwait(true);
            if (IsApplied) RememberOutput(_appliedScope);
            await ResumeOutputCoreAsync();
        }
        finally { _outputLifecycleGate.Release(); }
    }

    /// <summary>
    /// A wireless device can sleep and wake while the window stays hidden and its
    /// endpoint identity never changes. Re-arm the router and replay the active
    /// output even when no hotplug signature change was observed.
    /// </summary>
    internal async Task<bool> RearmOutputAfterWakeAsync()
    {
        await InvalidateOutputStateAsync().ConfigureAwait(true);
        await _outputLifecycleGate.WaitAsync().ConfigureAwait(true);
        try
        {
            if (_disposed != 0 || RuleOwnsLighting || IsExternalLightingActive?.Invoke() == true ||
                (!HasManualOutput && !HasProfileEffect))
                return false;
            await RefreshDevicesOnUiAsync().ConfigureAwait(true);
            if (_profileEffect is not null)
            {
                if (_suspendedOutputScope is null)
                    RememberOutput(IsApplied ? _appliedScope : _profileEffect.OutputScope);
            }
            else if (IsApplied)
            {
                RememberOutput(_appliedScope);
            }
            await ResumeOutputCoreAsync().ConfigureAwait(true);
            return true;
        }
        finally { _outputLifecycleGate.Release(); }
    }

    /// <summary>Switch only the live renderer. The editor, its history and applied.json stay manual.</summary>
    internal async Task<string?> SetProfileLightingAsync(ProfileStudioLighting? lighting, bool defer)
    {
        await _outputLifecycleGate.WaitAsync();
        try
        {
            if (lighting == _profileLighting)
            {
                // A newly connected device needs the same scope rebound, even when
                // other devices are already playing this effect.
                if (defer && _profileEffect is not null && _suspendedOutputScope is null)
                    RememberOutput(IsApplied ? _appliedScope : _profileEffect.OutputScope);
                if (!defer) await ResumeOutputCoreAsync();
                return null;
            }
            // Invalid imported effects yield to device lighting. Remember the malformed
            // snapshot so a watch tick cannot restart the previous capture or parse it again.
            StudioProfile? effect = null;
            string? loadError = null;
            try { effect = lighting?.OpenEffect(); }
            catch (InvalidOperationException error)
            {
                loadError = AppStrings.FormatText("LightingStudioStatusLoadFailed", error.Message);
            }
            if (_profileLighting is null)
            {
                _manualOutputScope = IsApplied ? _appliedScope.Clone() : _suspendedOutputScope;
                _manualWasPlaying = IsApplied ? IsPlaying : _suspendedWasPlaying;
            }
            if (IsApplied) await StopOutputCoreAsync(preserveAppliedState: true);

            _waitingForDevices = false;
            _profileLighting = lighting;
            _profileEffect = effect;
            _suspendedOutputScope = lighting is null ? _manualOutputScope : effect?.OutputScope.Clone();
            _suspendedWasPlaying = _manualWasPlaying;
            if (lighting is null) _manualOutputScope = null;
            InvalidateWorld();
            _layerCache.Clear();
            await EnsureMediaSamplerAsync();
            if (!defer) await ResumeOutputCoreAsync();
            else await EnsureInputAsync();
            if (loadError is not null) StatusText = loadError;
            return loadError;
        }
        finally { _outputLifecycleGate.Release(); }
    }

    internal async Task SuspendForExternalAsync()
    {
        await _outputLifecycleGate.WaitAsync();
        try
        {
            _waitingForDevices = false;
            if (!IsApplied)
            {
                // A visible preview can own the sampler without a hardware session.
                if (RuleOwnsLighting || IsExternalLightingActive?.Invoke() == true) await EnsureInputAsync();
                return;
            }
            RememberOutput(_appliedScope);
            await StopOutputCoreAsync(preserveAppliedState: true);
        }
        finally { _outputLifecycleGate.Release(); }
    }

    internal async Task ResumeAfterExternalAsync()
    {
        await _outputLifecycleGate.WaitAsync();
        try { await ResumeOutputCoreAsync(); }
        finally { _outputLifecycleGate.Release(); }
    }

    private async Task ResumeOutputCoreAsync()
    {
        if (RuleOwnsLighting || IsExternalLightingActive?.Invoke() == true || _suspendedOutputScope is not { } scope)
        {
            await EnsureInputAsync();
            return;
        }
        if (_profileLighting is null)
        {
            var resolved = await ReadOnboardProfilesAsync(scope, polling: false, CancellationToken.None);
            if (!CanFollowOnboard || _disposed != 0 || _suspendedOutputScope is null) return;
            if (resolved is null) { _waitingForDevices = true; return; }
            scope = resolved;
            _suspendedOutputScope = scope;
        }
        _waitingForDevices = true;
        await ApplyOutputCoreAsync(scope);
        if (IsApplied)
        {
            _waitingForDevices = false;
            _suspendedOutputScope = null;
            IsPlaying = _suspendedWasPlaying;
        }
    }

    internal void DiscardSuspendedOutput()
    {
        if (_suspendedOutputScope is null) return;
        _waitingForDevices = false;
        _suspendedOutputScope = null;
        if (_profileLighting is null) _ = ClearAppliedProjectAsync();
    }

    public async Task StopAsync()
    {
        StartupReplaySuperseded = true;
        await _outputLifecycleGate.WaitAsync();
        try
        {
            _waitingForDevices = false;
            _suspendedOutputScope = null;
            await StopOutputCoreAsync(preserveAppliedState: _profileLighting is not null);
        }
        finally { _outputLifecycleGate.Release(); }
    }
}
