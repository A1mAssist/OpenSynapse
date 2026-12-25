using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Runtime.CompilerServices;
using Microsoft.UI.Xaml;
using OpenSynapse.Core.Devices;
using OpenSynapse.Core.Macros;
using OpenSynapse.Core.Profiles;
using OpenSynapse.Core.Sensors;
using OpenSynapse.Windows.Devices;
using OpenSynapse.Windows.Lighting;
using OpenSynapse.Windows.Protocols;
using Windows.UI;

namespace OpenSynapse.App.ViewModels;

public sealed partial class RazerHidDeviceViewModel : INotifyPropertyChanged, IAsyncDisposable
{
    private static readonly Color DefaultPrimaryColor = Color.FromArgb(255, 0, 255, 102);
    private static readonly Color DefaultSecondaryColor = Color.FromArgb(255, 0, 153, 255);
    private static readonly Color DefaultTertiaryColor = Color.FromArgb(255, 255, 32, 64);
    private readonly RazerHidDeviceService _service;
    private readonly Action<string>? _log;
    private readonly HashSet<RazerHidBackendCapability> _unsupported = [];
    private readonly HashSet<(RazerHidLedZone Zone, RazerHidLightingEffect Effect)> _unsupportedLighting = [];
    private readonly HashSet<RazerHidLedZone> _unsupportedBrightnessWrites = [];
    private readonly HashSet<RazerHidLedZone> _unsupportedBrightnessReads = [];
    private readonly HashSet<RazerHidLedZone> _unsupportedLedStateWrites = [];
    private readonly HashSet<RazerHidLedZone> _unsupportedLedStateReads = [];
    private readonly HashSet<RazerHidLedZone> _unsupportedLedColorReads = [];
    private readonly HashSet<RazerHidLedZone> _unsupportedLedEffectReads = [];
    private RazerHidBasicState? _basicState;
    private string _errorText;
    private bool _requiresRescan;
    private bool _wirelessIdle;
    private bool _isBasicBusy;
    private bool _isPollingBusy;
    private bool _isDpiBusy;
    private bool _isIdleBusy;
    private bool _isLowBatteryBusy;
    private bool _isAutoSleepBusy;
    private bool _isChargeLimiterBusy;
    private bool _isBrightnessBusy;
    private bool _isLightingBusy;
    private bool _isLightingLoading;
    private bool _isScrollModeBusy;
    private bool _isScrollAccelerationBusy;
    private bool _isSmartReelBusy;
    private bool _isSmartReelThresholdBusy;
    private bool _isScrollFreeNotchedBusy;
    private bool _isScrollAccelerationLevelBusy;
    private bool _isOnboardProfileBusy;
    private bool _isScrollLoading;
    private bool _isKeyswitchBusy;
    private bool _isKeyswitchLoading;
    private bool _isFnBusy;
    private bool _isDpiStagesLoading;
    private bool _isDpiStagesBusy;
    private bool _isHyperPollingBusy;
    private bool _isLedStateBusy;
    private bool _isMatrixBusy;
    private int _selectedPollingRate;
    private int _dpiX = 800;
    private int _dpiY = 800;
    private int _idleTimeoutSeconds = 300;
    private int _lowBatteryThresholdPercent = 15;
    private bool _autoSleepEnabled = true;
    private int _chargeLimiterPercent = 80;
    private bool _chargeLimiterEnabled = true;
    private byte _brightness = 255;
    private RazerHidLedZone _selectedLightingZone;
    private RazerHidLightingEffect _selectedLightingEffect;
    private RazerMouseDockLightingMode _mouseDockLightingMode;
    private Color _primaryColor = DefaultPrimaryColor;
    private Color _secondaryColor = DefaultSecondaryColor;
    private Color _tertiaryColor = DefaultTertiaryColor;
    private byte _lightingSpeed = 2;
    private byte _lightingDirection = 1;
    private double _lightingWidth = 300;
    private byte _scrollMode;
    private bool _scrollAccelerationEnabled;
    private bool _smartReelEnabled;
    private byte _smartReelThreshold = 50;
    private int _scrollFreeNotchedModeIndex;
    private byte _scrollAccelerationLevel;
    private RazerHidKeyswitchOptimization _keyswitchOptimization;
    private byte _activeDpiStage = 1;
    private byte _hyperPollingIndicatorMode = 1;
    private bool _ledEnabled = true;
    private bool _ledStateKnown;
    private bool _brightnessKnown;
    private readonly Func<PowerSourceKind>? _powerStateProvider;
    private readonly Func<PowerSourceKind, RazerHidLedZone, LightingProfile?>? _lightingProfileResolver;
    private readonly Func<PowerSourceKind, RazerHidLedZone, LightingProfile, CancellationToken, Task<bool>>?
        _lightingProfileSaver;
    private readonly Func<bool>? _lightingEnabledResolver;
    private readonly Func<bool>? _chromaOverrideResolver;
    private readonly Func<bool, bool, CancellationToken, Task<bool>>? _lightingSettingsSaver;
    private readonly Func<Func<Task>, CancellationToken, Task> _lightingSettingsApplier;
    private readonly Func<IReadOnlyList<MacroDefinition>>? _localMacros;
    private readonly Func<ProfileDefinition>? _getActiveProfile;
    private readonly Func<IReadOnlyList<string>>? _getSoftwareProfileNames;
    private readonly Func<CancellationToken, Task<bool>>? _saveProfileAsync;
    private readonly Func<MachineSettings>? _getMachineSettings;
    private readonly Func<CancellationToken, Task<bool>>? _saveMachineSettingsAsync;
    private readonly Func<ushort, bool>? _driverModeResolver;
    private readonly Func<ushort, CancellationToken, Task<bool>>? _driverModeRestore;
    private readonly RazerMouseDockLightingController? _mouseDockLighting;
    private readonly RazerHidSoftwareLightingRuntime? _softwareLightingRuntime;
    private WasapiAudioMeterAdapter? _softwareAudioInput;
    private TimeSpan _softwareLightingElapsed;
    private ChromaFileAnimation? _chromaAnimation;
    private string? _chromaFileName;
    private TimeSpan _softwareLightingDelta = TimeSpan.FromMilliseconds(1000d / 60d);
    private double _softwareAudioLevel;
    private int _lightingPowerProfileIndex;
    private bool _lightingEnabled;
    private bool _chromaOverrideEnabled;
    private bool _chromaIntegrationEnabled;
    private bool _isLightingSettingsBusy;
    private bool _operationSucceeded;
    private string? _operationStatusOverride;
    private int _disposed;

