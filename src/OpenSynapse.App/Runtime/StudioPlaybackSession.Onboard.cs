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
    private readonly Func<string, ushort, CancellationToken, Task<byte?>>? _readOnboardProfileAsync;
    internal readonly Dictionary<string, byte> _onboardSlotSnapshots = new(StringComparer.OrdinalIgnoreCase);
    private DispatcherQueueTimer? _onboardProfileTimer;
    private CancellationTokenSource? _onboardProfileWatchCancellation;
    private bool _onboardProfileWatchRunning;
    internal bool _onboardSlotWritePending;
    private string? _pendingOnboardApplyDeviceId, _pendingOnboardApplyProfileId;
    internal event Action<string, bool>? OnboardFollowed;
    private void UpdateOnboardProfileWatch()
    {
        if (IsApplied && _disposed == 0 && _readOnboardProfileAsync is not null && CanFollowOnboard && Devices.Any(IsOnboardKeyboard))
            StartOnboardProfileWatch();
        else StopOnboardProfileWatch();
    }
    private static bool IsOnboardKeyboard(StudioDeviceOption? device) => device is { IsBlade: false } &&
        string.Equals(device.Category, "keyboard", StringComparison.OrdinalIgnoreCase) &&
        !string.IsNullOrWhiteSpace(device.EffectiveInstanceId);
    private void StartOnboardProfileWatch()
    {
        if (_onboardProfileWatchRunning || _dispatcher is null || _readOnboardProfileAsync is null) return;
        if (_onboardProfileTimer is null)
        {
            _onboardProfileTimer = _dispatcher.CreateTimer();
            _onboardProfileTimer.Interval = TimeSpan.FromSeconds(1);
            _onboardProfileTimer.IsRepeating = true;
            _onboardProfileTimer.Tick += OnOnboardProfileTimerTick;
        }
        _onboardProfileWatchCancellation?.Dispose();
        _onboardProfileWatchCancellation = new CancellationTokenSource();
        _onboardProfileWatchRunning = true;
        _onboardProfileTimer.Start();
        _ = PollOnboardProfilesAsync(_onboardProfileWatchCancellation.Token);
    }

    private void StopOnboardProfileWatch()
    {
        _onboardProfileWatchRunning = false;
        _onboardProfileTimer?.Stop();
        _onboardProfileWatchCancellation?.Cancel();
        _onboardProfileWatchCancellation?.Dispose();
        _onboardProfileWatchCancellation = null;
    }

    private void OnOnboardProfileTimerTick(DispatcherQueueTimer sender, object args)
    {
        if (_onboardProfileWatchCancellation is { } cancellation)
            _ = PollOnboardProfilesAsync(cancellation.Token);
    }

    private bool CanFollowOnboard => _profileLighting is null && _profileEffect is null &&
        !RuleOwnsLighting && IsExternalLightingActive?.Invoke() != true;

    private static StudioKeyboardIdentity Identity(StudioDeviceOption device) =>
        new(device.EffectiveInstanceId!, device.EffectiveProductId, device.PhysicalDeviceKey);

    private void ReconcileKeyboards(StudioProject project)
    {
        var connected = Devices.Where(IsOnboardKeyboard).Select(Identity).ToArray();
        foreach (var keyboard in connected)
        {
            var previous = keyboard.Reconcile(project, connected);
            if (previous is null || project != PlaybackProject) continue;
            foreach (var scope in new[] { _appliedScope, _suspendedOutputScope, _manualOutputScope })
                if (scope is not null) keyboard.UpdateScope(scope, previous);
        }
    }

    internal string OnboardOutputStatus
    {
        get
        {
            foreach (var device in Devices.Where(IsOnboardKeyboard))
            {
                var keyboard = Identity(device);
                if (!_appliedScope.Includes(keyboard.InstanceId) || !_onboardDetachedDevices.Contains(keyboard.InstanceId)) continue;
                if (!_onboardSlotSnapshots.TryGetValue(keyboard.InstanceId, out var slot))
                    return AppStrings.Text("LightingStudioWaitingSlot");
                if (keyboard.NeedsConfirmation(PlaybackProject) || keyboard.Resolve(PlaybackProject, slot) is not null)
                    return AppStrings.Text("LightingStudioRebind");
            }
            return AppStrings.Text("LightingStudioAppliedOnboardDefault");
        }
    }

    internal async Task PollOnboardProfilesAsync(CancellationToken cancellationToken = default)
    {
        // Skip a tick rather than queue behind a user action, takeover or device refresh.
        if (!CanFollowOnboard || _disposed != 0 || _onboardSlotWritePending || !_outputLifecycleGate.Wait(0)) return;
        try
        {
            var scope = IsApplied ? _appliedScope : PendingScope;
            var change = await ReadOnboardProfilesAsync(scope, polling: true, cancellationToken);
            if (change is null || !IsApplied || !CanFollowOnboard || _disposed != 0) return;
            _hidRouter?.InvalidateOutputState();
            await ApplyOutputCoreAsync(change);
            if (_commitPendingBinding && IsApplied && _appliedNames.Count > 0) await SaveAppliedProjectAsync();
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
        catch (Exception error) { Debug.WriteLine($"studio onboard profile poll failed: {error.Message}"); }
        finally { _outputLifecycleGate.Release(); }
    }

    private bool _commitPendingBinding;

    private async Task<StudioOutputScope?> ReadOnboardProfilesAsync(
        StudioOutputScope scope, bool polling, CancellationToken token, bool applying = false)
    {
        if (_readOnboardProfileAsync is not { } reader) return polling ? null : scope;
        var project = applying ? _project : PlaybackProject;
        var revision = _revision;
        var target = Devices.FirstOrDefault(d => d.HasSameIdentity(OnboardBindingTarget));
        var keyboards = Devices.Where(d => IsOnboardKeyboard(d) && d.IsOutputAvailable)
            .DistinctBy(d => d.EffectiveInstanceId, StringComparer.OrdinalIgnoreCase)
            .OrderByDescending(d => d == target).ToArray();
        var readings = new List<(StudioDeviceOption Device, byte? Slot)>();
        foreach (var device in keyboards)
        {
            var id = device.EffectiveInstanceId!;
            byte? slot = null;
            try { slot = await reader(id, device.EffectiveProductId, token); }
            catch (OperationCanceledException) when (!token.IsCancellationRequested) { }
            catch (Exception error) when (IsExpected(error)) { Debug.WriteLine(error.Message); }
            token.ThrowIfCancellationRequested();
            if (_disposed != 0 || _onboardSlotWritePending || !Devices.Any(d => d.HasSameIdentity(device) && d.IsOutputAvailable) ||
                project != (applying ? _project : PlaybackProject) || !CanFollowOnboard ||
                (applying && revision != _revision)) return null;
            readings.Add((device, slot));
        }

        StudioProfile? bound = null;
        var changed = false;
        var switched = false;
        var leader = keyboards.FirstOrDefault(d => ScopeIncludes(scope, d) &&
            (Identity(d).HasBindings(project) || d.EffectiveInstanceId == _pendingOnboardApplyDeviceId));
        _commitPendingBinding = false;
        foreach (var (device, active) in readings)
        {
            var keyboard = Identity(device);
            var id = keyboard.InstanceId;
            var known = _onboardSlotSnapshots.TryGetValue(id, out var previous);
            if (active is not { } slot || slot == 0)
            {
                // A missed watch tick is not a slot change. A new session needs fresh proof.
                if (!polling) _onboardSlotSnapshots.Remove(id);
                if (applying && device == target && scope.Includes(id))
                {
                    _pendingOnboardApplyDeviceId = id;
                    _pendingOnboardApplyProfileId = SelectedProfile?.Id;
                }
                continue;
            }
            _onboardSlotSnapshots[id] = slot;
            if (!scope.Includes(id)) continue;
            if (applying && device == target)
            {
                // A conflicting binding excludes this keyboard, not the other requested outputs.
                if (!BindOnboardProfile(keyboard, slot) && !Devices.Any(d => d != device &&
                    d.IsOutputAvailable && d.HasMatrix && !d.HasNoPixelOutput && ScopeIncludes(scope, d)))
                {
                    NotifyChanged();
                    return null;
                }
                continue;
            }
            if (polling && known && previous == slot) continue;
            if (IsApplied && _pendingOnboardApplyDeviceId == id && _pendingOnboardApplyProfileId == SelectedProfile?.Id)
            {
                ClearPendingOnboardApply();
                _commitPendingBinding = BindOnboardProfile(keyboard, slot);
                changed |= _commitPendingBinding;
            }
            // One timeline is shared; another keyboard changing slots must not redirect it.
            if (applying || device != leader) continue;
            bound = keyboard.Resolve(project, slot);
            if (known && previous != slot) switched = changed = true;
        }
        NotifyChanged();
        if (!applying && bound is not null)
        {
            if (_replay is not null && _replaySelected != bound)
            {
                SelectPlaybackProfile(bound);
                changed = true;
            }

            OnboardFollowed?.Invoke(bound.Id, switched);

        }
        var selected = applying || _replay is null ? SelectedProfile : _replaySelected;
        if (applying) _onboardDetachedDevices.Clear();
        changed |= SynchronizeDetachedOnboardOutput(project, selected);
        if (applying || changed)
        {
            foreach (var (device, slot) in readings)
            {
                var keyboard = Identity(device);
                Log?.Invoke($"Onboard sync: pid={keyboard.ProductId:X4}, slot={slot}, applying={applying}, " +
                    $"bindings={keyboard.HasBindings(project)}, unconfirmed={keyboard.NeedsConfirmation(project)}, " +
                    $"selected={scope.Includes(keyboard.InstanceId)}, detached={_onboardDetachedDevices.Contains(keyboard.InstanceId)}");
            }
        }
        if (!changed || applying) return polling ? null : scope;
        return (bound?.OutputScope ?? scope).Clone();
    }

    private bool BindOnboardProfile(StudioKeyboardIdentity keyboard, byte slot)
    {
        if (SelectedProfile is not { } profile) return false;
        if (keyboard.Resolve(_project, slot) == profile) return true;
        if (keyboard.SlotFor(_project, profile) != 0 || keyboard.Resolve(_project, slot) is not null ||
            keyboard.NeedsConfirmation(_project))
        {
            StatusText = AppStrings.Text("LightingStudioRebind");
            return false;
        }
        _project.SetOnboardBinding(keyboard.InstanceId, keyboard.ProductId, slot, profile.Id);
        ReconcileKeyboards(_project);
        NotifyChanged();
        return true;
    }

    private void ClearPendingOnboardApply()
    {
        _pendingOnboardApplyDeviceId = null;
        _pendingOnboardApplyProfileId = null;
        _commitPendingBinding = false;
    }

    internal bool SynchronizeDetachedOnboardOutput(StudioProject project, StudioProfile? selected)
    {
        var changed = false;
        foreach (var device in Devices.Where(IsOnboardKeyboard))
        {
            var keyboard = Identity(device);
            var id = keyboard.InstanceId;
            // A project with no slot assignments is global. Preserve explicit releases after deletion.
            if (!keyboard.HasBindings(project) && !keyboard.NeedsConfirmation(project)) continue;
            var detached = !_onboardSlotSnapshots.TryGetValue(id, out var slot) ||
                keyboard.Resolve(project, slot) is not { } bound || bound != selected;
            changed |= detached ? _onboardDetachedDevices.Add(id) : _onboardDetachedDevices.Remove(id);
        }
        return changed;
    }

    private async Task ReapplyDetachedOnboardOutputAsync(CancellationToken cancellationToken)
    {
        await _outputLifecycleGate.WaitAsync(cancellationToken);
        try
        {
            if (_disposed != 0 || !IsApplied || !CanFollowOnboard) return;
            EndReplay();
            _hidRouter?.InvalidateOutputState();
            await ApplyOutputCoreAsync(_appliedScope.Clone());
            await SaveAppliedProjectAsync();
        }
        finally { _outputLifecycleGate.Release(); }
    }
}
