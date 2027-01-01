using Microsoft.UI.Xaml;
using OpenSynapse.Core.Devices;
using OpenSynapse.Core.Macros;
using OpenSynapse.Core.Profiles;
using OpenSynapse.Windows.Devices;
using OpenSynapse.Windows.Input;
using OpenSynapse.Windows.Macros;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.App.ViewModels;

public sealed partial class RazerHidDeviceViewModel
{
    internal Func<CancellationToken, Task>? MappingAppliedAsync { get; set; }
    internal Func<CancellationToken, Task>? SoftwareMappingPreflightAsync { get; set; }
    internal bool IsMappingOperationActive => _mapping?.IsMappingOperationActive == true;

    private RazerHidMappingViewModel? _mapping;
    private readonly Func<RazerHidMappingViewModel?>? _mappingFactory;

    public Func<string, MacroInput, MacroTriggerMode, MacroPlaybackMode, int, bool,
        MacroSoftwareBinding?, CancellationToken, Task<string?>>? SoftwareMacroBinder { get; set; }

    public Func<string, MacroInput, bool, CancellationToken, Task<string?>>? SoftwareMacroClearer
    {
        get;
        set;
    }

    public Func<byte, MacroInput?>? SoftwareMacroTriggerResolver { get; set; }

    public Func<CancellationToken, Task<KeypadMacroBindingTransaction>>? KeypadMacroTransactionFactory { get; set; }

    private bool IsNagaMouse =>
        Connection.Definition.Category == DeviceCategory.Mouse &&
        RazerNagaSideButtons.IsNaga(
            0x1532, Connection.Definition.ProductId, Connection.Definition.DisplayName);

    private bool IsKeypad =>
        Connection.Definition.ProductId is 0x022B or 0x0244 or 0x02EB;

    private bool IsLegacyMappingMouse =>
        RazerLegacyMouseMappingCatalog.Find(Connection.Definition.ProductId) is not null;
    private bool UsesLegacyMouseSoftwareMapping => IsLegacyMappingMouse;

    public RazerHidMappingViewModel Mapping => _mapping ??= CreateMapping();

    private RazerHidMappingViewModel CreateMapping()
    {
        var mapping = _mappingFactory?.Invoke() ?? CreateDefaultMapping();
        mapping.PropertyChanged += (_, args) =>
        {
            if (_macroRefreshPending) OnMacroMappingStateChanged(mapping, args.PropertyName);
            if (args.PropertyName == nameof(RazerHidMappingViewModel.IsBusy))
                OnPropertyChanged(nameof(CanSaveKeyboardMappingToOnboard));
            if (args.PropertyName == nameof(RazerHidMappingViewModel.ReadErrorText))
            {
                OnPropertyChanged(nameof(StatusText));
                OnPropertyChanged(nameof(ProtocolAvailableCount));
                OnPropertyChanged(nameof(ProtocolDetails));
            }
        };
        return mapping;
    }