    internal RazerHidDeviceViewModel(
        RazerHidDeviceService service,
        RazerHidDeviceConnection connection,
        Func<PowerSourceKind>? powerStateProvider = null,
        Func<PowerSourceKind, RazerHidLedZone, LightingProfile?>? lightingProfileResolver = null,
        Func<PowerSourceKind, RazerHidLedZone, LightingProfile, CancellationToken, Task<bool>>? lightingProfileSaver = null,
        Func<bool>? lightingEnabledResolver = null,
        Func<bool>? chromaOverrideResolver = null,
        Func<bool, bool, CancellationToken, Task<bool>>? lightingSettingsSaver = null,
        bool chromaIntegrationEnabled = true,
        Func<IReadOnlyList<MacroDefinition>>? localMacros = null,
        Func<ProfileDefinition>? getActiveProfile = null,
        Func<CancellationToken, Task<bool>>? saveProfileAsync = null,
        Func<MachineSettings>? getMachineSettings = null,
        Func<CancellationToken, Task<bool>>? saveMachineSettingsAsync = null,
        Func<ProfileDocument>? getProfileDocument = null,
        Action<string>? log = null,
        Func<Func<Task>, CancellationToken, Task>? lightingSettingsApplier = null,
        DeviceOperationGate? profileOperationGate = null,
        Func<RazerHidMappingViewModel?>? mappingFactory = null,
        Func<ushort, bool>? driverModeResolver = null,
        Func<ushort, CancellationToken, Task<bool>>? driverModeRestore = null,
        RazerMouseDockLightingController? mouseDockLighting = null,
        Func<IReadOnlyList<string>>? getSoftwareProfileNames = null)
    {
        _service = service ?? throw new ArgumentNullException(nameof(service));
        Connection = connection ?? throw new ArgumentNullException(nameof(connection));
        Soundbar = service.CreateLeviathanV2XAudio(connection) is { } audio
            ? new(audio, getProfileDocument, saveProfileAsync, connection.ToDescriptor(), powerStateProvider,
                getMachineSettings, saveMachineSettingsAsync, profileOperationGate) : null;
        Speaker = connection.IsReady && connection.Definition.ProductId is 0x0517 or 0x0518
            ? new RazerSpeakerAccessoryViewModel(connection, getProfileDocument, saveProfileAsync)
            : null;
        if (connection.Definition.MatrixDimensions is not null &&
            connection.Capabilities.Contains(RazerHidBackendCapability.MatrixFrameWrite))
        {
            _softwareLightingRuntime = new RazerHidSoftwareLightingRuntime(
                service,
                () => [Connection],
                _ => LightingEnabled,
                _ => ChromaOverrideEnabled,
                connection.InstanceId, diagnostic: log);
        }
        _powerStateProvider = powerStateProvider;
        _lightingProfileResolver = lightingProfileResolver;
        _lightingProfileSaver = lightingProfileSaver;
        _lightingEnabledResolver = lightingEnabledResolver;
        _chromaOverrideResolver = chromaOverrideResolver;
        _lightingSettingsSaver = lightingSettingsSaver;
        _lightingSettingsApplier = lightingSettingsApplier ?? (static (apply, _) => apply());
        _localMacros = localMacros;
        _getActiveProfile = getActiveProfile;
        _getSoftwareProfileNames = getSoftwareProfileNames;
        SelectedBatteryCurveIndex = ReadProfile(settings => settings.Viper.BatteryChemistry) is { } chemistry ? chemistry : -1;
        _getAutoApplyProfileDocument = getProfileDocument;
        _saveProfileAsync = saveProfileAsync;
        _profileOperationGate = profileOperationGate;
        _getMachineSettings = getMachineSettings;
        _saveMachineSettingsAsync = saveMachineSettingsAsync;
        _chromaFrameRateLimit = _savedChromaFrameRateLimit =
            getMachineSettings?.Invoke().RazerHidChromaFrameRateLimits.GetValueOrDefault(connection.InstanceId, 25) ?? 25;
        _log = log;
        _mappingFactory = mappingFactory;
        _driverModeResolver = driverModeResolver;
        _driverModeRestore = driverModeRestore;
        _mouseDockLighting = mouseDockLighting;
        _lightingEnabled = lightingEnabledResolver?.Invoke() ?? true;
        _chromaOverrideEnabled = chromaOverrideResolver?.Invoke() ?? true;
        _chromaIntegrationEnabled = chromaIntegrationEnabled;
        _errorText = RazerHidConnectionText.Error(connection);
        _selectedLightingZone = LightingZones.Contains(connection.Definition.DefaultLedZone)
            ? connection.Definition.DefaultLedZone : LightingZones.FirstOrDefault();
        _selectedLightingEffect = DefaultLightingEffect;
        _selectedPollingRate = PollingOptions.FirstOrDefault();
        RefreshPollingOptions();
        InitializeMatrixEditor();
        RebuildScrollWheelModeChoices();
        LoadLightingPower();
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        _firmware?.Dispose();
        DisposeMatrixEditor(); CancelRotationCalibration(); CancelDpiMatcherRuntimeOnly();
        // A dynamic-keystroke session holds host key injections and an open analog
        // input stream. Removing or replacing the device row must release both before
        // anything else, otherwise a held output survives the device disappearing.
        await StopAnalogDynamicKeystrokeAsync().ConfigureAwait(false);
        if (_calibration is not null) await _calibration.DisposeAsync().ConfigureAwait(false);
        try
        {
            await StopSoftwareLightingAsync(CancellationToken.None).ConfigureAwait(false);
        }
        finally
        {
            if (Speaker is not null) await Speaker.DisposeAsync().ConfigureAwait(false);
            if (_softwareLightingRuntime is not null)
            {
                await _softwareLightingRuntime.DisposeAsync().ConfigureAwait(false);
            }
        }
    }

    public RazerHidDeviceConnection Connection { get; }
    public LeviathanV2XAudioViewModel? Soundbar { get; }
    public RazerSpeakerAccessoryViewModel? Speaker { get; }
    public Visibility SpeakerVisibility => Speaker is null ? Visibility.Collapsed : Visibility.Visible;
    public Visibility SoundbarVisibility => Soundbar is null ? Visibility.Collapsed : Visibility.Visible;
    public string InstanceId => Connection.InstanceId;
    internal bool HasRunningSoftwareLighting => _softwareLightingRuntime?.IsRunning == true;
    public string Name => DeviceDisplayNames.ProductName(Connection.DisplayName, Connection.Definition.Category);
    public string CategoryText => Connection.Definition.Category switch
    {
        DeviceCategory.Mouse => AppStrings.Text("Text_4B32CEE8"),
        DeviceCategory.Laptop => AppStrings.Text("Text_66E7127F"),
        DeviceCategory.Keyboard => AppStrings.Text("Text_7D4E2D8B"),
        DeviceCategory.MouseMat => AppStrings.Text("Text_A3A74479"),
        DeviceCategory.Monitor => AppStrings.Text("Text_2E486BCB"),
        DeviceCategory.Accessory => AppStrings.Text("Text_71E692AA"),
        _ => AppStrings.Text("Text_CAF15352"),
    };
    public string Identity => $"VID_1532 / PID_{Connection.Definition.ProductId:X4}";
    public string StatusText => RequiresRescan
        ? AppStrings.Text("Text_C0E6F3C9")
        : Connection.EndpointState switch
        {
            RazerHidEndpointState.Resolved when ProtocolTotalCount > 0 =>
                AppStrings.FormatText(
                    ProtocolAvailableCount == ProtocolTotalCount
                        ? Connection.UsesHostKeyboard ? "KeyboardHardwareQueryCount" : "ProtocolAvailableCount"
                        : "ProtocolPartiallyAvailableCount",
                    ProtocolAvailableCount,
                    ProtocolTotalCount),
            RazerHidEndpointState.Resolved => AppStrings.Text("Text_C097B416"),
            RazerHidEndpointState.RecognizedButUnresolved => AppStrings.Text("Text_242E08F4"),
            RazerHidEndpointState.PairedButDisconnected => AppStrings.Text("RazerChromaWirelessDisconnected"),
            RazerHidEndpointState.RestartRequired => AppStrings.Text("RazerDriverRestartSummary"),
            _ => AppStrings.Text("Text_D3632B96"),
        };
    public int ProtocolTotalCount => Connection.EffectiveCapabilities.Count;
    public IReadOnlyList<DeviceProtocolDetailViewModel> ProtocolDetails =>
        BuildProtocolDetails(Connection, _unsupported, MappingProtocolErrors);

