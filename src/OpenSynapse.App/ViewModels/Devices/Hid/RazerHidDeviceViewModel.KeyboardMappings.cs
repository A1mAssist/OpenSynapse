using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using OpenSynapse.Core.Profiles;
using OpenSynapse.Windows.Devices;
using Windows.UI;

namespace OpenSynapse.App.ViewModels;

public sealed partial class RazerHidDeviceViewModel
{
    internal KeyboardMappingStartupPolicy? KeyboardMappingPolicy { get; set; }
    private bool? _keyboardMappingStartupOnly;
    private bool _keyboardMappingPolicyBusy;
    private string _keyboardMappingPolicyStatus = string.Empty;
    private bool _keyboardMappingPolicyStatusIsError;

    public Visibility KeyboardMappingPolicyVisibility => VisibleWhen(
        IsKeyboard && !RazerHidDeviceService.UsesHostKeypadMapping(Connection) &&
        Has(RazerHidBackendCapability.MappingWrite) && KeyboardMappingPolicy is not null);
    public bool CanEditKeyboardMappingPolicy => !_keyboardMappingPolicyBusy && KeyboardMappingPolicy is not null;
    public bool KeyboardMappingStartupOnly
    {
        get => _keyboardMappingStartupOnly ?? KeyboardMappingPolicy?.IsStartupOnly(InstanceId) == true;
        set
        {
            if (KeyboardMappingStartupOnly == value) return;
            _keyboardMappingStartupOnly = value;
            OnPropertyChanged();
        }
    }
    public string KeyboardMappingPolicyStatus => _keyboardMappingPolicyStatus;
    public Brush KeyboardMappingPolicyStatusBrush => new SolidColorBrush(_keyboardMappingPolicyStatusIsError
        ? Color.FromArgb(255, 255, 107, 107)
        : Color.FromArgb(255, 160, 160, 160));
    public Visibility SaveKeyboardMappingVisibility => VisibleWhen(IsKeyboard &&
        !RazerHidDeviceService.UsesHostKeypadMapping(Connection) &&
        Has(RazerHidBackendCapability.MappingRead) && Has(RazerHidBackendCapability.MappingWrite) &&
        Has(RazerHidBackendCapability.OnboardProfileRead) && Has(RazerHidBackendCapability.OnboardProfileWrite));
    public bool CanSaveKeyboardMappingToOnboard => CanEditOnboardProfile &&
        SaveKeyboardMappingVisibility == Visibility.Visible && SelectedOnboardProfileId != 0 &&
        !IsMappingOperationActive && _mapping?.IsBusy != true;

    public async Task SaveKeyboardMappingPolicyAsync(CancellationToken token = default)
    {
        if (!CanEditKeyboardMappingPolicy || KeyboardMappingPolicyVisibility != Visibility.Visible) return;
        _keyboardMappingPolicyBusy = true;
        OnPropertyChanged(nameof(CanEditKeyboardMappingPolicy));
        try
        {
            await KeyboardMappingPolicy!.SetStartupOnlyAsync(InstanceId, KeyboardMappingStartupOnly, token);
            _keyboardMappingStartupOnly = null;
            _keyboardMappingPolicyStatus = AppStrings.Text("PresetEditorSaved");
            _keyboardMappingPolicyStatusIsError = false;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception exception)
        {
            _keyboardMappingStartupOnly = null;
            _keyboardMappingPolicyStatus = AppStrings.FormatText("ProfileSaveError", exception.Message);
            _keyboardMappingPolicyStatusIsError = true;
        }
        finally
        {
            _keyboardMappingPolicyBusy = false;
            OnPropertyChanged(nameof(CanEditKeyboardMappingPolicy));
            OnPropertyChanged(nameof(KeyboardMappingStartupOnly));
            OnPropertyChanged(nameof(KeyboardMappingPolicyStatus));
            OnPropertyChanged(nameof(KeyboardMappingPolicyStatusBrush));
        }
    }

    private async Task RecordKeyboardMappingAppliedAsync(CancellationToken token)
    {
        if (KeyboardMappingPolicy is null) return;
        try { await KeyboardMappingPolicy.MarkAppliedAsync(InstanceId, token); }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch (Exception exception)
        {
            _keyboardMappingPolicyStatus = AppStrings.FormatText("ProfileSaveError", exception.Message);
            _keyboardMappingPolicyStatusIsError = true;
            OnPropertyChanged(nameof(KeyboardMappingPolicyStatus));
            OnPropertyChanged(nameof(KeyboardMappingPolicyStatusBrush));
            _log?.Invoke($"keyboard mapping startup state was not saved: {exception.Message}");
        }
    }

    public Task SaveKeyboardMappingToOnboardAsync(CancellationToken cancellationToken = default)
    {
        if (!CanSaveKeyboardMappingToOnboard) return Task.CompletedTask;
        var target = SelectedOnboardProfileId;
        return RunOnboardProfileWriteAsync("save-mapping",
            () => IsOnboardProfileBusy, value => IsOnboardProfileBusy = value,
            async () =>
            {
                var document = _getAutoApplyProfileDocument?.Invoke();
                var mappings = document is null ? null : ProfileResolver.Resolve(
                    document, Connection.ToDescriptor(), _powerStateProvider?.Invoke() ?? default).Keyboard.ButtonMappings;
                if (mappings is not { Count: > 0 })
                {
                    SetOnboardProfileStatus(AppStrings.Text("KeyboardMappingSaveFirst"), isError: true);
                    return;
                }
                var settings = ResolveDeviceProfileSettings();
                if (settings is null || _saveProfileAsync is null)
                    throw new IOException(AppStrings.Text("MacroSaveFailed"));
                var owner = IsAnalogHostKeyboard ? CurrentAnalogKeyboard() : null;
                var keyboard = KeyboardMappingTarget(settings);
                var previousMappings = keyboard.ButtonMappings;
                var previousSlot = keyboard.MappingOnboardProfileId;
                await _service.SaveKeyboardMappingProfileAsync(Connection, target, mappings, async token =>
                {
                    var saved = false;
                    try
                    {
                        if (IsAnalogHostKeyboard && !ReferenceEquals(owner, CurrentAnalogKeyboard()))
                            throw new InvalidOperationException(AppStrings.Text("MappingAnalogProfileChanged"));
                        keyboard.ButtonMappings = mappings.Select(mapping => mapping.Clone()).ToList();
                        keyboard.MappingOnboardProfileId = target;
                        saved = await _saveProfileAsync(token);
                        if (!saved) throw new IOException(AppStrings.Text("MacroSaveFailed"));
                    }
                    finally
                    {
                        if (!saved)
                        {
                            keyboard.ButtonMappings = previousMappings;
                            keyboard.MappingOnboardProfileId = previousSlot;
                        }
                    }
                }, cancellationToken);
                ActiveOnboardProfileId = target;
                _activeOnboardProfileKnown = true;
                _service.ClearManualOnboardSelection(InstanceId);
                await RecordKeyboardMappingAppliedAsync(cancellationToken);
                InvalidateMapping();
                SetOnboardProfileStatus(AppStrings.Text("KeyboardMappingOnboardSaved"), isError: false);
            }, cancellationToken);
    }
}
