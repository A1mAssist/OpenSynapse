using System.ComponentModel;
using System.Runtime.CompilerServices;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using OpenSynapse.Core.Devices;
using OpenSynapse.Core.Profiles;
using OpenSynapse.Core.Sensors;
using OpenSynapse.Windows.Devices;
using OpenSynapse.Windows.Input;
using OpenSynapse.Windows.Macros;
using OpenSynapse.Windows.Protocols;
using Windows.UI;

namespace OpenSynapse.App.ViewModels;

public sealed class RazerKeyboardDeviceRowViewModel : INotifyPropertyChanged, IDeviceBatteryRow
{
    private static readonly Brush ConnectedBrush =
        new SolidColorBrush(Color.FromArgb(255, 68, 214, 44));
    private static readonly Brush PartialBrush =
        new SolidColorBrush(Color.FromArgb(255, 240, 185, 90));
    private Task? _loadTask;

    public RazerKeyboardDeviceRowViewModel(
        RazerKeyboardConnection connection,
        Action<string>? diagnostic = null,
        Func<ProfileDocument>? getProfile = null,
        Func<CancellationToken, Task<bool>>? saveProfile = null,
        IPerformanceMonitor? performanceMonitor = null)
    {
        Connection = connection;
        Detail = new RazerKeyboardViewModel(connection, diagnostic, getProfile, saveProfile);
        Detail.PerformanceMonitor = performanceMonitor;
        Detail.PropertyChanged += DetailPropertyChanged;
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    public RazerKeyboardConnection Connection { get; }
    public RazerKeyboardViewModel Detail { get; }
    public DeviceCategory HardwareCategory => DeviceCategory.Keyboard;
    public string Name => DeviceDisplayNames.ProductName(Connection.Name, DeviceCategory.Keyboard);
    public string Category => AppStrings.Text("RazerKeyboardCategory");
    public string Identity => $"VID_1532 / PID_{Connection.DisplayProductId:X4}";
    public string IconGlyph => "\uE765";
    public string Status => Detail.IsWirelessIdle
        ? AppStrings.Text("ViperStatusWirelessIdle")
        : AppStrings.Text("BlackSharkStatusConnected");
    public string Capability => Detail.CapabilityText;
    public Brush StatusBrush => Detail.IsWirelessIdle || !Detail.HasCapabilityProbe ||
        Detail.ProtocolAvailableCount == Detail.ProtocolTotalCount
            ? ConnectedBrush
            : PartialBrush;
    public string Error => string.Empty;
    public bool IsBatteryAvailable => Detail.BatteryPercent is not null;
    public string BatteryText => Detail.BatteryPercent is { } value ? $"{value}%" : string.Empty;
    public int? BatteryPercent => Detail.BatteryPercent;

    internal void SetBatteryPercent(int percent) => Detail.SetBatteryPercent(percent);

    public Task EnsureLoadedAsync(CancellationToken cancellationToken = default) =>
        _loadTask ??= Detail.LoadAsync(cancellationToken);

    private void DetailPropertyChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName is nameof(RazerKeyboardViewModel.CapabilityText) or
            nameof(RazerKeyboardViewModel.ProtocolAvailableCount) or
            nameof(RazerKeyboardViewModel.HasCapabilityProbe))
        {
            PropertyChanged?.Invoke(this, new(nameof(Capability)));
            PropertyChanged?.Invoke(this, new(nameof(StatusBrush)));
        }
        if (args.PropertyName is nameof(RazerKeyboardViewModel.IsWirelessIdle))
        {
            PropertyChanged?.Invoke(this, new(nameof(Status)));
            PropertyChanged?.Invoke(this, new(nameof(StatusBrush)));
        }

        if (args.PropertyName is nameof(RazerKeyboardViewModel.BatteryPercent))
        {
            PropertyChanged?.Invoke(this, new(nameof(IsBatteryAvailable)));
            PropertyChanged?.Invoke(this, new(nameof(BatteryText)));
            PropertyChanged?.Invoke(this, new(nameof(BatteryPercent)));
        }
    }

    public void RefreshLocalization()
    {
        Detail.RefreshLocalization();
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(string.Empty));
    }
}

public sealed partial class RazerKeyboardViewModel : INotifyPropertyChanged
{
    private readonly int[] PollingRates;

    private readonly RazerKeyboardConnection _connection;
    private readonly DispatcherQueue? _dispatcher = DispatcherQueue.GetForCurrentThread();
    private readonly Action<string>? _diagnostic;
    private readonly Func<ProfileDocument>? _getProfile;
    private readonly Func<CancellationToken, Task<bool>>? _saveProfile;
    private readonly IRazerFeatureTransport _transport = new RazerFeatureTransport();
    private bool _isBusy;
    private string _errorText = string.Empty;
    private string _operationStatusText = string.Empty;
    private string _firmwareText = "--";
    private string _serialText = "--";
    private string _batteryText = "--";
    private string _chargingText = "--";
    private bool _gameModeEnabled;
    private int _selectedPollingIndex;
    private bool _appliedGameMode;
    private int _appliedPollingIndex;
    private bool _hasGameMode;
    private bool _hasLighting;
    private bool _hasBrightness;
    private double _brightness = 100;
    private int _selectedEffectIndex;
    private Color _primaryColor = Color.FromArgb(255, 0, 255, 0);
    private Color _secondaryColor = Color.FromArgb(255, 255, 0, 0);
    private bool _hasPolling;
    private bool _hasBattery;
    private bool _hasFirmware;
    private bool _hasSerial;
    private bool _hasMapping;
    private bool _gameModeRefreshInFlight;
    private int _gameModeWriteVersion;
    private bool _capabilityProbed;
    private bool _isWirelessIdle;
    private long _nextWirelessIdleRetryAt;
    private const long WirelessIdleRetryMilliseconds = 30_000;
    private RazerKeyboardService? _mappingService;
    private RazerHidMappingViewModel? _mapping;
    private KeyboardAnalogViewModel? _analog;
    private Microsoft.UI.Xaml.Visibility _mappingVisibility = Microsoft.UI.Xaml.Visibility.Collapsed;