    public string ErrorText { get => _errorText; private set => SetField(ref _errorText, value); }
    public bool HasError => !string.IsNullOrWhiteSpace(ErrorText);
    public string OperationStatusText => _operationSucceeded
        ? _operationStatusOverride ?? AppStrings.Text("RazerHidOperationApplied")
        : string.Empty;
    public Visibility OperationStatusVisibility => VisibleWhen(!string.IsNullOrEmpty(OperationStatusText));
    public bool IsReady => Connection.IsReady && !IsFirmwareMaintained;
    public bool RequiresRescan { get => _requiresRescan; private set => SetField(ref _requiresRescan, value); }
    public bool CanWrite => IsReady && !RequiresRescan && _calibration?.IsSessionActive != true;

    private bool SupportsSoftwareLighting =>
        Connection.Definition.Category == DeviceCategory.Keyboard &&
        SelectedLightingZone == Connection.Definition.DefaultLedZone &&
        Connection.Definition.MatrixDimensions is not null &&
        Has(RazerHidBackendCapability.MatrixFrameWrite) &&
        _chromaIntegrationEnabled &&
        ChromaOverrideEnabled;
    private bool HasBatteryData => HasAny(
        RazerHidBackendCapability.BatteryRead, RazerHidBackendCapability.ChargingRead);
    private bool IsMouseDock => _mouseDockLighting is not null && RazerMouseDockLightingController.IsDock(Connection);
    private bool IsMouseDockAutomated => IsMouseDock && _mouseDockLightingMode != RazerMouseDockLightingMode.Independent;
    public Visibility MouseDockModeVisibility => VisibleWhen(IsMouseDock);
    public IReadOnlyList<string> MouseDockModeOptions => AppStrings.Texts(
        "RazerHidDockModeIndependent",
        "RazerHidDockModeBattery",
        "RazerHidDockModeFollowMouse");
    public int MouseDockModeIndex
    {
        get => (int)_mouseDockLightingMode;
        set
        {
            if (!IsMouseDock || value is < 0 or > 2 || (int)_mouseDockLightingMode == value) return;
            _mouseDockLightingMode = (RazerMouseDockLightingMode)value;
            OnPropertyChanged(nameof(MouseDockModeIndex));
            OnPropertyChanged(nameof(MouseDockLightingHelp));
            OnLightingSelectionChanged();
        }
    }
    public string MouseDockLightingHelp => _mouseDockLightingMode switch
    {
        RazerMouseDockLightingMode.Battery => AppStrings.Text("RazerHidDockModeBatteryHelp"),
        RazerMouseDockLightingMode.FollowMouse => AppStrings.Text("RazerHidDockModeFollowMouseHelp"),
        _ => string.Empty,
    };
    public Visibility MouseDockLightingHelpVisibility => VisibleWhen(IsMouseDockAutomated);
    private bool HasPollingSection => PollingVisibility == Visibility.Visible;
    public bool HasBasicSection => HasAny(
        RazerHidBackendCapability.FirmwareRead,
        RazerHidBackendCapability.DeviceModeRead) ||
        !string.IsNullOrWhiteSpace(_basicState?.Serial) ||
        HasBatteryData && !HasPollingSection;
    public Visibility BasicVisibility => VisibleWhen(HasBasicSection);
    public Visibility FirmwareVisibility => VisibleWhen(Has(RazerHidBackendCapability.FirmwareRead));
    public Visibility SerialVisibility => VisibleWhen(!string.IsNullOrWhiteSpace(_basicState?.Serial));
    public Visibility SoftwareModeVisibility => VisibleWhen(Has(RazerHidBackendCapability.DeviceModeRead));
    public Visibility BatteryVisibility => VisibleWhen(HasBatteryData);
    // Battery is shown once: in the polling card when it exists, otherwise in the basic info card.
    public Visibility BatteryBasicVisibility => VisibleWhen(HasBatteryData && !HasPollingSection);
    public Visibility BatteryPollingVisibility => VisibleWhen(HasBatteryData && HasPollingSection);
    public Visibility BatteryPercentVisibility => VisibleWhen(Has(RazerHidBackendCapability.BatteryRead));
    public Visibility ChargingVisibility => VisibleWhen(
        Has(RazerHidBackendCapability.ChargingRead) &&
        !RazerDeviceTraits.UsesReplaceableBattery(Connection.Definition.ProductId));
    public bool IsBasicBusy { get => _isBasicBusy; private set => SetField(ref _isBasicBusy, value); }
    public IReadOnlyDictionary<string, string> BasicErrors =>
        _basicState?.Errors ?? new Dictionary<string, string>();
    public string FirmwareText => _basicState?.Firmware?.ToString() ?? "--";
    public string SerialText => _basicState?.Serial ?? string.Empty;
    public string SoftwareModeText => _basicState?.SoftwareMode switch
    {
        true => AppStrings.Text("Text_4366F0BC"),
        false => AppStrings.Text("Text_B252C327"),
        null => "--",
    };
    public string BatteryText => _basicState?.BatteryPercent is { } value ? $"{value}%" : "--";
    public string ChargingText => _basicState?.IsCharging switch
    {
        true => AppStrings.Text("Text_8FF04F66"),
        false => AppStrings.Text("Text_EC17E7E7"),
        null => "--",
    };