    private RazerHidMappingViewModel CreateDefaultMapping()
    {
        var host = Connection.UsesHostKeyboard
            ? new RazerHostKeyboardTransport(_service, Connection, _getActiveProfile, _saveProfileAsync) : null;
        var mapping = new RazerHidMappingViewModel(
            host is null ? new RazerHidMappingTransport(_service, Connection) : host,
            host is not null || Has(RazerHidBackendCapability.MappingWrite),
            host is null && !IsLegacyMappingMouse && RazerOnboardMacroDevices.Products.Contains(Connection.Definition.ProductId)
                ? CreateService
                : null,
            _localMacros,
            productId: Connection.Definition.ProductId,
            deviceKind: Connection.Definition.Category == DeviceCategory.Keyboard
                ? RazerMappingDeviceKind.Keyboard
                : RazerMappingDeviceKind.Mouse,
            actionCatalog: IsLegacyMappingMouse
                ? new RazerLegacyMouseMappingActionCatalog(Connection.Definition.ProductId,
                    canWriteDpi: Has(RazerHidBackendCapability.DpiWrite),
                    canReadDpi: Has(RazerHidBackendCapability.DpiRead))
                : host is not null || RazerKeypadInputCatalog.UsesHostMapping(Connection.Definition.ProductId)
                ? new RazerTartarusProMappingActionCatalog(Connection.Definition.ProductId)
                : IsNagaMouse
                ? new RazerNagaMappingActionCatalog(Connection.Definition.ProductId)
                : IsKeypad
                    ? new RazerKeypadMappingActionCatalog(Connection.Definition.ProductId)
                    // Every keyboard needs its own names: the shared catalog maps
                    // firmware/HID ids 1..15 and 0x34..0x6A to mouse buttons.
                    : Connection.Definition.Category == DeviceCategory.Keyboard
                        ? new RazerKeyboardMappingActionCatalog(Connection.Definition.ProductId)
                        : null,
            mappingProfileSaver: host is null ? PersistMappingProfileAsync : host.SaveAsync,
            afterApplyAsync: IsKeyboard && host is null ? RecordKeyboardMappingAppliedAsync : null,
            mappingCompletedAsync: MappingAppliedAsync,
            softwareMappingPreflightAsync: host is null ? SoftwareMappingPreflightAsync : host.PreflightAsync,
            canWriteOnboardMacros:
                host is null && !IsLegacyMappingMouse &&
                Has(RazerHidBackendCapability.MacroStorageDataWrite) &&
                Has(RazerHidBackendCapability.MacroStorageNameWrite),
            softwareTriggerResolver: ResolveSoftwareMacroTrigger,
            softwareTriggerBinder: SoftwareMacroBinder,
            softwareTriggerClearer: SoftwareMacroClearer,
            softwareProfiles: () => _getSoftwareProfileNames is not null
                ? _getSoftwareProfileNames()
                : _getAutoApplyProfileDocument?.Invoke() is { } document
                    ? ProfileCatalog.GetNames(document)
                    : [],
            onboardProfiles: CurrentOnboardProfileChoices,
            keypadMacroTransactionFactory: KeypadMacroTransactionFactory,
            log: _log,
            systemMacros: () => _getActiveProfile is null
                ? []
                : SystemMacroCatalog.Bindings(_getActiveProfile().SystemMacros),
            isHostMapped: Connection.Definition.Category == DeviceCategory.Mouse &&
                !IsLegacyMappingMouse && _driverModeResolver is not null
                ? () => _driverModeResolver(Connection.Definition.ProductId)
                : null,
            restoreNormalMode: Connection.Definition.Category == DeviceCategory.Mouse &&
                !IsLegacyMappingMouse && _driverModeRestore is not null
                ? token => _driverModeRestore(Connection.Definition.ProductId, token)
                : null)
        {
            DeviceInstanceId = Connection.InstanceId,
            AnalogHostProfile = IsAnalogHostKeyboard && _saveProfileAsync is not null ? CurrentAnalogKeyboard : null,
        };
        return mapping;
    }

    private bool IsAnalogHostKeyboard => Connection.Definition.ProductId == RazerAnalogHostOptions.ProductId;

    private KeyboardProfileSettings? CurrentAnalogKeyboard() => _getActiveProfile?.Invoke() is { } profile
        ? RazerHidMappingProfileSnapshot.EffectiveKeyboard(profile, Connection, _powerStateProvider?.Invoke() ?? default)
        : null;

    private KeyboardProfileSettings KeyboardMappingTarget(DeviceProfileSettings device) =>
        IsAnalogHostKeyboard && CurrentAnalogKeyboard() is { } source &&
        !ReferenceEquals(source, _getActiveProfile!().Global.Keyboard) ? source : device.Keyboard;