    public Func<string, OpenSynapse.Core.Macros.MacroInput,
        OpenSynapse.Core.Macros.MacroTriggerMode, OpenSynapse.Core.Macros.MacroPlaybackMode,
        int, bool, OpenSynapse.Core.Macros.MacroSoftwareBinding?, CancellationToken,
        Task<string?>>? SoftwareMacroBinder { get; set; }

    public Func<string, OpenSynapse.Core.Macros.MacroInput, bool, CancellationToken, Task<string?>>? SoftwareMacroClearer { get; set; }

    public RazerKeyboardViewModel(
        RazerKeyboardConnection connection,
        Action<string>? diagnostic = null,
        Func<ProfileDocument>? getProfile = null,
        Func<CancellationToken, Task<bool>>? saveProfile = null)
    {
        _connection = connection;
        PollingRates = connection.SupportedPollingRates.ToArray();
        _diagnostic = diagnostic;
        _getProfile = getProfile;
        _saveProfile = saveProfile;
        OledContent = new OledContentViewModel(
            BuildOledContentCapability,
            () => OpenService() as IRazerOledContentService,
            () => PerformanceMonitor,
            (payload, token) => OpenService().SetOledSystemInformationAsync(payload, token),
            (visualizerType, amplitudes, token) =>
                OpenService().SetOledAudioMeterAsync(visualizerType, amplitudes, token),
            () => 0,
            () => OledDisplayOptions.ToTimeFormatWire(OledSystemInfoTimeFormatIndex),
            () => checked((byte)OledVisualizerType),
            () => new OpenSynapse.Windows.Sensors.WindowsPowerSourceProvider().BatteryPercent,
            () =>
            {
                if (!BeginOperation()) return false;
                IsBusy = true;
                return true;
            },
            () => IsBusy = false,
            diagnostic);
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    internal RazerKeyboardViewModel(RazerKeyboardConnection connection, IRazerFeatureTransport transport,
        Func<ProfileDocument> getProfile, Func<CancellationToken, Task<bool>> saveProfile)
        : this(connection, getProfile: getProfile, saveProfile: saveProfile) => _transport = transport;

    public string Name => DeviceDisplayNames.ProductName(_connection.Name, DeviceCategory.Keyboard);
    public string CategoryText => AppStrings.Text("RazerKeyboardCategory");
    public string Identity => $"VID_1532 / PID_{_connection.DisplayProductId:X4}";
    public string DevicePath => _connection.DevicePath;
    public bool IsWirelessIdle
    {
        get => _isWirelessIdle;
        private set
        {
            if (!SetField(ref _isWirelessIdle, value)) return;
            OnPropertyChanged(nameof(StatusText));
            OnPropertyChanged(nameof(CapabilityText));
        }
    }
    public string StatusText => IsWirelessIdle
        ? AppStrings.Text("ViperStatusWirelessIdle")
        : AppStrings.Text("BlackSharkStatusConnected");
    public bool HasCapabilityProbe => _capabilityProbed;
    private AnalogKeyboardLayout? AnalogLayout => RazerKeyboardService.GetTriggerLayout(_connection.DisplayProductId);
    public KeyboardAnalogViewModel? Analog => AnalogLayout is { } layout
        ? _analog ??= new KeyboardAnalogViewModel(layout, OpenService) : null;
    public Visibility AnalogVisibility => AnalogLayout is null ? Visibility.Collapsed : Visibility.Visible;
    public Visibility DeadZoneVisibility => AnalogLayout?.SupportsBottomDeadZone == true ? Visibility.Visible : Visibility.Collapsed;
    public Visibility KeyEditorVisibility => AnalogLayout is null ? MappingVisibility : Visibility.Visible;
    public Visibility KeyDiagramVisibility => RazerKeyboardService.GetAnalogLayout(_connection.DisplayProductId) is null
        ? MappingVisibility : Visibility.Visible;
    // Firmware, serial, game mode, polling, lighting, brightness and mapping.
    public int ProtocolTotalCount => PollingRates.Length > 0 ? 7 : 6;
    public int ProtocolAvailableCount =>
        (_hasFirmware ? 1 : 0) +
        (_hasSerial ? 1 : 0) +
        (_hasGameMode ? 1 : 0) +
        (_hasPolling ? 1 : 0) +
        (_hasLighting ? 1 : 0) +
        (_hasBrightness ? 1 : 0) +
        (_hasMapping ? 1 : 0);
    public string CapabilityText => IsWirelessIdle
        ? AppStrings.Text("ViperStatusWirelessIdle")
        : !_capabilityProbed
            ? AppStrings.Text("BlackSharkStatusConnected")
            : AppStrings.FormatText("ProtocolAvailableCount", ProtocolAvailableCount, ProtocolTotalCount);

    public string FirmwareText { get => _firmwareText; private set => SetField(ref _firmwareText, value); }
    public string SerialText { get => _serialText; private set => SetField(ref _serialText, value); }
    public string BatteryText { get => _batteryText; private set => SetField(ref _batteryText, value); }
    public int? BatteryPercent { get; private set; }
    public string ChargingText { get => _chargingText; private set => SetField(ref _chargingText, value); }

    public bool GameModeEnabled
    {
        get => _gameModeEnabled;
        set => SetField(ref _gameModeEnabled, value);
    }

    public int SelectedPollingIndex
    {
        get => _selectedPollingIndex;
        set => SetField(ref _selectedPollingIndex, PollingRates.Length == 0
            ? 0 : Math.Clamp(value, 0, PollingRates.Length - 1));
    }

    public string PollingRateText => PollingRates.Length == 0 ? string.Empty
        : $"{PollingRates[SelectedPollingIndex]} Hz";

    private static readonly RazerChromaEffect[] Effects =
        [RazerChromaEffect.Off, RazerChromaEffect.Static, RazerChromaEffect.Breathing, RazerChromaEffect.Spectrum];

    public IReadOnlyList<string> LightingEffectOptions =>
    [
        AppStrings.Text("RazerLightingEffectOff"),
        AppStrings.Text("RazerLightingEffectStatic"),
        AppStrings.Text("RazerLightingEffectBreathing"),
        AppStrings.Text("RazerLightingEffectSpectrum"),
    ];

    public int SelectedLightingEffectIndex
    {
        get => _selectedEffectIndex;
        set
        {
            if (!SetField(ref _selectedEffectIndex, Math.Clamp(value, 0, Effects.Length - 1))) return;
            OnPropertyChanged(nameof(SecondaryColorVisibility));
        }
    }

    public double Brightness
    {
        get => _brightness;
        set
        {
            if (!SetField(ref _brightness, Math.Clamp(value, 0, 100))) return;
            OnPropertyChanged(nameof(BrightnessText));
        }
    }

    public string BrightnessText => $"{Math.Round(Brightness)}%";

    public Color PrimaryColor
    {
        get => _primaryColor;
        set => SetField(ref _primaryColor, value);
    }

    public Color SecondaryColor
    {
        get => _secondaryColor;
        set => SetField(ref _secondaryColor, value);
    }

    public Microsoft.UI.Xaml.Visibility SecondaryColorVisibility =>
        Effects[_selectedEffectIndex] == RazerChromaEffect.Breathing
            ? Microsoft.UI.Xaml.Visibility.Visible
            : Microsoft.UI.Xaml.Visibility.Collapsed;

    public Microsoft.UI.Xaml.Visibility LightingVisibility =>
        _hasLighting ? Microsoft.UI.Xaml.Visibility.Visible : Microsoft.UI.Xaml.Visibility.Collapsed;
    public Microsoft.UI.Xaml.Visibility BrightnessVisibility =>
        _hasBrightness ? Microsoft.UI.Xaml.Visibility.Visible : Microsoft.UI.Xaml.Visibility.Collapsed;
    public IReadOnlyList<string> PollingOptions => PollingRates.Select(rate => $"{rate} Hz").ToArray();

    public bool IsBusy
    {
        get => _isBusy;
        private set
        {
            if (!SetField(ref _isBusy, value)) return;
            OnPropertyChanged(nameof(CanEdit));
            OnPropertyChanged(nameof(CanReadModTap));
            OnPropertyChanged(nameof(CanEditModTap));
            OnPropertyChanged(nameof(CanRecordOnboardMacro));
            OledContent?.RefreshCapability();
        }
    }

    public bool CanEdit => !IsBusy && !IsFirmwareMaintained;
    public string ErrorText { get => _errorText; private set => SetField(ref _errorText, value); }
    public bool HasError => !string.IsNullOrWhiteSpace(ErrorText);

    public string OperationStatusText
    {
        get => _operationStatusText;
        private set
        {
            if (SetField(ref _operationStatusText, value))
            {
                OnPropertyChanged(nameof(OperationStatusVisibility));
            }
        }
    }

    public Visibility OperationStatusVisibility =>
        string.IsNullOrWhiteSpace(OperationStatusText) ? Visibility.Collapsed : Visibility.Visible;

    public Microsoft.UI.Xaml.Visibility GameModeVisibility =>
        _hasGameMode ? Microsoft.UI.Xaml.Visibility.Visible : Microsoft.UI.Xaml.Visibility.Collapsed;
    public Microsoft.UI.Xaml.Visibility PollingVisibility =>
        _hasPolling ? Microsoft.UI.Xaml.Visibility.Visible : Microsoft.UI.Xaml.Visibility.Collapsed;
    public Microsoft.UI.Xaml.Visibility BatteryVisibility =>
        _hasBattery ? Microsoft.UI.Xaml.Visibility.Visible : Microsoft.UI.Xaml.Visibility.Collapsed;
    public Microsoft.UI.Xaml.Visibility MappingVisibility
    {
        get => _mappingVisibility;
        private set
        {
            if (_mappingVisibility == value) return;
            _mappingVisibility = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(KeyEditorVisibility));
            OnPropertyChanged(nameof(KeyDiagramVisibility));
        }
    }
    public RazerHidMappingViewModel Mapping =>
        _mapping ??= new RazerHidMappingViewModel(
            new RazerKeyboardMappingTransport(MappingService),
            canWrite: true,
            macroServiceFactory: CreateService,
            log: _diagnostic,
            localMacros: () => Onboard.LocalMacroProvider?.Invoke() ?? [],
            actionCatalog: new RazerKeyboardMappingActionCatalog(_connection.ProductId),
            mappingProfileSaver: PersistMappingProfileAsync,
            productId: RazerProductAliases.Canonical(_connection.ProductId),
            deviceKind: RazerMappingDeviceKind.Keyboard,
            canWriteOnboardMacros:
                RazerOnboardMacroDevices.Keyboards.Contains(_connection.ProductId),
            softwareTriggerResolver: buttonId =>
                RazerKeyboardMacroTriggerResolver.Resolve(buttonId, _connection.DisplayProductId),
            softwareTriggerBinder: SoftwareMacroBinder,
            softwareTriggerClearer: SoftwareMacroClearer,
            softwareMappingPreflightAsync: CheckMacroKeyReaderAsync,
            softwareProfiles: () => _getProfile is null
                ? []
                : ProfileCatalog.GetNames(_getProfile()),
            systemMacros: ActiveSystemMacros) { DeviceInstanceId = _connection.PhysicalDeviceKey };