    public Visibility PollingVisibility => VisibleWhen(Has(RazerHidBackendCapability.PollingRateRead) ||
        Has(RazerHidBackendCapability.PollingRateWrite) && PollingOptions.Count > 0);
    public Visibility PollingReadVisibility => VisibleWhen(Has(RazerHidBackendCapability.PollingRateRead));
    public Visibility PollingWriteVisibility => VisibleWhen(Has(RazerHidBackendCapability.PollingRateWrite) &&
        PollingOptions.Count > 0);
    public IReadOnlyList<int> PollingOptions => Connection.EffectivePollingRates;
    private int[] _displayedPollingRates = [];
    private string[] _pollingOptionTexts = [];
    public IReadOnlyList<string> PollingOptionTexts => _pollingOptionTexts;
    public int SelectedPollingRateIndex
    {
        get => IndexOf(PollingOptions, SelectedPollingRate);
        set
        {
            if (value >= 0 && value < PollingOptions.Count) SelectedPollingRate = PollingOptions[value];
        }
    }
    public int SelectedPollingRate
    {
        get => _selectedPollingRate;
        set
        {
            RefreshPollingOptions();
            if (SetField(ref _selectedPollingRate, value))
            {
                OnPropertyChanged(nameof(SelectedPollingRateIndex));
                OnPropertyChanged(nameof(CanEditPolling));
            }
        }
    }
    public string PollingRateText => _basicState?.PollingRate is { } value ? $"{value} Hz" : "--";
    public bool IsPollingBusy
    {
        get => _isPollingBusy;
        private set
        {
            var changed = _isPollingBusy != value;
            SetBusy(
                ref _isPollingBusy,
                value,
                nameof(CanEditPolling),
                nameof(CanWritePolling));
            if (changed)
            {
                OnPropertyChanged(nameof(CanEditFullscreenPolling));
                OnPropertyChanged(nameof(CanEditInGamePolling));
                OnPropertyChanged(nameof(CanEditInGamePollingRates));
            }
        }
    }
    public bool CanWritePolling => CanUse(RazerHidBackendCapability.PollingRateWrite) &&
        PollingOptions.Count > 0 && !IsPollingBusy;
    public bool CanEditPolling => CanUse(RazerHidBackendCapability.PollingRateWrite) &&
        PollingOptions.Contains(SelectedPollingRate);

    // Communication failures disable supported DPI controls instead of removing them.
    public Visibility DpiVisibility => VisibleWhen(
        Connection.Capabilities.Contains(RazerHidBackendCapability.DpiRead) ||
        Connection.Capabilities.Contains(RazerHidBackendCapability.DpiWrite) ||
        Connection.Capabilities.Contains(RazerHidBackendCapability.DpiStagesRead));
    public Visibility DpiReadVisibility => VisibleWhen(Connection.Capabilities.Contains(RazerHidBackendCapability.DpiRead));
    public Visibility DpiWriteVisibility => VisibleWhen(Connection.Capabilities.Contains(RazerHidBackendCapability.DpiWrite));
    public int DpiX
    {
        get => _dpiX;
        set
        {
            if (SetField(ref _dpiX, value))
            {
                OnPropertyChanged(nameof(CanEditDpi));
                NotifyDpiStageModeChanged();
            }
        }
    }
    public int DpiY
    {
        get => _dpiY;
        set
        {
            if (SetField(ref _dpiY, value))
            {
                OnPropertyChanged(nameof(CanEditDpi));
                NotifyDpiStageModeChanged();
            }
        }
    }
    public int DpiStep => Connection.Definition.DpiStep;
    public int MaximumDpi => Connection.Definition.MaximumDpi ?? ushort.MaxValue;
    public string DpiText => _basicState?.DpiX is { } x && _basicState.DpiY is { } y ? $"{x} x {y} DPI" : "--";
    public bool IsDpiBusy
    {
        get => _isDpiBusy;
        private set
        {
            SetBusy(ref _isDpiBusy, value, nameof(CanEditDpi), nameof(CanWriteDpi));
            NotifyDpiStageModeChanged();
        }
    }
    public bool CanWriteDpi => CanUse(RazerHidBackendCapability.DpiWrite) && !IsDpiBusy;
    public bool CanEditDpi => CanUse(RazerHidBackendCapability.DpiWrite) &&
        DpiX is >= 100 && DpiY is >= 100 && DpiX <= MaximumDpi && DpiY <= MaximumDpi;

    public Visibility DpiStagesVisibility => VisibleWhen(Connection.Capabilities.Contains(RazerHidBackendCapability.DpiStagesRead));
    public Visibility DpiStagesWriteVisibility => VisibleWhen(Connection.Capabilities.Contains(RazerHidBackendCapability.DpiStagesRead) &&
        Connection.Capabilities.Contains(RazerHidBackendCapability.DpiStagesWrite));
    public ObservableCollection<RazerHidDpiStageRowViewModel> DpiStages { get; } = new();
    public byte ActiveDpiStage
    {
        get => _activeDpiStage;
        set
        {
            if (!SetField(ref _activeDpiStage, value)) return;
            OnPropertyChanged(nameof(CanEditDpiStages));
            foreach (var row in DpiStages) row.SetActive(row.Number == value);
        }
    }
    public bool IsDpiStagesLoading
    {
        get => _isDpiStagesLoading;
        private set
        {
            if (SetField(ref _isDpiStagesLoading, value))
            {
                OnPropertyChanged(nameof(DpiStagesLoadingVisibility));
                NotifyDpiStageModeChanged();
            }
        }
    }
    public Visibility DpiStagesLoadingVisibility => IsDpiStagesLoading ? Visibility.Visible : Visibility.Collapsed;
    public bool IsDpiStagesBusy
    {
        get => _isDpiStagesBusy;
        private set
        {
            if (!SetField(ref _isDpiStagesBusy, value)) return;
            OnPropertyChanged(nameof(CanEditDpiStages));
            OnPropertyChanged(nameof(CanWriteDpiStages));
            NotifyDpiStageModeChanged();
            foreach (var row in DpiStages) row.SetEditable(CanWriteDpiStages);
        }
    }
    public bool CanWriteDpiStages => CanUse(RazerHidBackendCapability.DpiStagesRead) &&
        CanUse(RazerHidBackendCapability.DpiStagesWrite) && !IsDpiStagesBusy;
    public bool CanEditDpiStages => CanUse(RazerHidBackendCapability.DpiStagesRead) &&
        CanUse(RazerHidBackendCapability.DpiStagesWrite) &&
        DpiStages.Count is >= 1 and <= 5 &&
        ActiveDpiStage >= 1 && ActiveDpiStage <= DpiStages.Count &&
        DpiStages.All(stage => stage.X is >= 100 && stage.Y is >= 100 && stage.X <= MaximumDpi && stage.Y <= MaximumDpi);

