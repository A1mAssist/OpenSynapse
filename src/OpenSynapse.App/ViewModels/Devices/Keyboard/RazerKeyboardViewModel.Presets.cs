using Microsoft.UI.Xaml;
using OpenSynapse.Core.Devices;
using OpenSynapse.Core.Profiles;
using OpenSynapse.Windows.Devices;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.App.ViewModels;

public sealed partial class RazerKeyboardViewModel
{
    private byte[]? _presetProfileIds;
    private string _presetProfileStatus = string.Empty;
    private byte? _mappingPresetSlot;

    private Task PersistMappingProfileAsync(IReadOnlyList<ButtonMappingProfile> mappings, CancellationToken token) =>
        CaptureMappingEdit().Save(mappings, token);

    private RazerHidMappingViewModel.ProfileEdit CaptureMappingEdit()
    {
        var target = CaptureKeyboardEdit();
        var slot = _mappingPresetSlot;
        return new((mappings, token) => PersistMappingProfileAsync(target, slot, mappings, token), () => target.IsCurrent() && slot == _mappingPresetSlot);
    }

    private async Task PersistMappingProfileAsync(KeyboardEditTarget target, byte? slot,
        IReadOnlyList<ButtonMappingProfile> mappings,
        CancellationToken cancellationToken)
    {
        var document = target.Profile;
        if (!target.IsAttached() || mappings.Count == 0 || document is null || _saveProfile is null ||
            IsExcludedFrom(document))
        {
            return;
        }

        var previous = document.Devices.GetValueOrDefault(ProfileDeviceKey)?.Keyboard;
        // The firmware already saved the mapping. Keep software snapshots tied to their original slot.
        if (HasPresetProfiles && (slot is null || previous is { ButtonMappings.Count: > 0 } && previous.MappingOnboardProfileId != slot)) return;
        if (await PeripheralProfileStore.SaveAsync(document, _saveProfile, ProfileDeviceKey, device =>
            {
                if (HasPresetProfiles) device.Keyboard.MappingOnboardProfileId = slot;
                device.Keyboard.ButtonMappings = RazerHidMappingActions.MergeButtonMappings(
                    device.Keyboard.ButtonMappings, mappings, mappings[0].Mode ?? 0, _connection.ProductId);
            }, cancellationToken).ConfigureAwait(true)) return;
        throw new IOException("Keyboard mapping could not be saved to the profile.");
    }

    public Visibility PresetProfileVisibility => HasPresetProfiles ? Visibility.Visible : Visibility.Collapsed;
    private bool HasPresetProfiles => _connection.DisplayProductId == 0x02D0;
    private byte? ActivePreset => HasPresetProfiles ? _analog?.ActiveProfileId : null;
    private bool IsFactoryPresetActive => ActivePreset is { } slot && RazerKeyboardService.IsFactoryPreset(_connection.DisplayProductId, slot);
    public bool CanEditPresetSettings => CanEdit && (!HasPresetProfiles || _analog is not { IsBusy: true } && !IsFactoryPresetActive);
    public IReadOnlyList<string> PresetProfileOptions { get; private set; } = [];
    public int PresetProfileIndex => _presetProfileIds is { } ids && _analog?.ActiveProfileId is { } slot
        ? Array.IndexOf(ids, slot) : -1;
    public bool CanSwitchPresetProfile => CanEdit && !_restoringProfile && !IsWirelessIdle &&
        PresetProfileOptions.Count > 1 && PresetProfileIndex >= 0 && _analog is { IsBusy: false };
    public string PresetProfileStatus
    {
        get => _presetProfileStatus;
        private set => SetField(ref _presetProfileStatus, value);
    }