    private IReadOnlyList<OpenSynapse.Core.Macros.MacroDefinition> ActiveSystemMacros()
    {
        if (_getProfile is null)
        {
            return [];
        }

        var document = _getProfile();
        return document.Profiles.TryGetValue(document.ActiveProfileName, out var active)
            ? OpenSynapse.Core.Macros.SystemMacroCatalog.Bindings(active.SystemMacros)
            : [];
    }

    private RazerKeyboardService MappingService => _mappingService ??= OpenService();

    internal Func<string?>? ProfileNameOverride { get; set; }
    internal Func<bool>? IsExternalLightingActive { get; set; }

    private ProfileDocument? CurrentKeyboardProfile()
    {
        var document = _getProfile?.Invoke();
        return document is not null && ProfileNameOverride?.Invoke() is { } name &&
            document.Profiles.ContainsKey(name) && name != document.ActiveProfileName
                ? DeviceProfileSelection.For(document, name) : document;
    }

    internal string ProfileDeviceKey =>
        $"{0x1532:X4}:{RazerProductAliases.Canonical(_connection.ProductId):X4}";

    private bool IsExcludedFromActiveProfile() => IsExcludedFrom(CurrentKeyboardProfile());

    private bool IsExcludedFrom(ProfileDocument? document)
    {
        if (document is null ||
            !document.Profiles.TryGetValue(document.ActiveProfileName, out var profile))
        {
            return false;
        }
        return ProfileDeviceBindings.IsExcluded(profile, ProfileDeviceKey);
    }