    private IReadOnlyDictionary<string, string>? MappingProtocolErrors
    {
        get
        {
            Dictionary<string, string>? errors = null;
            if (_basicState is not null)
            {
                errors = _basicState.Errors
                    .Where(pair => !RazerHidDeviceService.IsWirelessLinkDownMessage(pair.Value))
                    .ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal);
            }
            if (!Connection.UsesHostKeyboard && !_wirelessIdle && _mapping is { ReadErrorText.Length: > 0 } mapping)
            {
                errors ??= new Dictionary<string, string>(StringComparer.Ordinal);
                errors[nameof(RazerHidBackendCapability.MappingRead)] = mapping.ReadErrorText;
            }
            return errors;
        }
    }

    private MacroInput? ResolveDefaultSoftwareMacroTrigger(byte buttonId)
    {
        if (Connection.UsesHostKeyboard)
            return RazerHostKeyboardCatalog.TryGetHook(Connection.Definition.ProductId, buttonId, out _)
                ? RazerKeypadMappingRuntime.KeyboardTrigger(Connection.Definition.ProductId, Connection.InstanceId, buttonId) : null;
        if (RazerKeypadInputCatalog.UsesHostMapping(Connection.Definition.ProductId) ||
            IsLegacyMappingMouse)
        {
            return new MacroInput
            {
                Kind = MacroInputKind.RazerKey,
                DeviceId = Connection.Definition.ProductId,
                InstanceId = Connection.InstanceId,
                RazerKeyCode = buttonId,
            };
        }

        if (Connection.Definition.Category == DeviceCategory.Keyboard)
        {
            return RazerKeyboardMacroTriggerResolver.Resolve(
                buttonId, Connection.Definition.ProductId);
        }

        if (Connection.Definition.Category != DeviceCategory.Mouse)
        {
            return null;
        }

        return RazerMouseMacroTriggerResolver.Resolve(
            Connection.Definition.ProductId,
            buttonId,
            IsNagaMouse);
    }

    private MacroInput? ResolveSoftwareMacroTrigger(byte buttonId)
    {
        var input = (SoftwareMacroTriggerResolver ?? ResolveDefaultSoftwareMacroTrigger)(buttonId);
        if (input is { Kind: MacroInputKind.Keyboard, DeviceId: 0 })
        {
            // The trigger binder locates the device by id; keyboard inputs carry
            // none, so stamp the page's device before the shortcut is bound.
            input = input.Clone();
            input.DeviceId = Connection.Definition.ProductId;
            input.InstanceId = Connection.InstanceId;
        }

        return input;
    }

    private async Task PersistMappingProfileAsync(
        IReadOnlyList<ButtonMappingProfile> mappings,
        CancellationToken cancellationToken)
    {
        if (mappings.Count == 0 && !UsesLegacyMouseSoftwareMapping)
        {
            return;
        }
        if (_getActiveProfile is null || _saveProfileAsync is null)
        {
            if (IsAnalogHostKeyboard || RazerKeypadInputCatalog.UsesHostMapping(Connection.Definition.ProductId) ||
                UsesLegacyMouseSoftwareMapping)
                throw new InvalidOperationException(AppStrings.Text("MacroSaveFailed"));
            return;
        }

        if (ResolveDeviceProfileSettings() is not { } settings)
        {
            if (IsAnalogHostKeyboard && mappings.Any(row => row.AnalogHost.HasValue))
                throw new InvalidOperationException(AppStrings.Text("MappingAnalogProfileChanged"));
            return;
        }
        if (IsKeyboard)
        {
            if (RazerKeypadKeymapProfiles.SupportsKeymaps(Connection.Definition.ProductId) &&
                RazerHidDeviceService.UsesHostKeypadMapping(Connection))
            {
                var previousKeymaps = settings.Keyboard.Keymaps;
                var previousActiveKeymap = settings.Keyboard.ActiveKeymapId;
                var previousMappings = settings.Keyboard.ButtonMappings;
                var hadGamepadExtra = settings.Extras.TryGetValue(RazerKeypadGamepadProfiles.SettingKey, out var previousGamepadExtra);
                var keymaps = await _service.GetKeypadKeymapSetAsync(Connection, cancellationToken)
                    .ConfigureAwait(true);
                RazerKeypadKeymapProfiles.WriteToSettings(settings, keymaps);
                var keymapSaved = false;
                try
                {
                    keymapSaved = await _saveProfileAsync(cancellationToken).ConfigureAwait(true);
                    if (keymapSaved) return;
                    throw new IOException("RazerHid keymaps could not be saved to the profile.");
                }
                finally
                {
                    if (!keymapSaved)
                    {
                        settings.Keyboard.Keymaps = previousKeymaps;
                        settings.Keyboard.ActiveKeymapId = previousActiveKeymap;
                        settings.Keyboard.ButtonMappings = previousMappings;
                        if (hadGamepadExtra && previousGamepadExtra is not null)
                            settings.Extras[RazerKeypadGamepadProfiles.SettingKey] = previousGamepadExtra;
                        else
                            settings.Extras.Remove(RazerKeypadGamepadProfiles.SettingKey);
                    }
                }
            }

            await RazerHidMappingProfileSnapshot.SaveKeyboardAsync(_service, Connection, Has(RazerHidBackendCapability.OnboardProfileRead),
                KeyboardMappingTarget(settings), IsAnalogHostKeyboard ? CurrentAnalogKeyboard : null,
                Mapping, mappings, _saveProfileAsync, cancellationToken);
            return;
        }
        else
        {
            var mode = mappings.Count > 0 ? mappings[0].Mode ?? 0 : (byte)0;
            var previous = settings.Viper.ButtonMappings;
            settings.Viper.ButtonMappings = UsesLegacyMouseSoftwareMapping
                ? mappings.Select(mapping => mapping.Clone()).ToList()
                : RazerHidMappingActions.MergeButtonMappings(previous, mappings, mode);
            var saved = false;
            try
            {
                saved = await _saveProfileAsync(cancellationToken).ConfigureAwait(true);
                if (saved) return;
            }
            finally
            {
                if (!saved) settings.Viper.ButtonMappings = previous;
            }
        }

        throw new IOException("RazerHid mapping could not be saved to the profile.");
    }

    public Visibility MappingVisibility => VisibleWhen(
        Connection.Definition.Category is DeviceCategory.Mouse or DeviceCategory.Keyboard &&
        (Connection.UsesHostKeyboard || Has(RazerHidBackendCapability.MappingRead)));

    public Task LoadMappingAsync(CancellationToken cancellationToken = default) =>
        Mapping.ReadAsync(cancellationToken, force: true);

    internal void InvalidateMapping()
    {
        if (_mapping is { IsLoaded: true } mapping)
        {
            _ = mapping.ReadAsync();
        }
    }

    public Task ApplyMappingAsync(CancellationToken cancellationToken = default) =>
        Mapping.ApplyAsync(cancellationToken);
}