    public Visibility PowerVisibility => VisibleWhen(HasAny(
        RazerHidBackendCapability.IdleTimeoutRead,
        RazerHidBackendCapability.IdleTimeoutWrite,
        RazerHidBackendCapability.LowBatteryThresholdRead,
        RazerHidBackendCapability.LowBatteryThresholdWrite,
        RazerHidBackendCapability.AutoSleepRead,
        RazerHidBackendCapability.AutoSleepWrite,
        RazerHidBackendCapability.BatteryChargeLimiterRead,
        RazerHidBackendCapability.BatteryChargeLimiterWrite,
        RazerHidBackendCapability.TimeToDimRead,
        RazerHidBackendCapability.TimeToDimWrite,
        RazerHidBackendCapability.IndicatorLedConfigurationRead,
        RazerHidBackendCapability.IndicatorLedConfigurationWrite,
        RazerHidBackendCapability.IndicatorLedConfigurationV2Read,
        RazerHidBackendCapability.IndicatorLedConfigurationV2Write,
        RazerHidBackendCapability.BatteryDischargeCurveRead,
        RazerHidBackendCapability.BatteryDischargeCurveWrite));
    public Visibility PowerIdleVisibility => VisibleWhen(IdleVisibility == Visibility.Visible || LowBatteryVisibility == Visibility.Visible);
    public Visibility PowerSleepVisibility => VisibleWhen(AutoSleepVisibility == Visibility.Visible || ChargeLimiterVisibility == Visibility.Visible);
    public Visibility PowerIndicatorsVisibility => VisibleWhen(TimeToDimVisibility == Visibility.Visible ||
        IndicatorLedVisibility == Visibility.Visible || IndicatorLedV2Visibility == Visibility.Visible);
    public Visibility IdleVisibility => VisibleWhen(HasAny(
        RazerHidBackendCapability.IdleTimeoutRead,
        RazerHidBackendCapability.IdleTimeoutWrite));
    public Visibility IdleWriteVisibility => VisibleWhen(Has(RazerHidBackendCapability.IdleTimeoutWrite));
    public int IdleTimeoutSeconds
    {
        get => _idleTimeoutSeconds;
        set
        {
            if (SetField(ref _idleTimeoutSeconds, value)) OnPropertyChanged(nameof(CanEditIdle));
        }
    }
    public string IdleTimeoutText => _basicState?.IdleTimeoutSeconds is { } value ? $"{value} s" : "--";
    public bool IsIdleBusy { get => _isIdleBusy; private set => SetBusy(ref _isIdleBusy, value, nameof(CanEditIdle), nameof(CanWriteIdle)); }
    public bool CanWriteIdle => CanUse(RazerHidBackendCapability.IdleTimeoutWrite) && !IsIdleBusy;
    public bool CanEditIdle => CanUse(RazerHidBackendCapability.IdleTimeoutWrite) &&
        IdleTimeoutSeconds is >= 60 and <= 900;
    public Visibility LowBatteryVisibility => VisibleWhen(HasAny(
        RazerHidBackendCapability.LowBatteryThresholdRead,
        RazerHidBackendCapability.LowBatteryThresholdWrite));
    public Visibility LowBatteryWriteVisibility => VisibleWhen(Has(RazerHidBackendCapability.LowBatteryThresholdWrite));
    public int LowBatteryThresholdPercent
    {
        get => _lowBatteryThresholdPercent;
        set
        {
            if (SetField(ref _lowBatteryThresholdPercent, value)) OnPropertyChanged(nameof(CanEditLowBattery));
        }
    }
    public string LowBatteryThresholdText => _basicState?.LowBatteryThresholdPercent is { } value ? $"{value}%" : "--";
    public bool IsLowBatteryBusy { get => _isLowBatteryBusy; private set => SetBusy(ref _isLowBatteryBusy, value, nameof(CanEditLowBattery), nameof(CanWriteLowBattery)); }
    public bool CanWriteLowBattery => CanUse(RazerHidBackendCapability.LowBatteryThresholdWrite) && !IsLowBatteryBusy;
    public bool CanEditLowBattery => CanUse(RazerHidBackendCapability.LowBatteryThresholdWrite) &&
        LowBatteryThresholdPercent is >= 5 and <= 100 && LowBatteryThresholdPercent % 5 == 0;
    public Visibility AutoSleepVisibility => VisibleWhen(HasAny(
        RazerHidBackendCapability.AutoSleepRead,
        RazerHidBackendCapability.AutoSleepWrite));
    public Visibility AutoSleepWriteVisibility => VisibleWhen(Has(RazerHidBackendCapability.AutoSleepWrite));
    public bool AutoSleepEnabled
    {
        get => _autoSleepEnabled;
        set => SetField(ref _autoSleepEnabled, value);
    }
    public string AutoSleepText => _basicState?.AutoSleepEnabled is { } value
        ? value ? AppStrings.Text("Text_RazerHidAutoSleepOn") : AppStrings.Text("Text_RazerHidAutoSleepOff")
        : "--";
    public bool IsAutoSleepBusy { get => _isAutoSleepBusy; private set => SetBusy(ref _isAutoSleepBusy, value, nameof(CanWriteAutoSleep)); }
    public bool CanWriteAutoSleep => CanUse(RazerHidBackendCapability.AutoSleepWrite);
    public Visibility ChargeLimiterVisibility => VisibleWhen(HasAny(
        RazerHidBackendCapability.BatteryChargeLimiterRead,
        RazerHidBackendCapability.BatteryChargeLimiterWrite));
    public Visibility ChargeLimiterWriteVisibility => VisibleWhen(Has(RazerHidBackendCapability.BatteryChargeLimiterWrite));
    public bool ChargeLimiterEnabled
    {
        get => _chargeLimiterEnabled;
        set => SetField(ref _chargeLimiterEnabled, value);
    }
    public int ChargeLimiterPercent
    {
        get => _chargeLimiterPercent;
        set
        {
            if (SetField(ref _chargeLimiterPercent, value)) OnPropertyChanged(nameof(CanEditChargeLimiter));
        }
    }
    public string ChargeLimiterText => _basicState?.BatteryChargeLimiterPercent is { } value ? $"{value}%" : "--";
    public bool IsChargeLimiterBusy { get => _isChargeLimiterBusy; private set => SetBusy(ref _isChargeLimiterBusy, value, nameof(CanEditChargeLimiter), nameof(CanWriteChargeLimiter)); }
    public bool CanWriteChargeLimiter => CanUse(RazerHidBackendCapability.BatteryChargeLimiterWrite) && !IsChargeLimiterBusy;
    public bool CanEditChargeLimiter => CanUse(RazerHidBackendCapability.BatteryChargeLimiterWrite) &&
        ChargeLimiterPercent is >= 50 and <= 95 && ChargeLimiterPercent % 5 == 0;

