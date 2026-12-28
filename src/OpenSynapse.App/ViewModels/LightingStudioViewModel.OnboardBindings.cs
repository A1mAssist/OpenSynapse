using System.ComponentModel;
using System.Diagnostics;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using OpenSynapse.Core.Lighting;

namespace OpenSynapse.App.ViewModels;

public sealed class StudioOnboardSlotChoice : INotifyPropertyChanged
{
    private string _label;

    public StudioOnboardSlotChoice(byte value, string label)
    {
        Value = value;
        _label = label;
    }

    public byte Value { get; }

    public string Label
    {
        get => _label;
        private set
        {
            if (string.Equals(_label, value, StringComparison.Ordinal)) return;
            _label = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Label)));
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    internal void UpdateLabel(string label) => Label = label;
}

public sealed partial class LightingStudioViewModel
{
    private readonly Func<string, ushort, CancellationToken, Task<byte?>>? _readOnboardProfileAsync;
    private Func<string, ushort, byte, CancellationToken, Task>? _writeOnboardProfileAsync;
    private readonly Dictionary<string, byte> _onboardSlotSnapshots =
        new(StringComparer.OrdinalIgnoreCase);
    private DispatcherQueueTimer? _onboardProfileTimer;
    private CancellationTokenSource? _onboardProfileWatchCancellation;
    private CancellationTokenSource? _onboardSlotWriteCancellation;
    private bool _onboardProfileWatchRunning;
    private bool _onboardSlotWritePending;
    private bool _updatingOnboardSlotSelection;
    private bool _studioPageVisible;
    private string _onboardActiveSlotText = string.Empty;
    private string? _pendingOnboardApplyDeviceId;
    private string? _pendingOnboardApplyProfileId;

    public IReadOnlyList<StudioOnboardSlotChoice> OnboardSlotChoices { get; private set; } = [];

    public StudioDeviceOption? OnboardBindingTarget =>
        IsOnboardKeyboard(_selectedDevice) ? _selectedDevice : Devices.FirstOrDefault(IsOnboardKeyboard);

    public Visibility OnboardBindingVisibility =>
        SelectedProfile is not null && OnboardBindingTarget is not null
            ? Visibility.Visible : Visibility.Collapsed;

    public string OnboardBindingDeviceName => OnboardBindingTarget?.Name ?? string.Empty;

    /// <summary>The physical slot the target keyboard is on, even when no Studio profile is bound.</summary>
    public string OnboardActiveSlotText => _onboardActiveSlotText;

    public byte SelectedOnboardProfileSlot
    {
        get
        {
            if (SelectedProfile is not { } profile || OnboardBindingTarget is not { } device) return 0;
            var keyboard = Identity(device);
            var bound = keyboard.SlotFor(_project, profile);
            // Leave the previous slot selectable when the keyboard moves to a firmware-only preset.
            return _onboardSlotSnapshots.TryGetValue(keyboard.InstanceId, out var active) && active != bound
                ? (byte)0 : bound;
        }
        set
        {
            if (!EditorReady || _updatingOnboardSlotSelection || _onboardSlotWritePending || IsBusy) return;
            if (SelectedProfile is not { } profile || OnboardBindingTarget is not { } device ||
                device.EffectiveInstanceId is not { Length: > 0 } id)
            {
                return;
            }
            var slot = value != 0 && OnboardSlotChoices.Any(choice => choice.Value == value)
                ? value
                : (byte)0;
            var currentSlot = SelectedOnboardProfileSlot;
            if (currentSlot == slot) return;
            // Zero is the display-only "not bound" state. ItemsSource refreshes make
            // a ComboBox write its cleared SelectedValue back as 0, which must never
            // detach a user's slot binding.
            if (slot == 0)
            {
                OnPropertyChanged(nameof(SelectedOnboardProfileSlot));
                return;
            }

            _ = WriteOnboardSlotAsync(device, id, slot, profile);
        }
    }