    internal void Shutdown()
    {
        CancelOnboardMacroRecording();
        ReleaseGameModeSuppression();
        DisposeFirmware();
    }

    private async Task PersistMappingProfileAsync(
        IReadOnlyList<ButtonMappingProfile> mappings,
        CancellationToken cancellationToken)
    {
        var document = CurrentKeyboardProfile();
        if (mappings.Count == 0 || document is null || _saveProfile is null ||
            IsExcludedFrom(document))
        {
            return;
        }

        var created = !document.Devices.TryGetValue(ProfileDeviceKey, out var device);
        device ??= new DeviceProfileSettings();
        var previous = device.Keyboard.ButtonMappings;
        device.Keyboard.ButtonMappings = RazerHidMappingActions.MergeButtonMappings(
            previous, mappings, mappings[0].Mode ?? 0, _connection.ProductId);
        if (created)
        {
            document.Devices[ProfileDeviceKey] = device;
        }
        var saved = false;
        try
        {
            saved = await _saveProfile(cancellationToken).ConfigureAwait(true);
            if (saved) return;
        }
        finally
        {
            if (!saved)
            {
                device.Keyboard.ButtonMappings = previous;
                if (created) document.Devices.Remove(ProfileDeviceKey);
            }
        }
        throw new IOException("Keyboard mapping could not be saved to the profile.");
    }

    public Task LoadAsync(CancellationToken cancellationToken = default) =>
        RunOnUiThreadAsync(() => LoadCoreAsync(cancellationToken));