    public Visibility LightingVisibility => VisibleWhen(LightingZones.Count > 0 || HasAny(
        RazerHidBackendCapability.GpuCardDetectionRead,
        RazerHidBackendCapability.GpuCardDetectionWrite,
        RazerHidBackendCapability.ForceChromaCtrlRead,
        RazerHidBackendCapability.ForceChromaCtrlWrite,
        RazerHidBackendCapability.ChromaTapRead,
        RazerHidBackendCapability.ChromaTapWrite));
    public Visibility LightingControlsVisibility => VisibleWhen(
        LightingZones.Count > 0 &&
        (Has(RazerHidBackendCapability.LightingEffectWrite) ||
         Has(RazerHidBackendCapability.MatrixFrameWrite)));
    public Visibility ChromaOverrideVisibility => VisibleWhen(
        LightingZones.Count > 0 &&
        (Connection.Definition.MatrixDimensions is not null &&
         Has(RazerHidBackendCapability.MatrixFrameWrite) ||
         Has(RazerHidBackendCapability.LightingEffectWrite) &&
         StudioHidOutputRouter.FindStaticZone(Connection) is not null));
    internal void SetChromaIntegrationEnabled(bool enabled)
    {
        if (_chromaIntegrationEnabled == enabled) return;
        _chromaIntegrationEnabled = enabled;
        OnPropertyChanged(nameof(ChromaOverrideVisibility));
        OnLightingSelectionChanged();
    }
    public bool LightingEnabled
    {
        get => _lightingEnabled;
        set
        {
            if (SetField(ref _lightingEnabled, value))
            {
                OnPropertyChanged(nameof(CanEditLightingSettings));
                OnPropertyChanged(nameof(CanApplyLighting));
                OnPropertyChanged(nameof(CanApplyMatrix));
                OnPropertyChanged(nameof(CanRetryChromaOutput));
            }
        }
    }
    public bool ChromaOverrideEnabled
    {
        get => _chromaOverrideEnabled;
        set
        {
            if (SetField(ref _chromaOverrideEnabled, value))
            {
                OnPropertyChanged(nameof(CanRetryChromaOutput));
                OnLightingSelectionChanged();
            }
        }
    }
    public bool IsLightingSettingsBusy
    {
        get => _isLightingSettingsBusy;
        private set
        {
            if (SetField(ref _isLightingSettingsBusy, value))
                OnPropertyChanged(nameof(CanEditLightingSettings));
        }
    }
    public bool CanEditLightingSettings => _lightingSettingsSaver is not null &&
        IsReady && !RequiresRescan && !IsLightingSettingsBusy;
    public IReadOnlyList<string> LightingPowerProfileOptions =>
        [
            AppStrings.Text("BladeLightingPowerCurrent"),
            AppStrings.Text("BladeLightingPowerPluggedIn"),
            AppStrings.Text("BladeLightingPowerLowAdapter"),
            AppStrings.Text("BladeLightingPowerBattery"),
        ];
    public int LightingPowerProfileIndex
    {
        get => _lightingPowerProfileIndex;
        set
        {
            var next = Math.Clamp(value, 0, 3);
            if (SetField(ref _lightingPowerProfileIndex, next))
            {
                ApplyConfiguredLightingToEditor();
            }
        }
    }
    public IReadOnlyList<RazerHidLedZone> LightingZones => Connection.LightingZones.Keys
        .Where(IsVisibleLightingZone).Order().ToArray();
    public IReadOnlyList<string> LightingZoneOptions => LightingZones.Select(FormatZone).ToArray();
    public Visibility LightingZoneSelectorVisibility => VisibleWhen(LightingZones.Count > 1);
    public int SelectedLightingZoneIndex
    {
        get => IndexOf(LightingZones, SelectedLightingZone);
        set
        {
            if (value >= 0 && value < LightingZones.Count) SelectedLightingZone = LightingZones[value];
        }
    }
    public RazerHidLedZone SelectedLightingZone
    {
        get => _selectedLightingZone;
        set
        {
            if (!LightingZones.Contains(value) || !SetField(ref _selectedLightingZone, value))
            {
                return;
            }
            _brightnessKnown = false;
            _ledStateKnown = false;
            SelectedLightingEffect = DefaultLightingEffect;
            OnLightingSelectionChanged();
            ApplyConfiguredLightingToEditor();
            _ = ApplyConfiguredLightingAsync();
        }
    }
    /// <summary>
    /// A device that cannot report its current effect would otherwise open on Off,
    /// so changing a colour would write Off and the card would look dead.
    /// </summary>
    private RazerHidLightingEffect DefaultLightingEffect =>
        LightingEffects.FirstOrDefault(effect => effect != RazerHidLightingEffect.Off);
    public IReadOnlyList<RazerHidLightingEffect> LightingEffects =>
        (Has(RazerHidBackendCapability.LightingEffectWrite)
            ? SelectedZoneCapabilities?.LightingEffects
                .Where(effect => effect != RazerHidLightingEffect.Custom &&
                    !_unsupportedLighting.Contains((SelectedLightingZone, effect)))
                .Order()
                .ToArray() ?? []
            : [])
        .Concat(SupportsSoftwareLighting ? SoftwareLightingEffects : [])
        .ToArray();
    public Visibility LightingEffectVisibility => VisibleWhen(LightingEffects.Count > 0 && !IsMouseDockAutomated);
    public Visibility LightingPowerProfileVisibility => VisibleWhen(LightingZones.Any(zone =>
        Connection.LightingZones.TryGetValue(zone, out var capabilities) &&
        ((Has(RazerHidBackendCapability.LightingEffectWrite) || SupportsSoftwareLighting) &&
         capabilities.LightingEffects.Any(effect => effect != RazerHidLightingEffect.Custom &&
            !_unsupportedLighting.Contains((zone, effect))) ||
         !UsesSoftwareBrightness && capabilities.CanWriteBrightness && !_unsupportedBrightnessWrites.Contains(zone) ||
         capabilities.CanWriteState && !_unsupportedLedStateWrites.Contains(zone))));
    private IReadOnlyList<RazerHidLightingEffect> LightingEffectChoices => LightingEffects
        .Where(effect => NativeCounterpart(effect) is not { } native || !LightingEffects.Contains(native))
        .ToArray();
    public IReadOnlyList<string> LightingEffectOptions => LightingEffectChoices
        .Select(FormatEffect)
        .ToArray();
    public int SelectedLightingEffectIndex
    {
        get => IndexOf(LightingEffectChoices, NativeCounterpart(SelectedLightingEffect) is { } native &&
            LightingEffects.Contains(native) ? native : SelectedLightingEffect);
        set
        {
            if (value >= 0 && value < LightingEffectChoices.Count && value != SelectedLightingEffectIndex)
                SelectedLightingEffect = LightingEffectChoices[value];
        }
    }
    public IReadOnlyList<string> LightingRenderModeOptions => AppStrings.Texts(
        "LightingRenderFirmware", "LightingRenderSoftware");
    public Visibility LightingRenderModeVisibility => VisibleWhen(
        LightingEffects.Contains(NativeCounterpart(SelectedLightingEffect) ?? SelectedLightingEffect) &&
        SoftwareCounterpart(NativeCounterpart(SelectedLightingEffect) ?? SelectedLightingEffect) is { } software &&
        LightingEffects.Contains(software));
    public int LightingRenderModeIndex
    {
        get => IsSoftwareLightingEffect(SelectedLightingEffect) ? 1 : 0;
        set
        {
            if (LightingRenderModeVisibility != Visibility.Visible || value is not (0 or 1)) return;
            var native = NativeCounterpart(SelectedLightingEffect) ?? SelectedLightingEffect;
            SelectedLightingEffect = value == 0 ? native : SoftwareCounterpart(native)!.Value;
        }
    }
    public RazerHidLightingEffect SelectedLightingEffect
    {
        get => _selectedLightingEffect;
        set
        {
            if (LightingEffects.Contains(value) && SetField(ref _selectedLightingEffect, value))
            {
                LightingSpeed = Math.Min(LightingSpeed, MaximumLightingSpeed);
                OnPropertyChanged(nameof(SelectedLightingEffectIndex));
                OnPropertyChanged(nameof(LightingRenderModeVisibility));
                OnPropertyChanged(nameof(LightingRenderModeIndex));
                OnPropertyChanged(nameof(PrimaryColorVisibility));
                OnPropertyChanged(nameof(LightingPresetVisibility));
                OnPropertyChanged(nameof(SecondaryColorVisibility));
                OnPropertyChanged(nameof(TertiaryColorVisibility));
                OnPropertyChanged(nameof(LightingSpeedVisibility));
                OnPropertyChanged(nameof(LightingWidthVisibility));
                OnPropertyChanged(nameof(MaximumLightingSpeed));
                OnPropertyChanged(nameof(LightingSpeedOptions));
                OnPropertyChanged(nameof(LightingDirectionVisibility));
                OnPropertyChanged(nameof(CanApplyLighting));
                OnPropertyChanged(nameof(CanSaveLighting));
                NotifyBrightnessPolicyChanged();
            }
        }
    }
    public Color PrimaryColor { get => _primaryColor; set => SetField(ref _primaryColor, value); }
    public Color SecondaryColor { get => _secondaryColor; set => SetField(ref _secondaryColor, value); }
    public Color TertiaryColor { get => _tertiaryColor; set => SetField(ref _tertiaryColor, value); }
    public byte LightingSpeed
    {
        get => _lightingSpeed;
        set
        {
            if (SetField(ref _lightingSpeed, Math.Clamp(value, (byte)1, MaximumLightingSpeed)))
                OnPropertyChanged(nameof(LightingSpeedIndex));
        }
    }
    public IReadOnlyList<string> LightingSpeedOptions => MaximumLightingSpeed == 4
        ? AppStrings.Texts("BladeReactiveSpeedLevel1", "BladeReactiveSpeedLevel2", "BladeReactiveSpeedLevel3", "BladeReactiveSpeedLevel4")
        : AppStrings.Texts("BladeAnimationSpeedSlow", "BladeAnimationSpeedMedium", "BladeAnimationSpeedFast");
    public int LightingSpeedIndex
    {
        get => LightingSpeed - 1;
        set
        {
            if (value >= 0 && value < MaximumLightingSpeed)
                LightingSpeed = checked((byte)(value + 1));
        }
    }
    public byte LightingDirection
    {
        get => _lightingDirection;
        set
        {
            if (SetField(ref _lightingDirection, value)) OnPropertyChanged(nameof(LightingDirectionIndex));
        }
    }
    /// <summary>Native Chroma width (100..400) for the software wave, ripple and tidal effects.</summary>
    public double LightingWidth
    {
        get => _lightingWidth;
        set => SetField(ref _lightingWidth, Math.Clamp(value, 100, 400));
    }
    public int LightingDirectionIndex
    {
        get => Math.Clamp(LightingDirection - 1, 0, 1);
        set
        {
            if (value is >= 0 and <= 1) LightingDirection = checked((byte)(value + 1));
        }
    }
    /// <summary>
    /// The same wire ids mean a different direction per device family, so the protocol still
    /// follows each bundle's wave axis. The UI uses one forward/reverse wording for every
    /// device that can express both; only an up/down-only wave keeps its own labels.
    /// </summary>
    public IReadOnlyList<string> LightingDirectionOptions =>
        Connection.Definition.WaveAxis switch
        {
            RazerWaveDirectionAxis.UpDown =>
                [AppStrings.Text("CoolingPadLightingDirectionUp"),
                 AppStrings.Text("CoolingPadLightingDirectionDown")],
            _ => [AppStrings.Text("RazerHidLightingDirectionForward"),
                  AppStrings.Text("RazerHidLightingDirectionReverse")],
        };
    public Visibility LightingPresetVisibility => VisibleWhen(SecondaryColorVisibility == Visibility.Visible ||
        (PrimaryColorVisibility == Visibility.Visible && SelectedLightingEffect == RazerHidLightingEffect.StarlightSingle &&
         LightingEffects.Contains(RazerHidLightingEffect.StarlightDual)));
    public Visibility PrimaryColorVisibility => VisibleWhen(!IsMouseDockAutomated && LightingEffects.Contains(SelectedLightingEffect) &&
        SelectedLightingEffect is
        RazerHidLightingEffect.Static or RazerHidLightingEffect.Reactive or RazerHidLightingEffect.Blinking or
        RazerHidLightingEffect.BreathingSingle or RazerHidLightingEffect.BreathingDual or
        RazerHidLightingEffect.StarlightSingle or RazerHidLightingEffect.StarlightDual or
        RazerHidLightingEffect.SoftwareAudioMeter or RazerHidLightingEffect.SoftwareSpectrum or
        RazerHidLightingEffect.SoftwareWave or RazerHidLightingEffect.SoftwareFire or
        RazerHidLightingEffect.SoftwareWheel or RazerHidLightingEffect.SoftwareGradient or
        RazerHidLightingEffect.SoftwareRipple or RazerHidLightingEffect.SoftwareTidal or
        RazerHidLightingEffect.SoftwareRadiate);
    public Visibility SecondaryColorVisibility => VisibleWhen(!IsMouseDockAutomated && LightingEffects.Contains(SelectedLightingEffect) &&
        SelectedLightingEffect is
        RazerHidLightingEffect.BreathingDual or RazerHidLightingEffect.StarlightDual or
        RazerHidLightingEffect.SoftwareAudioMeter or RazerHidLightingEffect.SoftwareSpectrum or
        RazerHidLightingEffect.SoftwareWave or RazerHidLightingEffect.SoftwareFire or
        RazerHidLightingEffect.SoftwareWheel or RazerHidLightingEffect.SoftwareGradient or
        RazerHidLightingEffect.SoftwareRipple or RazerHidLightingEffect.SoftwareTidal or
        RazerHidLightingEffect.SoftwareRadiate);
    public Visibility TertiaryColorVisibility => VisibleWhen(!IsMouseDockAutomated && LightingEffects.Contains(SelectedLightingEffect) &&
        SelectedLightingEffect is
        RazerHidLightingEffect.SoftwareAudioMeter or RazerHidLightingEffect.SoftwareSpectrum or
        RazerHidLightingEffect.SoftwareWave or RazerHidLightingEffect.SoftwareFire or
        RazerHidLightingEffect.SoftwareWheel or RazerHidLightingEffect.SoftwareRipple or
        RazerHidLightingEffect.SoftwareTidal or RazerHidLightingEffect.SoftwareRadiate);
    public Visibility LightingSpeedVisibility => VisibleWhen(!IsMouseDockAutomated && LightingEffects.Contains(SelectedLightingEffect) &&
        SelectedLightingEffect is
        RazerHidLightingEffect.Reactive or
        RazerHidLightingEffect.StarlightRandom or RazerHidLightingEffect.StarlightSingle or
        RazerHidLightingEffect.StarlightDual or RazerHidLightingEffect.SoftwareWheel or
        RazerHidLightingEffect.SoftwareWave or
        RazerHidLightingEffect.SoftwareRipple or RazerHidLightingEffect.SoftwareTidal);
    public Visibility LightingWidthVisibility => VisibleWhen(LightingEffects.Contains(SelectedLightingEffect) &&
        SelectedLightingEffect is
        RazerHidLightingEffect.SoftwareWave or
        RazerHidLightingEffect.SoftwareRipple or RazerHidLightingEffect.SoftwareTidal);
    public byte MaximumLightingSpeed => SelectedLightingEffect == RazerHidLightingEffect.Reactive ? (byte)4 : (byte)3;
    public Visibility LightingDirectionVisibility => VisibleWhen(!IsMouseDockAutomated && LightingEffects.Contains(SelectedLightingEffect) &&
        SelectedLightingEffect is
        RazerHidLightingEffect.Wave or RazerHidLightingEffect.Wheel or
        RazerHidLightingEffect.SoftwareWave or RazerHidLightingEffect.SoftwareWheel);
    public bool IsLightingBusy { get => _isLightingBusy; private set => SetBusy(ref _isLightingBusy, value, nameof(CanApplyLighting), nameof(CanSaveLighting), nameof(CanTriggerReactive)); }
    public bool IsLightingLoading { get => _isLightingLoading; private set => SetField(ref _isLightingLoading, value); }
    private bool CanApplyLightingEffect =>
        (IsSoftwareLightingEffect(SelectedLightingEffect)
            ? SupportsSoftwareLighting
            : CanUse(RazerHidBackendCapability.LightingEffectWrite)) &&
        LightingEffects.Contains(SelectedLightingEffect);
    public Visibility LightingSaveVisibility => VisibleWhen(
        CanApplyLightingEffect ||
        BrightnessWriteVisibility == Visibility.Visible ||
        LedStateWriteVisibility == Visibility.Visible);
    public bool CanSaveLighting => CanApplyLightingEffect || CanEditBrightness || CanWriteLedState;
    public bool CanApplyLighting => LightingEnabled && CanSaveLighting;
    public Visibility BrightnessVisibility => VisibleWhen(
        SupportsVirtualBrightness ||
        !UsesSoftwareBrightness && SelectedZoneCapabilities is { } zone &&
        (zone.CanReadBrightness && !_unsupportedBrightnessReads.Contains(SelectedLightingZone) ||
         zone.CanWriteBrightness && !_unsupportedBrightnessWrites.Contains(SelectedLightingZone)));
    public Visibility BrightnessWriteVisibility => VisibleWhen(SupportsBrightnessWrite);
    public Visibility BrightnessEditorVisibility => BrightnessWriteVisibility;
    public byte Brightness
    {
        get => _brightness;
        set
        {
            if (SetField(ref _brightness, value)) OnPropertyChanged(nameof(BrightnessText));
        }
    }
    public string BrightnessText => _brightnessKnown || SupportsBrightnessWrite
        ? $"{Math.Round(Brightness / 255d * 100)}%"
        : "--";
    public bool IsBrightnessBusy { get => _isBrightnessBusy; private set => SetBusy(ref _isBrightnessBusy, value, nameof(CanEditBrightness), nameof(CanWriteBrightness)); }
    public bool CanWriteBrightness => CanWrite && !IsBrightnessBusy && SupportsBrightnessWrite;
    public bool CanEditBrightness => CanWrite && SupportsBrightnessWrite;
    public Visibility LedStateVisibility => VisibleWhen(SelectedZoneCapabilities is { } zone &&
        (zone.CanReadState && !_unsupportedLedStateReads.Contains(SelectedLightingZone) ||
         zone.CanWriteState && !_unsupportedLedStateWrites.Contains(SelectedLightingZone)));
    public Visibility LedStateWriteVisibility => VisibleWhen(SelectedZoneCapabilities?.CanWriteState == true &&
        !_unsupportedLedStateWrites.Contains(SelectedLightingZone));
    public Visibility LedStateEditorVisibility => LedStateWriteVisibility;
    public Visibility LedStateReadOnlyVisibility => VisibleWhen(SelectedZoneCapabilities?.CanReadState == true &&
        _unsupportedLedStateReads.Contains(SelectedLightingZone) == false &&
        LedStateWriteVisibility == Visibility.Collapsed);
    public string LedStateText => !_ledStateKnown ? "--" :
        AppStrings.Text(LedEnabled ? "Text_7E6D2390" : "Text_39B523BD");
    public bool LedEnabled
    {
        get => _ledEnabled;
        set
        {
            if (SetField(ref _ledEnabled, value)) OnPropertyChanged(nameof(LedStateText));
        }
    }
    public bool IsLedStateBusy { get => _isLedStateBusy; private set => SetBusy(ref _isLedStateBusy, value, nameof(CanWriteLedState)); }
    public bool CanWriteLedState => CanWrite &&
        SelectedZoneCapabilities?.CanWriteState == true &&
        !_unsupportedLedStateWrites.Contains(SelectedLightingZone);
    public Visibility ReactiveTriggerVisibility => VisibleWhen(Has(RazerHidBackendCapability.ReactiveTriggerWrite));
    public bool CanTriggerReactive => CanUse(RazerHidBackendCapability.ReactiveTriggerWrite);

