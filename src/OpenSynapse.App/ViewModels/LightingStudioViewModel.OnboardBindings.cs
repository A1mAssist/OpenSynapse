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
    private readonly SemaphoreSlim _onboardSlotOperationGate = new(1, 1);
    private DispatcherQueueTimer? _onboardProfileTimer;
    private CancellationTokenSource? _onboardProfileWatchCancellation;
    private CancellationTokenSource? _onboardSlotWriteCancellation;
    private bool _onboardProfileWatchRunning;
    private bool _onboardProfilePollInFlight;
    private bool _onboardSlotWritePending;
    private bool _updatingOnboardSlotSelection;
    private bool _studioPageVisible;
    private long _onboardSlotSelectionVersion;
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
            if (SelectedProfile is not { } profile ||
                OnboardBindingTarget?.EffectiveInstanceId is not { Length: > 0 } id)
            {
                return 0;
            }
            return _project.OnboardProfileBindings.LastOrDefault(binding =>
                binding.OnboardProfileId != 0 &&
                string.Equals(binding.DeviceId, id, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(binding.StudioProfileId, profile.Id, StringComparison.OrdinalIgnoreCase))
                ?.OnboardProfileId ?? 0;
        }
        set
        {
            if (_updatingOnboardSlotSelection) return;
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

            var previousSelectedId = _project.SelectedProfileId;
            var previousBindings = _project.OnboardProfileBindings
                .Where(binding => string.Equals(binding.DeviceId, id, StringComparison.OrdinalIgnoreCase))
                .ToArray();
            StudioProfile? addedProfile = null;
            _history?.Capture();
            var previousUpdating = _updatingOnboardSlotSelection;
            _updatingOnboardSlotSelection = true;
            try
            {
                // The selector is the keyboard slot switch: reuse the bound profile,
                // bind the current profile if it is still unbound, or clone for a new slot.
                if (_project.ResolveOnboardProfile(id, slot) is { } bound)
                {
                    _project.SelectedProfileId = bound.Id;
                    LoadProfile(profile);
                }
                else if (!_project.OnboardProfileBindings.Any(binding =>
                    binding.OnboardProfileId != 0 &&
                    string.Equals(binding.DeviceId, id, StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(binding.StudioProfileId, profile.Id, StringComparison.OrdinalIgnoreCase)))
                {
                    _project.SetOnboardBinding(id, device.EffectiveProductId, slot, profile.Id);
                    NotifyOnboardBindingChanged();
                    UpdateOnboardProfileWatch();
                    NotifyDocumentChanged();
                }
                else
                {
                    var label = OnboardSlotLabel(id, slot);
                    var created = _project.Profiles.FirstOrDefault(item =>
                        string.Equals(item.Title, label, StringComparison.OrdinalIgnoreCase) &&
                        !_project.OnboardProfileBindings.Any(binding =>
                            string.Equals(binding.StudioProfileId, item.Id, StringComparison.OrdinalIgnoreCase)));
                    if (created is null)
                    {
                        created = CreateOnboardSlotProfile(id, slot);
                        _project.Profiles.Add(created);
                        addedProfile = created;
                        OnPropertyChanged(nameof(CanRemoveProfile));
                    }
                    _project.SetOnboardBinding(id, device.EffectiveProductId, slot, created.Id);
                    _project.SelectedProfileId = created.Id;
                    LoadProfile(profile);
                    NotifyDocumentChanged();
                }
            }
            finally
            {
                _updatingOnboardSlotSelection = previousUpdating;
            }

            if (_writeOnboardProfileAsync is null)
            {
                _history?.Capture();
                OnPropertyChanged(nameof(CanUndo));
                OnPropertyChanged(nameof(CanRedo));
                return;
            }
            ScheduleOnboardSlotWrite(
                device.EffectiveProductId, id, slot, previousSelectedId, previousBindings, addedProfile);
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
        UpdateOnboardProfileWatch();
    }

    private void ScheduleOnboardSlotWrite(
        ushort productId,
        string instanceId,
        byte slot,
        string? previousSelectedId,
        StudioOnboardBinding[] previousBindings,
        StudioProfile? addedProfile)
    {
        _onboardSlotWriteCancellation?.Cancel();
        var cancellation = new CancellationTokenSource();
        _onboardSlotWriteCancellation = cancellation;
        var version = ++_onboardSlotSelectionVersion;
        _onboardSlotWritePending = true;
        _ = WriteOnboardSlotAsync(
            productId, instanceId, slot, previousSelectedId, previousBindings, addedProfile,
            version, cancellation);
    }

    private async Task WriteOnboardSlotAsync(
        ushort productId,
        string instanceId,
        byte slot,
        string? previousSelectedId,
        StudioOnboardBinding[] previousBindings,
        StudioProfile? addedProfile,
        long version,
        CancellationTokenSource cancellation)
    {
        var token = cancellation.Token;
        try
        {
            await _onboardSlotOperationGate.WaitAsync(token).ConfigureAwait(true);
            try
            {
                if (token.IsCancellationRequested || version != _onboardSlotSelectionVersion || _disposed != 0)
                    return;
                await _writeOnboardProfileAsync!(instanceId, productId, slot, token).ConfigureAwait(true);
                if (token.IsCancellationRequested || version != _onboardSlotSelectionVersion || _disposed != 0)
                    return;

                _onboardSlotSnapshots[instanceId] = slot;
                _onboardDetachedDevices.Remove(instanceId);
                UpdateOnboardActiveSlotText();
                _history?.Capture();
                OnPropertyChanged(nameof(CanUndo));
                OnPropertyChanged(nameof(CanRedo));
                StatusText = OnboardActiveSlotText;
            }
            finally
            {
                _onboardSlotOperationGate.Release();
            }

            if (version != _onboardSlotSelectionVersion || _disposed != 0 || !IsApplied ||
                _profileLighting is not null || _profileEffect is not null ||
                RuleOwnsLighting || IsExternalLightingActive?.Invoke() == true)
            {
                return;
            }
            if (_project.ResolveOnboardProfile(instanceId, slot) is { } bound)
            {
                _hidRouter?.InvalidateOutputState();
                await SwitchToOnboardProfileAsync(bound, token).ConfigureAwait(true);
            }
            else
            {
                _onboardDetachedDevices.Add(instanceId);
                await ReapplyDetachedOnboardOutputAsync(token).ConfigureAwait(true);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
        }
        catch (Exception exception) when (IsExpected(exception) || exception is NotSupportedException or OperationCanceledException)
        {
            if (version != _onboardSlotSelectionVersion || _disposed != 0) return;
            RollbackOnboardSlotSelection(instanceId, previousSelectedId, previousBindings, addedProfile);
            StatusText = AppStrings.FormatText("LightingStudioStatusApplyFailed", exception.Message);
        }
        finally
        {
            if (version == _onboardSlotSelectionVersion)
            {
                _onboardSlotWritePending = false;
                UpdateOnboardProfileWatch();
            }
            if (ReferenceEquals(_onboardSlotWriteCancellation, cancellation))
                _onboardSlotWriteCancellation = null;
            cancellation.Dispose();
        }
    }

    private void RollbackOnboardSlotSelection(
        string instanceId,
        string? previousSelectedId,
        StudioOnboardBinding[] previousBindings,
        StudioProfile? addedProfile)
    {
        _onboardSlotWritePending = false;
        if (addedProfile is not null) _project.Profiles.Remove(addedProfile);
        if (addedProfile is not null) OnPropertyChanged(nameof(CanRemoveProfile));
        for (var index = _project.OnboardProfileBindings.Count - 1; index >= 0; index--)
        {
            if (string.Equals(
                    _project.OnboardProfileBindings[index].DeviceId, instanceId,
                    StringComparison.OrdinalIgnoreCase))
            {
                _project.OnboardProfileBindings.RemoveAt(index);
            }
        }
        foreach (var binding in previousBindings)
        {
            if (_project.Profiles.Any(profile =>
                    string.Equals(profile.Id, binding.StudioProfileId, StringComparison.OrdinalIgnoreCase)))
            {
                _project.OnboardProfileBindings.Add(binding);
            }
        }
        var abandoned = _project.SelectedProfile;
        if (_project.Profiles.Any(profile =>
                string.Equals(profile.Id, previousSelectedId, StringComparison.OrdinalIgnoreCase)))
        {
            _project.SelectedProfileId = previousSelectedId;
        }
        // LoadProfile detaches the profile that was active before the selection changes.
        LoadProfile(abandoned);
        OnPropertyChanged(nameof(CanUndo));
        OnPropertyChanged(nameof(CanRedo));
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
        var shouldWatch = (_studioPageVisible || IsApplied) && _disposed == 0 &&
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
        if (OnboardBindingTarget?.EffectiveInstanceId is { Length: > 0 } id &&
            _onboardSlotSnapshots.TryGetValue(id, out var slot) && slot != 0)
        {
            text = AppStrings.FormatText("LightingStudioOnboardActiveSlot", OnboardSlotLabel(id, slot));
        }
        if (string.Equals(_onboardActiveSlotText, text, StringComparison.Ordinal)) return;
        _onboardActiveSlotText = text;
        OnPropertyChanged(nameof(OnboardActiveSlotText));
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

    internal async Task PollOnboardProfilesAsync(CancellationToken cancellationToken = default)
    {
        if (_onboardProfilePollInFlight || _disposed != 0 || _onboardSlotWritePending ||
            _readOnboardProfileAsync is not { } reader || _profileLighting is not null ||
            _profileEffect is not null || RuleOwnsLighting || IsExternalLightingActive?.Invoke() == true)
        {
            return;
        }
        var targets = Devices
            .Where(device => IsOnboardKeyboard(device) && device.IsOutputAvailable)
            .DistinctBy(device => device.EffectiveInstanceId, StringComparer.OrdinalIgnoreCase)
            .ToArray();
        if (targets.Length == 0) return;

        _onboardProfilePollInFlight = true;
        var selectionVersion = _onboardSlotSelectionVersion;
        try
        {
            StudioProfile? boundProfile = null;
            var routingChanged = false;
            var targetId = OnboardBindingTarget?.EffectiveInstanceId;
            foreach (var device in targets)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (_disposed != 0 || _onboardSlotWritePending ||
                    selectionVersion != _onboardSlotSelectionVersion) return;
                var id = device.EffectiveInstanceId!;
                byte? active;
                try
                {
                    active = await reader(id, device.EffectiveProductId, cancellationToken);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    return;
                }
                catch (Exception exception) when (IsExpected(exception))
                {
                    Debug.WriteLine($"studio onboard profile read failed for {id}: {exception.Message}");
                    continue;
                }
                if (_disposed != 0 || _onboardSlotWritePending ||
                    selectionVersion != _onboardSlotSelectionVersion) return;
                if (active is not { } slot || slot == 0) continue;
                var known = _onboardSlotSnapshots.TryGetValue(id, out var previous);
                _onboardSlotSnapshots[id] = slot;
                var isTarget = string.Equals(targetId, id, StringComparison.OrdinalIgnoreCase);
                if (isTarget) UpdateOnboardActiveSlotText();
                if (!known)
                {
                    // The first read is only a baseline. Never steal the editor selection
                    // or a freshly applied effect just because snapshots were restarted.
                    if (IsApplied && TryCompletePendingOnboardBinding(
                            id, device.EffectiveProductId, slot))
                    {
                        SaveAppliedProject();
                    }
                    else if (_project.ResolveOnboardProfile(id, slot) is not null)
                    {
                        if (_onboardDetachedDevices.Remove(id) && IsApplied) routingChanged = true;
                        ClearPendingOnboardApplyFor(id);
                    }
                    else
                    {
                        if (!IsApplied) ClearPendingOnboardApplyFor(id);
                        if (IsApplied && _onboardDetachedDevices.Add(id)) routingChanged = true;
                    }
                    continue;
                }
                if (previous == slot) continue;
                // The hardware slot is the source of truth after startup, a dedicated
                // profile key or the device page switches it behind Studio's back.
                if (_project.ResolveOnboardProfile(id, slot) is { } bound)
                {
                    var wasDetached = _onboardDetachedDevices.Remove(id);
                    if (isTarget && (_project.SelectedProfile?.Id != bound.Id || wasDetached))
                        boundProfile = bound;
                    if (wasDetached) routingChanged = true;
                }
                else
                {
                    if (_onboardDetachedDevices.Add(id)) routingChanged = true;
                }
            }
            if (cancellationToken.IsCancellationRequested) return;
            if (boundProfile is not null)
                await SwitchToOnboardProfileAsync(boundProfile, cancellationToken).ConfigureAwait(true);
            else if (routingChanged && IsApplied)
                await ReapplyDetachedOnboardOutputAsync(cancellationToken).ConfigureAwait(true);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (Exception exception)
        {
            Debug.WriteLine($"studio onboard profile poll failed: {exception.Message}");
        }
        finally
        {
            _onboardProfilePollInFlight = false;
        }
    }

    /// <summary>
    /// Startup replay must not take over a keyboard sitting on an unbound slot
    /// before the periodic baseline has learned the real active slot.
    /// </summary>
    private async Task PrepareOnboardReplayAsync()
    {
        if (_readOnboardProfileAsync is null) return;
        foreach (var device in Devices
                     .Where(device => IsOnboardKeyboard(device) && device.IsOutputAvailable)
                     .DistinctBy(device => device.EffectiveInstanceId, StringComparer.OrdinalIgnoreCase))
        {
            if (_disposed != 0) return;
            await ReadOnboardSlotSnapshotAsync(device, CancellationToken.None).ConfigureAwait(true);
        }
        SynchronizeDetachedOnboardOutput();
    }

    /// <summary>
    /// Applying to a keyboard binds its real active slot. Read it first because the
    /// periodic baseline has not necessarily completed when the user presses Apply.
    /// </summary>
    private async Task PrepareOnboardApplyAsync()
    {
        ClearPendingOnboardApply();
        if (SelectedProfile is not { } profile ||
            OnboardBindingTarget is not { EffectiveInstanceId: { Length: > 0 } id } device)
        {
            SynchronizeDetachedOnboardOutput();
            return;
        }
        if (_readOnboardProfileAsync is not null)
            await ReadOnboardSlotSnapshotAsync(device, CancellationToken.None).ConfigureAwait(true);

        if (_onboardSlotSnapshots.TryGetValue(id, out var slot) && slot != 0)
            BindOnboardProfile(id, device.EffectiveProductId, slot, profile.Id);
        else if (_readOnboardProfileAsync is not null)
        {
            // A busy device can fail this first read. Bind only when the first
            // successful read reports the real slot; never guess one.
            _pendingOnboardApplyDeviceId = id;
            _pendingOnboardApplyProfileId = profile.Id;
        }
        SynchronizeDetachedOnboardOutput();
    }

    private async Task ReadOnboardSlotSnapshotAsync(
        StudioDeviceOption device,
        CancellationToken cancellationToken)
    {
        if (_readOnboardProfileAsync is not { } reader ||
            device.EffectiveInstanceId is not { Length: > 0 } id) return;
        try
        {
            var active = await reader(id, device.EffectiveProductId, cancellationToken)
                .ConfigureAwait(true);
            if (active is not { } slot || slot == 0 || _disposed != 0) return;
            _onboardSlotSnapshots[id] = slot;
            UpdateOnboardActiveSlotText();
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            Debug.WriteLine($"studio onboard profile read before apply was canceled for {id}.");
        }
        catch (Exception exception) when (IsExpected(exception))
        {
            Debug.WriteLine($"studio onboard profile read before apply failed for {id}: {exception.Message}");
        }
    }

    private bool BindOnboardProfile(
        string instanceId,
        ushort productId,
        byte slot,
        string studioProfileId)
    {
        if (slot == 0 || string.IsNullOrWhiteSpace(studioProfileId)) return false;
        var already = _project.OnboardProfileBindings.Any(binding =>
            string.Equals(binding.DeviceId, instanceId, StringComparison.OrdinalIgnoreCase) &&
            binding.ProductId == productId && binding.OnboardProfileId == slot &&
            string.Equals(binding.StudioProfileId, studioProfileId, StringComparison.OrdinalIgnoreCase));
        if (!already && !_project.SetOnboardBinding(instanceId, productId, slot, studioProfileId))
            return false;
        _onboardDetachedDevices.Remove(instanceId);
        if (already) return true;
        _history?.Capture();
        NotifyOnboardBindingChanged();
        OnPropertyChanged(nameof(CanUndo));
        OnPropertyChanged(nameof(CanRedo));
        return true;
    }

    private bool TryCompletePendingOnboardBinding(string instanceId, ushort productId, byte slot)
    {
        if (!string.Equals(_pendingOnboardApplyDeviceId, instanceId, StringComparison.OrdinalIgnoreCase) ||
            _pendingOnboardApplyProfileId is not { Length: > 0 } profileId) return false;
        ClearPendingOnboardApply();
        if (!_project.Profiles.Any(profile =>
                string.Equals(profile.Id, profileId, StringComparison.OrdinalIgnoreCase))) return false;
        return BindOnboardProfile(instanceId, productId, slot, profileId);
    }

    private void ClearPendingOnboardApplyFor(string instanceId)
    {
        if (!string.Equals(_pendingOnboardApplyDeviceId, instanceId, StringComparison.OrdinalIgnoreCase))
            return;
        ClearPendingOnboardApply();
    }

    private void ClearPendingOnboardApply()
    {
        _pendingOnboardApplyDeviceId = null;
        _pendingOnboardApplyProfileId = null;
    }

    private void SynchronizeDetachedOnboardOutput()
    {
        foreach (var (id, slot) in _onboardSlotSnapshots)
        {
            if (!Devices.Any(device => IsOnboardKeyboard(device) &&
                    string.Equals(device.EffectiveInstanceId, id, StringComparison.OrdinalIgnoreCase)))
            {
                continue;
            }
            if (_project.ResolveOnboardProfile(id, slot) is null)
            {
                _onboardDetachedDevices.Add(id);
            }
            else
            {
                _onboardDetachedDevices.Remove(id);
            }
        }
    }

    private async Task ReapplyDetachedOnboardOutputAsync(CancellationToken cancellationToken)
    {
        await _outputLifecycleGate.WaitAsync(cancellationToken).ConfigureAwait(true);
        try
        {
            if (_disposed != 0 || !IsApplied || _profileLighting is not null || _profileEffect is not null ||
                RuleOwnsLighting || IsExternalLightingActive?.Invoke() == true)
            {
                return;
            }
            _hidRouter?.InvalidateOutputState();
            await ApplyOutputCoreAsync(_appliedScope.Clone()).ConfigureAwait(true);
            if (IsApplied) SaveAppliedProject();
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (Exception exception)
        {
            Debug.WriteLine($"studio detached output reapply failed: {exception.Message}");
        }
        finally
        {
            _outputLifecycleGate.Release();
        }
    }

    private async Task SwitchToOnboardProfileAsync(
        StudioProfile profile,
        CancellationToken cancellationToken)
    {
        await _outputLifecycleGate.WaitAsync(cancellationToken).ConfigureAwait(true);
        try
        {
            if (_disposed != 0 || _profileLighting is not null || _profileEffect is not null ||
                RuleOwnsLighting || IsExternalLightingActive?.Invoke() == true)
            {
                return;
            }
            var sameProfile = _project.SelectedProfile?.Id == profile.Id;
            if (!sameProfile)
            {
                if (_activeScene is not null)
                {
                    _activeScene = null;
                    _sceneProfile = null;
                    UpdateSceneSelection();
                    OnPropertyChanged(nameof(SelectedSceneCard));
                }
                var previous = _project.SelectedProfile;
                _history?.Capture();
                _project.SelectedProfileId = profile.Id;
                LoadProfile(previous);
                _history?.Capture();
                OnPropertyChanged(nameof(CanUndo));
                OnPropertyChanged(nameof(CanRedo));
                if (!IsApplied) return;
            }
            else if (!IsApplied)
            {
                return;
            }
            _hidRouter?.InvalidateOutputState();
            await ApplyOutputCoreAsync(profile.OutputScope.Clone()).ConfigureAwait(true);
            if (IsApplied && _profileLighting is null && _profileEffect is null) SaveAppliedProject();
        }
        finally
        {
            _outputLifecycleGate.Release();
        }
    }
}
