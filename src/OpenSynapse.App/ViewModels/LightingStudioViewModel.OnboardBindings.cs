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
    private readonly Dictionary<string, byte> _onboardSlotSnapshots =
        new(StringComparer.OrdinalIgnoreCase);
    private DispatcherQueueTimer? _onboardProfileTimer;
    private CancellationTokenSource? _onboardProfileWatchCancellation;
    private bool _onboardProfileWatchRunning;
    private bool _onboardProfilePollInFlight;
    private bool _updatingOnboardSlotSelection;

    public IReadOnlyList<StudioOnboardSlotChoice> OnboardSlotChoices { get; private set; } = [];

    public StudioDeviceOption? OnboardBindingTarget =>
        IsOnboardKeyboard(_selectedDevice) ? _selectedDevice : Devices.FirstOrDefault(IsOnboardKeyboard);

    public Visibility OnboardBindingVisibility =>
        SelectedProfile is not null && OnboardBindingTarget is not null
            ? Visibility.Visible : Visibility.Collapsed;

    public string OnboardBindingDeviceName => OnboardBindingTarget?.Name ?? string.Empty;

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

            // The selector chooses which onboard slot's effect is being edited. Slots
            // with an existing Studio profile switch to it. An unbound profile binds to
            // the chosen slot directly, so Default stops spawning a duplicate profile.
            if (_project.ResolveOnboardProfile(id, slot) is { } bound)
            {
                SelectProfile(bound);
                return;
            }

            var previous = _project.SelectedProfile;
            _updatingOnboardSlotSelection = true;
            try
            {
                _history?.Capture();
                if (previous is not null && !_project.OnboardProfileBindings.Any(binding =>
                        binding.OnboardProfileId != 0 &&
                        string.Equals(binding.DeviceId, id, StringComparison.OrdinalIgnoreCase) &&
                        string.Equals(binding.StudioProfileId, previous.Id, StringComparison.OrdinalIgnoreCase)))
                {
                    _project.SetOnboardBinding(id, device.EffectiveProductId, slot, previous.Id);
                    NotifyOnboardBindingChanged();
                    UpdateOnboardProfileWatch();
                    _history?.Capture();
                    NotifyDocumentChanged();
                    return;
                }

                var label = OnboardSlotLabel(id, slot);
                var created = _project.Profiles.FirstOrDefault(item =>
                    string.Equals(item.Title, label, StringComparison.OrdinalIgnoreCase) &&
                    !_project.OnboardProfileBindings.Any(binding =>
                        string.Equals(binding.StudioProfileId, item.Id, StringComparison.OrdinalIgnoreCase)));
                if (created is null)
                {
                    created = CreateOnboardSlotProfile(id, slot);
                    _project.Profiles.Add(created);
                }
                _project.SetOnboardBinding(id, device.EffectiveProductId, slot, created.Id);
                _project.SelectedProfileId = created.Id;
                LoadProfile(previous);
                _history?.Capture();
            }
            finally
            {
                _updatingOnboardSlotSelection = false;
            }
            return;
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
        var shouldWatch = IsApplied && _disposed == 0 && _readOnboardProfileAsync is not null &&
            _profileLighting is null && _profileEffect is null &&
            !RuleOwnsLighting && IsExternalLightingActive?.Invoke() != true &&
            _project.OnboardProfileBindings.Count > 0 &&
            Devices.Any(IsOnboardKeyboard);
        if (shouldWatch) StartOnboardProfileWatch();
        else StopOnboardProfileWatch();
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
        if (_onboardProfilePollInFlight || _disposed != 0 || !IsApplied ||
            _readOnboardProfileAsync is not { } reader || _profileLighting is not null ||
            _profileEffect is not null || RuleOwnsLighting || IsExternalLightingActive?.Invoke() == true)
        {
            return;
        }
        var targets = Devices
            .Where(device => IsOnboardKeyboard(device) && device.IsOutputAvailable &&
                _project.OnboardProfileBindings.Any(binding =>
                    string.Equals(binding.DeviceId, device.EffectiveInstanceId,
                        StringComparison.OrdinalIgnoreCase)))
            .DistinctBy(device => device.EffectiveInstanceId, StringComparer.OrdinalIgnoreCase)
            .ToArray();
        if (targets.Length == 0) return;

        _onboardProfilePollInFlight = true;
        try
        {
            StudioProfile? boundProfile = null;
            var detachedChanged = false;
            foreach (var device in targets)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (_disposed != 0 || !IsApplied) return;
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
                if (active is not { } slot || slot == 0) continue;
                if (!_onboardSlotSnapshots.TryGetValue(id, out var previous))
                {
                    _onboardSlotSnapshots[id] = slot;
                    // An unbound active slot belongs to the keyboard's own lighting.
                    // Bound slots only record the baseline so choosing a slot to edit
                    // or apply does not yank the editor to another profile.
                    if (_project.ResolveOnboardProfile(id, slot) is null)
                    {
                        if (_onboardDetachedDevices.Add(id)) detachedChanged = true;
                    }
                    continue;
                }
                if (previous == slot) continue;
                _onboardSlotSnapshots[id] = slot;
                if (_project.ResolveOnboardProfile(id, slot) is { } bound)
                {
                    _onboardDetachedDevices.Remove(id);
                    boundProfile = bound;
                }
                else
                {
                    if (_onboardDetachedDevices.Add(id)) detachedChanged = true;
                }
            }
            if (cancellationToken.IsCancellationRequested) return;
            if (boundProfile is not null)
                await SwitchToOnboardProfileAsync(boundProfile, cancellationToken).ConfigureAwait(true);
            else if (detachedChanged)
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
            await ApplyOutputCoreAsync(_appliedScope.Clone()).ConfigureAwait(true);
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
            if (_disposed != 0 || !IsApplied || _profileLighting is not null || _profileEffect is not null ||
                RuleOwnsLighting || IsExternalLightingActive?.Invoke() == true)
            {
                return;
            }
            if (_activeScene is not null)
            {
                _activeScene = null;
                _sceneProfile = null;
                UpdateSceneSelection();
                OnPropertyChanged(nameof(SelectedSceneCard));
            }
            var previous = _project.SelectedProfile;
            _project.SelectedProfileId = profile.Id;
            LoadProfile(previous);
            await ApplyOutputCoreAsync(profile.OutputScope.Clone()).ConfigureAwait(true);
            if (IsApplied && _profileLighting is null && _profileEffect is null) SaveAppliedProject();
        }
        finally
        {
            _outputLifecycleGate.Release();
        }
    }
}