    public Visibility MatrixVisibility => VisibleWhen(MatrixCells.Count > 0 && Has(RazerHidBackendCapability.MatrixFrameWrite));
    public ObservableCollection<RazerHidMatrixCellViewModel> MatrixCells { get; } = new();
    public bool IsMatrixBusy { get => _isMatrixBusy; private set => SetBusy(ref _isMatrixBusy, value, nameof(CanApplyMatrix)); }
    public bool CanApplyMatrix => CanUse(RazerHidBackendCapability.MatrixFrameWrite) &&
        LightingEnabled;

    public bool IsOnboardProfileBusy
    {
        get => _isOnboardProfileBusy;
        private set
        {
            SetBusy(
                ref _isOnboardProfileBusy,
                value,
                nameof(CanEditOnboardProfile),
                nameof(CanApplyOnboardProfile),
                nameof(CanCreateOnboardProfile),
                nameof(CanDeleteOnboardProfile),
                nameof(CanResetOnboardProfile));
            OnPropertyChanged(nameof(CanSaveKeyboardMappingToOnboard));
        }
    }
    public bool CanEditOnboardProfile =>
        CanUse(RazerHidBackendCapability.OnboardProfileWrite) && !IsOnboardProfileBusy;

    public Visibility FnPrimaryVisibility => VisibleWhen(Has(RazerHidBackendCapability.FnPrimaryWrite));
    public bool IsFnBusy { get => _isFnBusy; private set => SetBusy(ref _isFnBusy, value, nameof(CanSetFnPrimary)); }
    public bool CanSetFnPrimary => CanUse(RazerHidBackendCapability.FnPrimaryWrite);

}
