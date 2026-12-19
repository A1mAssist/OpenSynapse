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
            if (SelectedProfile is not { } profile || OnboardBindingTarget is not { } device ||
                device.EffectiveInstanceId is not { Length: > 0 } id)
            {
                return;
            }
            var slot = value is >= 1 and <= 5 ? value : (byte)0;
            if (SelectedOnboardProfileSlot == slot) return;
            if (!_project.SetOnboardBinding(
                    id, device.EffectiveProductId, slot, slot == 0 ? null : profile.Id))
            {
                return;
            }
            _history?.Capture();
            NotifyOnboardBindingChanged();
            OnPropertyChanged(nameof(CanUndo));
            OnPropertyChanged(nameof(CanRedo));
            DocumentChanged?.Invoke(this, EventArgs.Empty);
            UpdateOnboardProfileWatch();
        }
    }

    private static bool IsOnboardKeyboard(StudioDeviceOption? device) =>
        device is { IsBlade: false } &&
        string.Equals(device.Category, "keyboard", StringComparison.OrdinalIgnoreCase) &&
        !string.IsNullOrWhiteSpace(device.EffectiveInstanceId);

    private void NotifyOnboardBindingChanged()
    {
        UpdateOnboardSlotLabels();
        EnsureOnboardSlotNamesLoaded();
        OnPropertyChanged(nameof(OnboardBindingVisibility));
        OnPropertyChanged(nameof(OnboardBindingDeviceName));
        OnPropertyChanged(nameof(SelectedOnboardProfileSlot));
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
                    if (boundProfile is null && _activeScene is null)
                        boundProfile = _project.ResolveOnboardProfile(id, slot);
                    continue;
                }
                if (previous == slot) continue;
                _onboardSlotSnapshots[id] = slot;
                if (boundProfile is null)
                    boundProfile = _project.ResolveOnboardProfile(id, slot);
            }
            if (boundProfile is null || cancellationToken.IsCancellationRequested) return;
            await SwitchToOnboardProfileAsync(boundProfile, cancellationToken).ConfigureAwait(true);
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
            if (_project.SelectedProfile?.Id == profile.Id && _activeScene is null) return;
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