    internal void SetOnboardProfileWriter(
        Func<string, ushort, byte, CancellationToken, Task>? writer)
    {
        _writeOnboardProfileAsync = writer;
        UpdateOnboardProfileWatch();
    }

    internal void SetStudioPageActive(bool active)
    {
        if (_studioPageVisible == active) return;
        _studioPageVisible = active;
        if (!active)
        {
            CommitHistory();
            _ = _documents.FlushAsync();
        }
        UpdateOnboardProfileWatch();
    }

    // Commit the binding only after the writer has verified the hardware slot.
    private async Task WriteOnboardSlotAsync(StudioDeviceOption device, string id, byte slot, StudioProfile profile)
    {
        using var cancellation = new CancellationTokenSource();
        _onboardSlotWriteCancellation = cancellation;
        _onboardSlotWritePending = true;
        OnPropertyChanged(nameof(CanApply));
        var token = cancellation.Token;
        try
        {
            await _outputLifecycleGate.WaitAsync(token);
            try
            {
                if (SelectedProfile != profile || !device.HasSameIdentity(OnboardBindingTarget)) return;
                if (_writeOnboardProfileAsync is { } writer)
                    await writer(id, device.EffectiveProductId, slot, token);
                if (_disposed != 0 || token.IsCancellationRequested || SelectedProfile != profile ||
                    !device.HasSameIdentity(OnboardBindingTarget)) return;
                ClearPendingOnboardApply();
                _onboardSlotSnapshots[id] = slot;
                _history?.Capture();
                var keyboard = Identity(device);
                var bound = keyboard.Resolve(_project, slot);
                if (bound is null)
                {
                    bound = profile;
                    if (keyboard.SlotFor(_project, profile) != 0)
                    {
                        bound = CreateOnboardSlotProfile(id, slot);
                        _project.Profiles.Add(bound);
                    }
                    _project.SetOnboardBinding(id, device.EffectiveProductId, slot, bound.Id);
                    ReconcileKeyboards(_project);
                }
                _project.SelectedProfileId = bound.Id;
                LoadProfile(profile, edited: false);
                CommitHistory();
                StatusText = OnboardActiveSlotText;
                _documents.Edited(_project);
                await _documents.FlushAsync();
                if (!IsApplied || !CanFollowOnboard || _disposed != 0) return;
                EndReplay();
                SynchronizeDetachedOnboardOutput(_project, bound);
                _hidRouter?.InvalidateOutputState();
                await ApplyOutputCoreAsync(bound.OutputScope.Clone());
                if (IsApplied && _appliedNames.Count > 0) await SaveAppliedProjectAsync();
            }
            finally { _outputLifecycleGate.Release(); }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception error) when (IsExpected(error) || error is OperationCanceledException)
        {
            StatusText = AppStrings.FormatText("LightingStudioStatusApplyFailed", error.Message);
        }
        finally
        {
            _onboardSlotWritePending = false;
            OnPropertyChanged(nameof(CanApply));
            _onboardSlotWriteCancellation = null;
            if (_disposed == 0) NotifyOnboardBindingChanged();
        }
    }

    private StudioProfile CreateOnboardSlotProfile(string instanceId, byte slot)
    {
        var label = OnboardSlotLabel(instanceId, slot);
        if (_project.SelectedProfile is { } source &&
            _project.CloneProfile(source, label) is { } copy)
        {
            return copy;
        }
        var profile = new StudioProfile(label);
        profile.Items.Add(StudioLayerItem.CreateLayer(
            AppStrings.Text("LightingStudioBackgroundLayer"), StudioEffectKind.Solid));
        return profile;
    }

    private string OnboardSlotLabel(string instanceId, byte slot)
    {
        if (_onboardSlotInfo.TryGetValue(instanceId, out var info) &&
            info.Names.TryGetValue(slot, out var name) && !string.IsNullOrWhiteSpace(name))
        {
            return $"{name.Trim()} ({slot})";
        }
        return AppStrings.FormatText("LightingStudioOnboardBindingSlot", slot);
    }