    private KeyboardAnalogViewModel CreateAnalogEditor(AnalogKeyboardLayout layout)
    {
        var editor = new KeyboardAnalogViewModel(layout, OpenService, HasPresetProfiles ? () => CanEdit && !IsWirelessIdle : null);
        if (!HasPresetProfiles) return editor;
        byte? lastSlot = null;
        editor.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(KeyboardAnalogViewModel.IsBusy))
            {
                OnPropertyChanged(nameof(CanSwitchPresetProfile));
                OnPropertyChanged(nameof(CanEditPresetSettings));
            }
            if (args.PropertyName != nameof(KeyboardAnalogViewModel.ActiveProfileId)) return;
            if (lastSlot.HasValue && lastSlot != editor.ActiveProfileId)
            {
                // Discard deferred edits before the normal refresh reads the new slot's values.
                AdvanceGameModeVersion();
                SelectedPollingIndex = _appliedPollingIndex;
                GameModeDisableAltTab = _appliedGameModeDisableAltTab;
                GameModeDisableAltF4 = _appliedGameModeDisableAltF4;
                _nextWirelessIdleRetryAt = 0;
            }
            lastSlot = editor.ActiveProfileId;
            OnPropertyChanged(nameof(PresetProfileIndex));
            OnPropertyChanged(nameof(CanEditPresetSettings));
            OnPropertyChanged(nameof(CanSwitchPresetProfile));
            _mapping?.RefreshOnboardProfileAccess();
        };
        return editor;
    }

    internal async Task LoadPresetProfilesAsync(CancellationToken token)
    {
        if (!HasPresetProfiles || _presetProfileIds is not null || !CanEdit || IsWirelessIdle) return;
        var service = OpenService();
        var ids = await service.TryGetOnboardProfileIdsAsync(token);
        token.ThrowIfCancellationRequested();
        var slots = ids?.Where(id => id != 0).ToArray() ?? [];
        if (slots.Length == 0)
        {
            _presetProfileIds = [];
            PresetProfileStatus = AppStrings.Text("RazerHidOnboardProfileUnsupported");
            return;
        }
        // Firmware names win; slot 6 can be named differently across editions.
        var names = slots.Select(id => id is >= 1 and <= 6
            ? AppStrings.Text($"Keyboard02D0Preset{id}")
            : AppStrings.FormatText("LightingStudioOnboardBindingSlot", id)).ToArray();
        using var nameBudget = CancellationTokenSource.CreateLinkedTokenSource(token);
        nameBudget.CancelAfter(TimeSpan.FromSeconds(2));
        for (var i = 0; i < names.Length; i++)
        {
            try
            {
                var name = await service.TryGetOnboardProfileNameAsync(slots[i], nameBudget.Token);
                if (!string.IsNullOrWhiteSpace(name)) names[i] = name.Trim();
            }
            catch (Exception error) when (KeyboardAnalogViewModel.IsExpected(error))
            {
                _diagnostic?.Invoke($"keyboard preset name {slots[i]} unavailable: {error.Message}");
            }
            catch (OperationCanceledException) when (nameBudget.IsCancellationRequested) { break; }
        }
        token.ThrowIfCancellationRequested();
        _presetProfileIds = slots;
        PresetProfileOptions = names;
        OnPropertyChanged(nameof(PresetProfileOptions));
        OnPropertyChanged(nameof(PresetProfileIndex));
        OnPropertyChanged(nameof(CanSwitchPresetProfile));
        PresetProfileStatus = string.Empty;
    }

    internal async Task SelectPresetProfileAsync(int index, CancellationToken token)
    {
        if (!CanSwitchPresetProfile || _presetProfileIds is not { } ids || index < 0 || index >= ids.Length ||
            index == PresetProfileIndex || _mapping is { HasPendingMappingIo: true } || !BeginOperation()) return;
        try
        {
            await SetActiveOnboardProfileIdAsync(ids[index], token);
            PresetProfileStatus = string.Empty;
        }
        catch (Exception error) when (KeyboardAnalogViewModel.IsExpected(error))
        {
            PresetProfileStatus = error.Message;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        finally
        {
            try
            {
                // Always read the active slot again; a failed switch can also fail to roll back.
                await Analog!.LoadAsync(token);
                if (!token.IsCancellationRequested) await RefreshPresetMappingAsync(token);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            catch (Exception error) when (KeyboardAnalogViewModel.IsExpected(error))
            {
                if (PresetProfileStatus.Length == 0) PresetProfileStatus = error.Message;
            }
            finally
            {
                IsBusy = false;
            }
        }
    }

    private async Task RefreshPresetMappingAsync(CancellationToken token)
    {
        if (!HasPresetProfiles || _analog?.ActiveProfileId is not { } slot || slot == _mappingPresetSlot ||
            _mapping is not { IsLoaded: true, HasPendingMappingIo: false } mapping) return;
        _mappingPresetSlot = null;
        await mapping.ReadAsync(token, force: true);
        if (mapping.IsLoaded && !token.IsCancellationRequested && await ReadActiveOnboardProfileIdAsync(token) == slot)
            _mappingPresetSlot = slot;
        mapping.RefreshOnboardProfileAccess();
    }

    private bool CanEditPresetMapping() => !HasPresetProfiles || CanEdit && !IsWirelessIdle && _mappingPresetSlot is { } slot &&
        _analog?.ActiveProfileId == slot && !RazerKeyboardService.IsFactoryPreset(_connection.DisplayProductId, slot);

    private void RefreshPresetAccess()
    {
        OnPropertyChanged(nameof(CanEditPresetSettings));
        if (!HasPresetProfiles) return;
        OnPropertyChanged(nameof(CanSwitchPresetProfile));
        _analog?.RefreshProfileAccess();
        _mapping?.RefreshOnboardProfileAccess();
    }
}