    private async Task LoadCoreAsync(CancellationToken cancellationToken)
    {
        if (!BeginOperation()) return;
        _nextWirelessIdleRetryAt = Environment.TickCount64 + WirelessIdleRetryMilliseconds;
        AdvanceGameModeVersion();
        ApplyState(new(null, null, null, null, null, null, []));
        try
        {
            var state = await OpenService().ReadStateAsync(cancellationToken);
            ApplyState(state);
            if (state.IsWirelessIdle)
            {
                _nextWirelessIdleRetryAt = Environment.TickCount64 + WirelessIdleRetryMilliseconds;
                ErrorText = string.Empty;
                return;
            }
            await LoadOptionalStateAsync(cancellationToken).ConfigureAwait(true);
            // Keep the transport's own reason in the report: "did not respond" alone hides
            // whether the device rejected, timed out or answered a different transaction.
            ApplyReadError(state);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (Exception exception) when (IsExpectedException(exception))
        {
            ErrorText = exception.Message;
        }
        finally
        {
            IsBusy = false;
            _capabilityProbed = true;
            OnPropertyChanged(nameof(HasCapabilityProbe));
            OnPropertyChanged(nameof(ProtocolAvailableCount));
            OnPropertyChanged(nameof(CapabilityText));
        }

        await ApplyPersistedProfileAsync(PowerSourceKind.Unknown, cancellationToken);
        UpdateGameModeSuppression();
    }

    [ProfileSetting("keyboard.game-mode", DeviceCategory.Keyboard)]
    public Task ApplyGameModeAsync(CancellationToken cancellationToken = default) =>
        RunOnUiThreadAsync(() => ApplyGameModeCoreAsync(cancellationToken));

    private async Task ApplyGameModeCoreAsync(CancellationToken cancellationToken)
    {
        if (!_hasGameMode) return;
        var previous = _appliedGameMode;
        var desired = GameModeEnabled;
        AdvanceGameModeVersion();
        if (!await RunWriteResultAsync(
                (service, token) => service.SetGameModeAsync(desired, token), cancellationToken))
        {
            return;
        }

        _appliedGameMode = desired;
        AdvanceGameModeVersion();
        await SaveKeyboardSettingAsync(
            settings => settings.GamingModeEnabled = desired,
            settings => settings.GamingModeEnabled = previous,
            () =>
            {
                AdvanceGameModeVersion();
                GameModeEnabled = previous;
                _appliedGameMode = previous;
            },
            async token =>
            {
                await RunWriteResultAsync(
                    (service, rollbackToken) => service.SetGameModeAsync(previous, rollbackToken), token);
                AdvanceGameModeVersion();
            },
            cancellationToken);
        UpdateGameModeSuppression();
    }

    [ProfileSetting("keyboard.polling-rate", DeviceCategory.Keyboard)]
    public async Task ApplyPollingAsync(CancellationToken cancellationToken = default)
    {
        if (!_hasPolling) return;
        var previous = _appliedPollingIndex;
        var index = SelectedPollingIndex;
        var rate = PollingRates[index];
        if (!await RunWriteResultAsync(
                (service, token) => service.SetPollingRateAsync(rate, token), cancellationToken))
        {
            return;
        }

        _appliedPollingIndex = index;
        await SaveKeyboardSettingAsync(
            settings => settings.PollingRateHertz = rate,
            settings => settings.PollingRateHertz = PollingRates[previous],
            () =>
            {
                SelectedPollingIndex = previous;
                _appliedPollingIndex = previous;
            },
            token => RunWriteResultAsync(
                (service, rollbackToken) => service.SetPollingRateAsync(PollingRates[previous], rollbackToken),
                token),
            cancellationToken);
    }

    public void RefreshLocalization()
    {
        _firmware?.RefreshLocalization();
        OnPropertyChanged(string.Empty);
    }

    /// <summary>Poll the firmware's real game-mode state so Fn+F10 updates the toggle.</summary>
    internal async Task RefreshGameModeAsync(CancellationToken cancellationToken = default)
    {
        if (!_hasGameMode || IsBusy || _restoringProfile || _gameModeRefreshInFlight) return;
        _gameModeRefreshInFlight = true;
        var version = Volatile.Read(ref _gameModeWriteVersion);
        try
        {
            var service = OpenService();
            var enabled = await service.ReadGameModeStateAsync(cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            RazerKeyboardGameModeOptions? options = null;
            if (RazerKeyboardService.SupportsCustomGameModeOptions(_connection.ProductId))
            {
                options = await service.ReadGameModeOptionsAsync(cancellationToken).ConfigureAwait(false);
            }

            await RunOnUiThreadAsync(() =>
            {
                if (cancellationToken.IsCancellationRequested || Volatile.Read(ref _gameModeWriteVersion) != version) return;
                if (_hasGameMode && enabled is bool state &&
                    GameModeEnabled == _appliedGameMode && _appliedGameMode != state)
                {
                    _appliedGameMode = state;
                    GameModeEnabled = state;
                }
                // Do not overwrite a pending unsaved toggle with an in-flight read.
                if (options is not null &&
                    GameModeDisableWindowsKey == _appliedGameModeDisableWindowsKey &&
                    GameModeDisableAltTab == _appliedGameModeDisableAltTab &&
                    GameModeDisableAltF4 == _appliedGameModeDisableAltF4)
                {
                    ApplyObservedGameModeOptions(options);
                }
                UpdateGameModeSuppression();
            }, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (Exception exception) when (IsExpectedException(exception))
        {
            _diagnostic?.Invoke($"game mode refresh failed: {exception.Message}");
        }
        finally
        {
            _gameModeRefreshInFlight = false;
        }
    }

    internal async Task RefreshLiveStateAsync(CancellationToken cancellationToken, Func<bool> triggersVisible, Func<bool> deadZoneVisible)
    {
        await RefreshWirelessStateAsync(force: false, cancellationToken).ConfigureAwait(true);
        if (IsWirelessIdle || cancellationToken.IsCancellationRequested) return;
        await RefreshGameModeAsync(cancellationToken).ConfigureAwait(true);
        if (cancellationToken.IsCancellationRequested) return;
        await RefreshAnalogProfileAsync(cancellationToken, triggersVisible, deadZoneVisible).ConfigureAwait(true);
        if (cancellationToken.IsCancellationRequested) return;
        await RefreshModTapAsync(cancellationToken).ConfigureAwait(true);
    }

    /// <summary>
    /// Samples the keyboard even while its page is hidden so a sleeping wireless
    /// deck suspends Studio output and a wake reloads the controls it skipped.
    /// </summary>
    internal Task<bool> RefreshWirelessStateAsync(
        bool force,
        CancellationToken cancellationToken = default) =>
        RefreshWirelessStateCoreAsync(force, cancellationToken);

    private async Task<bool> RefreshWirelessStateCoreAsync(
        bool force,
        CancellationToken cancellationToken)
    {
        if (IsBusy || _restoringProfile ||
            !force && Environment.TickCount64 < _nextWirelessIdleRetryAt) return false;
        var wasIdle = IsWirelessIdle;
        if (!BeginOperation()) return false;
        _nextWirelessIdleRetryAt = Environment.TickCount64 + WirelessIdleRetryMilliseconds;
        var refreshed = false;
        var woke = false;
        try
        {
            var state = await OpenService().ReadStateAsync(cancellationToken).ConfigureAwait(true);
            cancellationToken.ThrowIfCancellationRequested();
            ApplyState(state);
            refreshed = true;
            if (state.IsWirelessIdle)
            {
                ErrorText = string.Empty;
            }
            else if (!wasIdle)
            {
                ApplyReadError(state);
            }
            else
            {
                woke = HasCoreState(state);
                if (woke)
                {
                    ErrorText = string.Empty;
                    await LoadOptionalStateAsync(cancellationToken).ConfigureAwait(true);
                }
                ApplyReadError(state);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (Exception exception) when (IsExpectedException(exception))
        {
            IsWirelessIdle = false;
            ErrorText = exception.Message;
            _diagnostic?.Invoke($"keyboard wake refresh failed: {exception.Message}");
        }
        finally
        {
            IsBusy = false;
            _capabilityProbed = true;
            OnPropertyChanged(nameof(HasCapabilityProbe));
            OnPropertyChanged(nameof(ProtocolAvailableCount));
            OnPropertyChanged(nameof(CapabilityText));
        }

        if (woke && !cancellationToken.IsCancellationRequested)
        {
            if (IsExternalLightingActive?.Invoke() != true)
            {
                try
                {
                    await ApplyPersistedProfileAsync(PowerSourceKind.Unknown, cancellationToken)
                        .ConfigureAwait(true);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                }
                catch (Exception exception) when (IsExpectedException(exception))
                {
                    _diagnostic?.Invoke($"keyboard wake profile restore failed: {exception.Message}");
                }
            }
            UpdateGameModeSuppression();
        }
        return refreshed;
    }

    private async Task LoadOptionalStateAsync(CancellationToken cancellationToken)
    {
        if (Analog is { } analog)
            await analog.LoadAsync(cancellationToken).ConfigureAwait(true);
        if (IsExternalLightingActive?.Invoke() != true)
        {
            var lighting = await OpenChromaService().ReadStateAsync(cancellationToken).ConfigureAwait(true);
            // Legacy keyboards expose the effect commands even when this firmware will not
            // answer the read, so the card stays available and starts from the defaults.
            if (_connection.UsesLegacyChroma)
            {
                _hasLighting = true;
            }

            ApplyLighting(lighting);
        }
        else if (_connection.UsesLegacyChroma)
        {
            _hasLighting = true;
            OnPropertyChanged(nameof(LightingVisibility));
        }

        await LoadOledAsync(cancellationToken).ConfigureAwait(true);
        await LoadModTapAsync(cancellationToken).ConfigureAwait(true);
        await RefreshMappingAvailabilityAsync(cancellationToken).ConfigureAwait(true);
        if (MappingVisibility == Microsoft.UI.Xaml.Visibility.Visible && !Mapping.IsLoaded)
        {
            await Mapping.ReadAsync(cancellationToken).ConfigureAwait(true);
        }
    }

    internal async Task RefreshAnalogProfileAsync(CancellationToken cancellationToken, Func<bool> triggersVisible, Func<bool> deadZoneVisible)
    {
        if (IsBusy || IsWirelessIdle || _restoringProfile || Analog is not { } analog) return;
        try
        {
            await analog.RefreshLiveAsync(triggersVisible, deadZoneVisible, cancellationToken, _diagnostic);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (Exception exception) when (KeyboardAnalogViewModel.IsExpected(exception))
        {
            _diagnostic?.Invoke($"keyboard analog refresh failed: {exception.Message}");
        }
    }

    private RazerChromaStandardService OpenChromaService() =>
        new(
            _transport,
            _connection.DevicePath,
            TimeSpan.FromMilliseconds(20),
            _diagnostic,
            _connection.UsesLegacyChroma ? RazerChromaChannel.Legacy : RazerChromaChannel.Standard,
            _connection.DisplayProductId);

    private void ApplyLighting(RazerChromaStandardState state)
    {
        if (state.BrightnessPercent is byte brightness)
        {
            Brightness = brightness;
            _appliedBrightness = brightness;
            _hasLighting = true;
            _hasBrightness = true;
            OnPropertyChanged(nameof(BrightnessVisibility));
        }

        if (state.Effect is RazerChromaEffect effect)
        {
            var index = Array.IndexOf(Effects, effect);
            if (index >= 0)
            {
                SelectedLightingEffectIndex = index;
            }

            _hasLighting = true;
            if (state.Colors.Count >= 3)
            {
                PrimaryColor = Color.FromArgb(255, state.Colors[0], state.Colors[1], state.Colors[2]);
            }
            if (state.Colors.Count >= 6)
            {
                SecondaryColor = Color.FromArgb(255, state.Colors[3], state.Colors[4], state.Colors[5]);
            }

            _appliedEffectIndex = SelectedLightingEffectIndex;
            _hasAppliedEffect = index >= 0 &&
                (effect is RazerChromaEffect.Off or RazerChromaEffect.Spectrum ||
                 state.Colors.Count >= (effect == RazerChromaEffect.Static ? 3 : 6));
            _appliedPrimaryColor = PrimaryColor;
            _appliedSecondaryColor = SecondaryColor;
        }

        OnPropertyChanged(nameof(LightingVisibility));
    }

    private async Task RefreshMappingAvailabilityAsync(CancellationToken cancellationToken)
    {
        try
        {
            var ids = await MappingService.GetMappingButtonIdsAsync(cancellationToken).ConfigureAwait(true);
            if (ids.Count == 0)
            {
                var fallback = await RazerMappingAssetService.Shared.GetFallbackButtonIdsAsync(
                    RazerProductAliases.Canonical(_connection.ProductId),
                    RazerMappingDeviceKind.Keyboard,
                    cancellationToken).ConfigureAwait(true);
                if (fallback.Length > 0)
                {
                    MappingService.SetMappingFallbackButtonIds(fallback);
                    ids = await MappingService.GetMappingButtonIdsAsync(cancellationToken).ConfigureAwait(true);
                }
            }
            _hasMapping = ids.Any(id => id != 0);
            MappingVisibility = _hasMapping
                ? Microsoft.UI.Xaml.Visibility.Visible
                : Microsoft.UI.Xaml.Visibility.Collapsed;
        }
        catch (Exception exception) when (IsExpectedException(exception))
        {
            _diagnostic?.Invoke($"keyboard mapping unavailable: {exception.Message}");
            MappingVisibility = Microsoft.UI.Xaml.Visibility.Collapsed;
        }
    }

    private RazerKeyboardService OpenService() =>
        new(_transport, _connection.DevicePath, TimeSpan.FromMilliseconds(20), _diagnostic,
            _connection.DisplayProductId, oledFlashDevicePath: _connection.OledFlashDevicePath);

    internal Task<byte?> ReadActiveOnboardProfileIdAsync(CancellationToken cancellationToken = default) =>
        OpenService().TryGetActiveOnboardProfileIdAsync(cancellationToken);

    internal Task SetActiveOnboardProfileIdAsync(byte profileId, CancellationToken cancellationToken = default) =>
        OpenService().SetActiveOnboardProfileIdAsync(profileId, cancellationToken);

    internal async Task<StudioOnboardSlotInfo?> ReadOnboardSlotInfoAsync(
        CancellationToken cancellationToken = default)
    {
        var service = OpenService();
        try
        {
            IReadOnlyList<byte>? ids = null;
            try
            {
                ids = await service.TryGetOnboardProfileIdsAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (Exception exception) when (IsExpectedException(exception))
            {
            }

            var pointerSlots = RazerHidDeviceService.UsesOnboardProfilePointer(_connection.ProductId);
            var slots = ids is { Count: > 0 }
                ? (pointerSlots ? ids.Where(id => id >= 2) : ids).Distinct().OrderBy(id => id).ToArray()
                : (pointerSlots ? new byte[] { 2, 3, 4, 5 } : new byte[] { 1, 2, 3, 4, 5 });

            var names = new Dictionary<byte, string>();
            foreach (var slot in slots)
            {
                cancellationToken.ThrowIfCancellationRequested();
                try
                {
                    var name = await service.TryGetOnboardProfileNameAsync(slot, cancellationToken)
                        .ConfigureAwait(false);
                    if (!string.IsNullOrWhiteSpace(name)) names[slot] = name.Trim();
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception exception) when (IsExpectedException(exception))
                {
                }
            }

            return new StudioOnboardSlotInfo(slots, names);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception) when (IsExpectedException(exception))
        {
            _diagnostic?.Invoke($"keyboard onboard slots unavailable: {exception.Message}");
            return null;
        }
    }

    private async Task RunWriteAsync(
        Func<RazerKeyboardService, CancellationToken, Task> write,
        CancellationToken cancellationToken) =>
        await RunWriteResultAsync(write, cancellationToken);

    private async Task<bool> RunWriteResultAsync(
        Func<RazerKeyboardService, CancellationToken, Task> write,
        CancellationToken cancellationToken)
    {
        if (!BeginOperation()) return false;
        try
        {
            using var maintenance = RazerPeripheralFirmwareMaintenance.EnterOperation(
                _connection.DisplayProductId,
                RazerPeripheralFirmwareMaintenance.GetInstanceId(_connection.DisplayProductId, DevicePath));
            await write(OpenService(), cancellationToken);
            ErrorText = string.Empty;
            OperationStatusText = AppStrings.Text("BlackSharkSaved");
            return true;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (Exception exception) when (IsExpectedException(exception))
        {
            ErrorText = exception.Message;
            OperationStatusText = string.Empty;
        }
        finally
        {
            IsBusy = false;
        }
        return false;
    }

    private void ApplyState(RazerKeyboardState state)
    {
        // The reload placeholder clears stale values without reviving a proven idle
        // keyboard for one frame; a real error reply still ends the idle state.
        if (state.IsWirelessIdle || HasCoreState(state) || state.Errors.Count > 0)
        {
            IsWirelessIdle = state.IsWirelessIdle;
        }
        if (state.GameModeEnabled is not null || state.GameModeOptions is not null)
        {
            AdvanceGameModeVersion();
        }
        _hasGameMode = state.GameModeEnabled is not null;
        _hasPolling = state.PollingRate is { } rate && Array.IndexOf(PollingRates, rate) >= 0;
        OnPropertyChanged(nameof(GameModeVisibility));
        OnPropertyChanged(nameof(PollingVisibility));
        FirmwareText = state.Firmware?.ToString() ?? "--";
        _firmware?.RefreshCurrentVersion(FirmwareText);
        OnPropertyChanged(nameof(CanCheckFirmwareUpdate));
        _hasFirmware = state.Firmware is not null;
        SerialText = string.IsNullOrWhiteSpace(state.Serial) ? "--" : state.Serial;
        if (WindowsHidDiscovery.IsUsableSerial(state.Serial)) _firmwareSerial = state.Serial;
        _hasSerial = !string.IsNullOrWhiteSpace(state.Serial);
        if (state.BatteryPercent is byte battery)
        {
            SetBatteryPercent(battery);
        }

        if (state.Charging is bool charging)
        {
            ChargingText = AppStrings.Text(charging ? "BlackSharkCharging" : "BlackSharkNotCharging");
        }

        if (state.GameModeEnabled is bool gameMode)
        {
            // Background samples must not overwrite an unsaved toggle.
            if (GameModeEnabled == _appliedGameMode) GameModeEnabled = gameMode;
            _appliedGameMode = gameMode;
        }
        if (state.GameModeOptions is { } gameModeOptions &&
            GameModeDisableWindowsKey == _appliedGameModeDisableWindowsKey &&
            GameModeDisableAltTab == _appliedGameModeDisableAltTab &&
            GameModeDisableAltF4 == _appliedGameModeDisableAltF4)
        {
            ApplyObservedGameModeOptions(gameModeOptions);
        }

        if (state.PollingRate is int polling)
        {
            var index = Array.IndexOf(PollingRates, polling);
            if (index >= 0)
            {
                if (SelectedPollingIndex == _appliedPollingIndex) SelectedPollingIndex = index;
                _appliedPollingIndex = index;
                OnPropertyChanged(nameof(PollingRateText));
            }

        }
    }

    private static bool HasCoreState(RazerKeyboardState state) =>
        state.Firmware is not null || state.Serial is not null || state.BatteryPercent is not null ||
        state.GameModeEnabled is not null || state.PollingRate is not null;

    private void ApplyReadError(RazerKeyboardState state)
    {
        if (state.IsWirelessIdle || HasCoreState(state))
        {
            ErrorText = string.Empty;
            return;
        }
        ErrorText = state.Errors.Count > 0
            ? $"{AppStrings.Text("RazerHeadsetReadFailed")} {state.Errors[0]}"
            : AppStrings.Text("RazerHeadsetReadFailed");
    }

    private bool BeginOperation()
    {
        if (IsBusy || RazerPeripheralFirmwareMaintenance.IsMaintained(_connection.DisplayProductId,
            RazerPeripheralFirmwareMaintenance.GetInstanceId(_connection.DisplayProductId, DevicePath))) return false;
        ErrorText = string.Empty;
        OperationStatusText = string.Empty;
        IsBusy = true;
        return true;
    }

    private static bool IsExpectedException(Exception exception) =>
        exception is IOException or InvalidDataException or TimeoutException or
            InvalidOperationException or ArgumentOutOfRangeException or
            System.ComponentModel.Win32Exception or UnauthorizedAccessException;

    private bool SetField<T>(ref T field, T value, [CallerMemberName] string? propertyName = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        OnPropertyChanged(propertyName);
        if (propertyName == nameof(ErrorText)) OnPropertyChanged(nameof(HasError));
        if (propertyName == nameof(SelectedPollingIndex)) OnPropertyChanged(nameof(PollingRateText));
        return true;
    }

    private Task RunOnUiThreadAsync(Action action, CancellationToken cancellationToken = default) =>
        RunOnUiThreadAsync(() =>
        {
            action();
            return Task.CompletedTask;
        }, cancellationToken);

    private Task RunOnUiThreadAsync(Func<Task> action, CancellationToken cancellationToken = default)
    {
        if (cancellationToken.IsCancellationRequested)
            return Task.FromCanceled(cancellationToken);
        if (_dispatcher is null || _dispatcher.HasThreadAccess)
        {
            try { return action(); }
            catch (Exception exception) { return Task.FromException(exception); }
        }

        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var registration = cancellationToken.CanBeCanceled
            ? cancellationToken.Register(() => completion.TrySetCanceled(cancellationToken))
            : default;
        if (!_dispatcher.TryEnqueue(async () =>
            {
                if (completion.Task.IsCompleted) return;
                if (cancellationToken.IsCancellationRequested)
                {
                    completion.TrySetCanceled(cancellationToken);
                    return;
                }
                try
                {
                    await action();
                    completion.TrySetResult();
                }
                catch (Exception exception)
                {
                    completion.TrySetException(exception);
                }
            }))
        {
            registration.Dispose();
            completion.TrySetException(new InvalidOperationException(
                "The keyboard UI dispatcher is unavailable."));
            return completion.Task;
        }

        if (cancellationToken.CanBeCanceled)
        {
            _ = completion.Task.ContinueWith(
                _ => registration.Dispose(),
                CancellationToken.None,
                TaskContinuationOptions.ExecuteSynchronously,
                TaskScheduler.Default);
        }
        return completion.Task;
    }

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null)
    {
        var handler = PropertyChanged;
        if (handler is null) return;
        var args = new PropertyChangedEventArgs(propertyName);
        if (_dispatcher is null || _dispatcher.HasThreadAccess)
        {
            handler(this, args);
            return;
        }
        _ = _dispatcher.TryEnqueue(() => PropertyChanged?.Invoke(this, args));
    }
}