    private static bool IsOnboardKeyboard(StudioDeviceOption? device) =>
        device is { IsBlade: false } &&
        string.Equals(device.Category, "keyboard", StringComparison.OrdinalIgnoreCase) &&
        !string.IsNullOrWhiteSpace(device.EffectiveInstanceId);

    private void NotifyOnboardBindingChanged()
    {
        var previous = _updatingOnboardSlotSelection;
        _updatingOnboardSlotSelection = true;
        try
        {
            SyncOnboardSlotChoices();
            UpdateOnboardSlotLabels();
            UpdateOnboardActiveSlotText();
            EnsureOnboardSlotNamesLoaded();
            OnPropertyChanged(nameof(OnboardBindingVisibility));
            OnPropertyChanged(nameof(OnboardBindingDeviceName));
            OnPropertyChanged(nameof(SelectedOnboardProfileSlot));
        }
        finally
        {
            _updatingOnboardSlotSelection = previous;
        }
    }

    private void UpdateOnboardProfileWatch()
    {
        var shouldWatch = ((_studioPageVisible && _previewActive) || IsApplied) && _disposed == 0 &&
            _readOnboardProfileAsync is not null &&
            _profileLighting is null && _profileEffect is null &&
            !RuleOwnsLighting && IsExternalLightingActive?.Invoke() != true &&
            Devices.Any(IsOnboardKeyboard);
        if (shouldWatch) StartOnboardProfileWatch();
        else StopOnboardProfileWatch();
    }

    private void UpdateOnboardActiveSlotText()
    {
        var text = string.Empty;
        if (OnboardBindingTarget is { } target && target.EffectiveInstanceId is { Length: > 0 } id)
        {
            if (_onboardSlotSnapshots.TryGetValue(id, out var slot) && slot != 0)
                text = AppStrings.FormatText("LightingStudioOnboardActiveSlot", OnboardSlotLabel(id, slot));
            if (Identity(target).NeedsConfirmation(_project)) text += " " + AppStrings.Text("LightingStudioRebind");
        }
        if (string.Equals(_onboardActiveSlotText, text, StringComparison.Ordinal)) return;
        _onboardActiveSlotText = text;
        OnPropertyChanged(nameof(OnboardActiveSlotText));
        OnPropertyChanged(nameof(SelectedOnboardProfileSlot));
    }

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

    private string OnboardOutputStatus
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
        var revision = _documents.Revision;
        var target = OnboardBindingTarget;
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
                (applying && revision != _documents.Revision)) return null;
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
                    UpdateOnboardActiveSlotText();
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
        UpdateOnboardActiveSlotText();
        if (!applying && bound is not null)
        {
            if (_replay is not null && _replaySelected != bound)
            {
                SelectPlaybackProfile(bound);
                changed = true;
            }
            if (revision == _documents.Revision && (!_studioPageVisible || _documents.Revision == _editorLoadedAt || switched) &&
                _project.Profiles.FirstOrDefault(p => p.Id == bound.Id) is { } editor && editor != SelectedProfile)
            {
                var previous = SelectedProfile;
                _project.SelectedProfileId = editor.Id;
                LoadProfile(previous, edited: false);
                changed = true;
            }
        }
        var selected = applying || _replay is null ? SelectedProfile : _replaySelected;
        if (applying) _onboardDetachedDevices.Clear();
        changed |= SynchronizeDetachedOnboardOutput(project, selected);
        if (applying || changed)
        {
            foreach (var (device, slot) in readings)
            {
                var keyboard = Identity(device);
                _documents.Log?.Invoke($"Onboard sync: pid={keyboard.ProductId:X4}, slot={slot}, applying={applying}, " +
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
        CommitHistory();
        NotifyOnboardBindingChanged();
        QueueEditorSave();
        return true;
    }

    private void ClearPendingOnboardApply()
    {
        _pendingOnboardApplyDeviceId = null;
        _pendingOnboardApplyProfileId = null;
        _commitPendingBinding = false;
    }

    private bool SynchronizeDetachedOnboardOutput(StudioProject project, StudioProfile? selected)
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
