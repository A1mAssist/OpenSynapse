using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using OpenSynapse.App.Runtime;
using OpenSynapse.Core.Audio;
using OpenSynapse.Core.Diagnostics;
using OpenSynapse.Core.Devices;
using OpenSynapse.Core.Displays;
using OpenSynapse.Core.Profiles;
using OpenSynapse.Core.Sensors;
using OpenSynapse.Windows.Input;
using OpenSynapse.Windows.Lighting;
using OpenSynapse.Windows.Lifecycle;
using OpenSynapse.Windows.Protocols;
using OpenSynapse.Windows.Devices;
using static OpenSynapse.App.ViewModels.DeviceUiCatalog;

namespace OpenSynapse.App.ViewModels;

public sealed partial class MainViewModel : INotifyPropertyChanged, IAsyncDisposable
{
    private readonly IRazerDeviceTelemetryReader _deviceTelemetryReader;
    private readonly ProfileStore _profileStore;
    private readonly MachineSettingsStore _machineSettingsStore;
    private readonly IPowerSourceProvider _powerSourceProvider;
    private readonly LocalDiagnosticLog _diagnosticLog;
    private HashSet<int>? _internalDisplayRefreshRateCycleHertz;
    private IReadOnlyList<BladePerformanceMode>? _legacyPerformanceCycleModes;
    private IReadOnlyList<int>? _legacyRefreshRateCycleHertz;
    private readonly DeviceOperationGate _deviceOperationGate = new();
    private ProfileDocument _profile = ProfileDocument.CreateDefault();
    private MachineSettings _machineSettings = new();
    internal CapsLockLightSettings CapsLockLights { get; }
    private string _deviceTelemetryTimeText = AppStrings.Text("Text_CF8B06AA");
    private string _deviceErrorText = string.Empty;
    private string _deviceQueryErrorText = string.Empty;
    private string _deviceOperationErrorText = string.Empty;
    private string _performanceErrorText = string.Empty;
    private string _displayErrorText = string.Empty;
    private string _errorText = string.Empty;
    private bool _isBusy;
    private IReadOnlyList<DeviceDescriptor> _deviceDescriptors = Array.Empty<DeviceDescriptor>();
    private int _disposed;
    private readonly Microsoft.UI.Dispatching.DispatcherQueue? _dispatcher =
        Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread();

    public MainViewModel(
        IDeviceDiscovery discovery,
        IRazerDeviceTelemetryReader deviceTelemetryReader,
        IPerformanceMonitor performanceMonitor,
        ProfileStore? profileStore = null,
        IPowerSourceProvider? powerSourceProvider = null,
        IActiveApplicationProvider? activeApplicationProvider = null,
        LocalDiagnosticLog? diagnosticLog = null,
        IInternalDisplayController? internalDisplayController = null,
        IBladeLightingController? bladeLightingController = null,
        WindowsStartupManager? startupManager = null,
        string? executablePath = null,
        IReadOnlyList<string>? startupDiagnostics = null,
        WindowsTouchpadController? touchpadController = null,
        RazerHidDeviceService? razerHidDeviceService = null,
        RazerHidSpecialLightingService? razerHidSpecialLightingService = null,
        RazerFirmwareUpdateClient? firmwareUpdateClient = null,
        IThxAudioController? thxAudioController = null,
        bool thxAudioSupported = false,
        IMacroInputSink? macroInputSink = null,
        MachineSettingsStore? machineSettingsStore = null,
        bool liteMode = false,
        Action<bool, bool>? persistStartup = null,
        RazerGamepadSessionFactory? gamepadSessionFactory = null,
        IRazerFeatureTransport? razerTransport = null,
        IMacroInputSink? mappingInputFallback = null)
    {
        ProfileSettingsRegistration.EnsureRegistered();
        IsLiteMode = liteMode;
        _deviceTelemetryReader = deviceTelemetryReader;
        _profileStore = profileStore ?? new ProfileStore();
        _machineSettingsStore = machineSettingsStore ?? new MachineSettingsStore();
        _powerSourceProvider = powerSourceProvider ?? UnknownPowerSourceProvider.Instance;
        _diagnosticLog = diagnosticLog ?? new LocalDiagnosticLog();
        CoolingPad = new RazerCoolingPadViewModel(
            cancellationToken => RazerCoolingPadService.ConnectAsync(
                message => _diagnosticLog.TryWrite("cooling-pad", message), cancellationToken),
            performanceMonitor,
            () => _profile,
            SaveProfileAsync,
            () => Blade?.ConfirmedPerformanceMode ?? Refresh?.LastTelemetry?.BladePerformanceMode,
            () => (ushort)(_deviceDescriptors.FirstOrDefault(device =>
                DeviceProtocolFamilies.IsBlade(device.ProtocolFamily))?.ProductId ?? 0));
        Kiyo = new RazerKiyoViewModel(
            message => _diagnosticLog.TryWrite("kiyo", message),
            () => _profile,
            SaveProfileAsync);
        Telemetry = new TelemetryWorkspace(
            performanceMonitor,
            _powerSourceProvider,
            () => Refresh!.IsDisplayAvailable,
            () => CurrentPowerSource,
            error => SetPerformanceError(error));
        Firmware = new FirmwareWorkspace(
            firmwareUpdateClient ?? new RazerFirmwareUpdateClient(),
            () => _deviceDescriptors);
        Macros = new MacroWorkspace(
            () => GetActiveProfile(),
            async token =>
            {
                await _profileStore.SaveAsync(_profile, token);
                return true;
            },
            _diagnosticLog,
            macroInputSink,
            () => _profile,
            () => Refresh?.IsDeviceIoPaused == true);
        Blade = new BladeWorkspace(
            deviceTelemetryReader,
            bladeLightingController,
            touchpadController,
            _diagnosticLog,
            () => _profile,
            document => _profile = document,
            SaveProfileAsync,
            () => _machineSettings,
            SaveMachineSettingsAsync,
            RunDeviceOperationAsync,
            () => _deviceDescriptors,
            () => CurrentPowerSourceEvidence,
            _deviceOperationGate,
            power => Refresh!.UpdateAdapterPower(power),
            () => Refresh?.LastTelemetry,
            () => _internalDisplayRefreshRateCycleHertz,
            () => Refresh!.IsDisplayAvailable,
            () => Refresh!.IsBrightnessRestorePending,
            () => Volatile.Read(ref _disposed) != 0,
            SetDeviceOperationError,
            () => Refresh!.RequestDeviceRefresh(),
            descriptor => Refresh!.GetDeviceProfileName(new DeviceBindingKey(
                descriptor.VendorId, descriptor.ProductId, descriptor.Id)),
            rate => InternalDisplayRefreshRateChangedByUser?.Invoke(rate),
            Firmware.ApplyMcuVersion,
            () => Display!,
            () => Fan!,
            () => Lighting!,
            () => Devices.FirstOrDefault(device => DeviceProtocolFamilies.IsBlade(device.ProtocolFamily)),
            GetDeviceSerialAsync,
            () => CoolingPad);
        RazerDrivers = new RazerDriverWorkspace(_diagnosticLog);
        Display = new DisplayWorkspace(
            internalDisplayController,
            () => Blade.IsSelectedRefreshRatePowerActive,
            () => Blade.EditableRefreshRateProfile,
            SaveProfileAsync,
            RunDeviceOperation,
            SetDisplayError,
            () => _profile,
            () => _deviceDescriptors,
            _diagnosticLog,
            () => Volatile.Read(ref _disposed) != 0);
        Profiles = new ProfilesWorkspace(
            _profileStore,
            () => _profile,
            document => _profile = document,
            GetActiveProfile,
            SaveProfileAsync,
            Macros,
            ApplyProfileShortcuts,
            () => Blade.PerformanceModes,
            () => Blade.ConfirmedPerformanceMode,
            () => Display.InternalDisplayRefreshRates,
            () => _legacyPerformanceCycleModes,
            () => _legacyRefreshRateCycleHertz,
            startupManager,
            executablePath,
            _deviceOperationGate,
            busy => IsBusy = busy,
            SetDeviceOperationError,
            ReportApplicationError,
            () => Refresh!.RequestProfileApply(),
            persistStartup: persistStartup,
            renameProfileReferences: (oldName, newName, token) =>
                RequireDeviceRules().RenameProfile(oldName, newName, token),
            countProfileReferences: profileName =>
                RequireDeviceRules().CountProfileReferences(profileName),
            countMissingProfileReferences: profileNames =>
                RequireDeviceRules().CountMissingProfileReferences(profileNames),
            liteMode: liteMode,
            connectedDeviceKeys: ConnectedProfileDeviceKeys)
        {
            ConnectedDeviceName = key => _deviceDescriptors.FirstOrDefault(device =>
                StringComparer.OrdinalIgnoreCase.Equals(ProfileResolver.GetDeviceKey(device), key))?.Name ?? PackMice?.DeviceName(key),
        };
        Macros.SetProfileSwitchHandler(Profiles.SelectProfileAsync);
        Fan = new FanWorkspace(
            deviceTelemetryReader,
            performanceMonitor,
            () => _profile,
            document => _profile = document,
            () => Blade.EditablePerformanceProfile,
            SaveProfileAsync,
            Blade.RefreshPerformanceEditor,
            () => _deviceDescriptors,
            () => CurrentPowerSource,
            () => Blade.IsSelectedPerformancePowerActive,
            () => Blade.SelectedPerformancePowerState,
            Blade.State,
            () => Blade.PerformanceModeIndex,
            () => Blade.CanSetFan,
            mode => Blade.SetPerformanceMode(mode, confirm: false),
            Blade.DisableMaxFanForFanControlAsync,
            _diagnosticLog,
            RunDeviceOperation,
            () => Refresh!.RequestDeviceRefresh(),
            device => Refresh!.GetDeviceProfileName(new DeviceBindingKey(
                device.VendorId, device.ProductId, device.Id)),
            Blade.WaitForPerformanceModeIdleAsync);
        Lighting = new LightingWorkspace(
            bladeLightingController,
            _deviceTelemetryReader,
            _diagnosticLog,
            () => _deviceDescriptors,
            () => _profile,
            () => CurrentPowerSource,
            () => Blade.LightingDialect,
            available => Refresh!.SetDisplayAvailableFlag(available),
            () => Refresh!.IsDisplayAvailable,
            _deviceOperationGate,
            () => Refresh!.RequestDeviceRefresh(),
            SetDeviceOperationError,
            RunLightingOnDispatcherAsync,
            () => Fan.StopAsync("suspend"),
            SetRazerHidChromaEnabled,
            Blade.State);
        RazerHid = new RazerHidWorkspace(
            razerHidDeviceService,
            razerHidSpecialLightingService,
            () => CurrentPowerSource,
            () => _profile,
            GetActiveProfile,
            SaveProfileAsync,
            _diagnosticLog,
            () => Lighting.IsChromaIntegrationEnabled,
            () => Macros.Items.Select(macro => macro.Definition).ToArray(),
            Macros.TryApplyMacroBindingAsync,
            Macros.TryClearMacroTriggerAsync,
            () => _machineSettings,
            SaveMachineSettingsAsync,
            ct => Refresh!.RefreshDevicesAsync(ct),
            RefreshDeviceOverviewVisibility,
            SetDeviceOperationError,
            DispatcherQueue.GetForCurrentThread(),
            _deviceOperationGate,
            activeApplicationProvider,
            mappingInputFallback);
        RazerHid.MappingFactory = connection =>
            connection.Definition.ProductId == ViperProduct184Protocol.ProductId
                ? CreateViperMappingViewModel(connection)
                : null;
        Macros.SoftwareBindingRestorer = RazerHid.RestoreSoftwareMacroBindingAsync;
        Macros.SoftwareBindingRestoreTransactionFactory = RazerHid.BeginSoftwareBindingRestoreAsync;
        Profiles.ApplyMappingTransitionAsync = async (previous, change, save, token) =>
        {
            Macros.SetProfileTransitionActive(true);
            try { await RazerHid.ApplyProfileMappingTransitionAsync(previous, Refresh!.GetMappingProfileName, change, save, token); }
            catch
            {
                _profile = previous;
                Profiles.RefreshProfileState();
                throw;
            }
            finally
            {
                Macros.SetProfileTransitionActive(false);
                await RazerHid.SyncPrivateKeyDriverModeAsync();
            }
        };
        RazerHid.KeypadMacroTransactionFactory = Macros.BeginKeypadMacroTransactionAsync;
        RazerHid.MigrateKeypadMacroTriggersAsync = Macros.MigrateKeypadMacroTriggersAsync;
        RazerHid.MouseHostInputHandler = Macros.TryHandleDeviceMacroInput;
        RazerHid.MousePrivateReaderCompletion = Macros.GetPrivateKeyReaderCompletionAsync;
        CoolingPad.ButtonReaderCompletion = Macros.GetPrivateKeyReaderCompletionAsync;
        Macros.SetDeviceMacroResolver(RazerHid.ResolveDeviceMacros);
        Macros.SetMousePrivateInputHandler(RazerHid.TryHandleMousePrivateInput);
        Macros.SetMouseHostInputOwner(RazerHid.IsMouseHostInputOwned);
        CapsLockLights = new(razerHidDeviceService?.CapsLockOverlay, () => _machineSettings, SaveMachineSettingsAsync);
        if (razerHidDeviceService is not null)
            razerHidDeviceService.HostMappingInput += Macros.HandleDeviceMappingInput;
        Macros.SoftwareTriggerBinder = RazerHid.BindSoftwareMacroTriggerAsync;
        Macros.TriggerChanged += (_, _) => RazerHid.InvalidateMappings();
        RazerHid.ConnectionsChanged += () =>
            Macros.SetUnhandledRazerKeyHandler(
                RazerHid.CurrentConnections.Any(connection => connection.Definition.Category is
                    DeviceCategory.Mouse or DeviceCategory.Keyboard or DeviceCategory.Laptop)
                    ? (input, hyperShift) => _ = RazerHid.HandleUnhandledRazerKeyAsync(input, hyperShift)
                    : null);
        RazerHid.DeviceIoPauseChanged = async paused =>
        {
            // Release before closing the input channel. On resume the hook has
            // to be running before the pad can be considered for takeover.
            if (!paused) Macros.SetDeviceIoPaused(false);
            try { return await CoolingPad.SetButtonsPausedAsync(paused); }
            finally { if (paused) Macros.SetDeviceIoPaused(true); }
        };
        Macros.SetTurboResolver(RazerHid.ResolveTurboBinding);
        Macros.MacrosChanged += () =>
        {
            Macros.StopAllTurbo();
            _ = RazerHid.SyncPrivateKeyDriverModeAsync(macrosChanged: true);
        };
        Macros.MacrosChanged += OnLaylaMacrosChanged;
        // The hook runs on its own thread; the sync must not hold up a mouse move.
        Macros.PointerActivity += () => _ = Task.Run(() =>
            RazerHid.SyncPrivateKeyDriverModeAsync(waitForPendingSync: false));
        Macros.WirelessConnectionChanged += OnRazerWirelessConnectionChanged;
        Accessories = new UsbAccessoriesWorkspace(
            _diagnosticLog, RazerHid, Macros, () => _profile, SaveProfileAsync,
            RefreshDeviceLists,
            performanceMonitor, () => CurrentPowerSource, gamepadSessionFactory, razerTransport);
        RazerHid.FindMacroKeyboard = binding => Accessories.KeyboardDevices
            .SingleOrDefault(row => row.Detail.OwnsMacroKey(binding))?.Detail;
        Accessories.PropertyChanged += (_, _) => OnPropertyChanged(nameof(Accessories));
        Diagnostics = new DiagnosticsWorkspace(
            RazerHid,
            startupDiagnostics?.ToArray() ?? Array.Empty<string>(),
            () => Refresh!.LastRefreshText,
            () => DeviceTelemetryTimeText,
            ReadAccessoryDiagnostics,
            () => Devices);
        Accessories.ForgetAccessoryDiagnostic = Diagnostics.ForgetAccessory;
        Refresh = new RefreshWorkspace(
            discovery,
            deviceTelemetryReader,
            _profileStore,
            _powerSourceProvider,
            activeApplicationProvider ?? UnknownActiveApplicationProvider.Instance,
            _diagnosticLog,
            bladeLightingController,
            _deviceOperationGate,
            () => _profile,
            document => _profile = document,
            () => _deviceDescriptors,
            descriptors => _deviceDescriptors = descriptors,
            () => CurrentPowerSource,
            GetDeviceSerialAsync,
            () => _deviceSerials.Clear(),
            RefreshAttachedDevicesAsync,
            Accessories.PollHeadsetPowerAsync,
            Blade,
            Display,
            Fan,
            Lighting,
            RazerHid,
            Telemetry,
            Profiles,
            Firmware,
            Devices,
            RefreshDeviceSelectorItems,
            RefreshDeviceOverviewVisibility,
            SetDeviceQueryError,
            SetDeviceOperationError,
            ResetDeviceTelemetry,
            ApplyDeviceTelemetry,
            Diagnostics,
            () =>
            {
                BlackSharkDevices.Clear();
                _selectedBlackSharkDevice = null;
                SelectedBlackShark = null;
            },
            OnPropertyChanged,
            ApplyAllBleProfilesAsync,
            (power, token) => AccessoryProfileReplay.ApplyAsync(this, _diagnosticLog, power, token),
            liteMode: liteMode, accessories: Accessories);
        Accessories.HeadsetRuleProfileName = connection => Refresh.GetDeviceProfileName(
            new DeviceBindingKey(0x1532, connection.ProductId, connection.DevicePath));
        Accessories.KeyboardRuleProfileName = connection => Refresh.GetDeviceProfileName(
            new DeviceBindingKey(
                0x1532,
                RazerProductAliases.Canonical(connection.ProductId),
                StudioKeyboardCatalog.CreateConnection(connection)?.InstanceId ?? connection.DevicePath));
        Refresh.StudioLightingActive = () => StudioLightingActive?.Invoke() == true ||
            ChromaLightingActive?.Invoke() == true || _ruleLightingActive;
        Refresh.SetRuleLighting = SetRuleLightingAsync;
        Refresh.IsRuleLightingActive = () => _ruleLightingActive;
        Refresh.IsRuleLightingOverridden = () => _ruleLightingManualOverride;
        Refresh.ResetRuleLightingOverride = ResetRuleLightingOverride;
        Profiles.StudioLightingChanged = Refresh.RequestApplicationSwitch;
        Refresh.ApplyViperMapping = ApplyViperMappingAsync;
        Lighting.StudioLightingActive = () => StudioLightingActive?.Invoke() == true ||
            ChromaLightingActive?.Invoke() == true || _ruleLightingActive;
        RazerHid.StudioLightingActive = () => StudioLightingActive?.Invoke() == true ||
            ChromaLightingActive?.Invoke() == true || _ruleLightingActive;
        Accessories.IsExternalLightingActive = () => StudioLightingActive?.Invoke() == true ||
            ChromaLightingActive?.Invoke() == true || _ruleLightingActive;
        FullscreenPolling = new FullscreenPollingRateService(
            () => _profile, () => CurrentPowerSource, RazerHid, Accessories, Refresh, _diagnosticLog);
        InitializeDeviceHome(activeApplicationProvider);
        PackMice = new(DevicePacks, session => new(session, _deviceOperationGate, () => _profile,
            Refresh.GetDeviceProfileName, () => CurrentPowerSource, SaveProfileAsync),
            RefreshDeviceLists, message => _diagnosticLog.TryWrite("device-packs", message));
        Refresh.AttachPackMice(PackMice.Editors);
        Refresh.PackMice = PackMice;
        PackMice.ScanChanged += NotifyScanChanged;
        Tray = new TrayWorkspace(
            () => Devices, RazerHid, Accessories,
            () => BlackSharkDevices, () => BleDevices, () => AwBleHeadsetDevices,
            () => ApBleHeadsetDevices);
        CpuCurve = new CpuCurveWorkspace(
            (label, operation, token) => RunDeviceOperationAsync(label, operation, token),
            () => Blade.EditablePlatformProfile,
            SaveProfileAsync);
        CpuPower = new CpuPowerLimitWorkspace(
            Blade, () => IsBusy, RunDeviceOperation, SaveProfileAsync, IsLiteMode);
        Profiles.AttachCpuPower(CpuPower);
        ThxAudio = new ThxAudioViewModel(thxAudioController, thxAudioSupported);
        WindowsGipHeadsetDiscovery.DevicesChanged += OnGipHeadsetsChanged;
        PhysicalInputTracker.ActivityResumed += OnPhysicalInputActivityResumed;
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    internal event Action<int>? InternalDisplayRefreshRateChangedByUser;
    internal IReadOnlySet<int>? InternalDisplayRefreshRateCycleHertz =>
        _internalDisplayRefreshRateCycleHertz;

    public ObservableCollection<DeviceRowViewModel> Devices { get; } = new();
    public ObservableCollection<DeviceSelectorItemViewModel> DeviceSelectorItems { get; } = new();
    public bool IsLiteMode { get; }
    public RazerCoolingPadViewModel CoolingPad { get; }
    public RazerKiyoViewModel Kiyo { get; }
    public FirmwareWorkspace Firmware { get; }
    public RefreshWorkspace Refresh { get; }
    public BladeWorkspace Blade { get; }
    public CpuCurveWorkspace CpuCurve { get; }
    public CpuPowerLimitWorkspace CpuPower { get; }
    public UsbAccessoriesWorkspace Accessories { get; }
    public ThxAudioViewModel ThxAudio { get; }
    public MacroWorkspace Macros { get; }
    public RazerDriverWorkspace RazerDrivers { get; }
    public RazerHidWorkspace RazerHid { get; }
    internal FullscreenPollingRateService FullscreenPolling { get; }
    public TrayWorkspace Tray { get; }
    public ProfilesWorkspace Profiles { get; }
    public TelemetryWorkspace Telemetry { get; }
    public FanWorkspace Fan { get; }
    public DisplayWorkspace Display { get; }
    public LightingWorkspace Lighting { get; }
    public DiagnosticsWorkspace Diagnostics { get; }

    public string DeviceTelemetryTimeText { get => _deviceTelemetryTimeText; private set => SetField(ref _deviceTelemetryTimeText, value); }

    public string DeviceErrorText
    {
        get => _deviceErrorText;
        private set
        {
            if (SetField(ref _deviceErrorText, value))
            {
                OnPropertyChanged(nameof(HasDeviceError));
                UpdateErrorText();
            }
        }
    }

    public bool HasDeviceError => !string.IsNullOrWhiteSpace(DeviceErrorText);

    public string ErrorText
    {
        get => _errorText;
        private set { if (SetField(ref _errorText, value)) OnPropertyChanged(nameof(HasError)); }
    }

    public bool HasError => !string.IsNullOrWhiteSpace(ErrorText);

    public bool IsBusy
    {
        get => _isBusy;
        private set { if (SetField(ref _isBusy, value)) CpuPower?.NotifyBusyChanged(); }
    }

    public bool CanRefresh => !StartupScanPending;

    internal IReadOnlyList<DeviceDescriptor> CurrentDeviceDescriptors => _deviceDescriptors;

    internal Func<Task>? SuspendStudioLighting { get; set; }

    internal Task SuspendStudioLightingAsync() =>
        RunLightingOnDispatcherAsync(() => SuspendStudioLighting?.Invoke() ?? Task.CompletedTask);

    internal Func<Task>? SuspendStudioForChroma { get; set; }
    internal Func<Task>? ResumeStudioAfterChroma { get; set; }
    internal Action? CancelStudioResumeAfterChroma { get; set; }
    internal Func<bool>? ChromaLightingActive { get; set; }

    internal Task SuspendLightingForChromaAsync() => RunLightingOnDispatcherAsync(async () =>
    {
        if (SuspendStudioForChroma is { } suspend) await suspend();
        await RazerHid.SuspendLightingForChromaAsync();
    });

    internal Task ResumeStudioAfterChromaAsync() => RunLightingOnDispatcherAsync(() =>
        ResumeStudioAfterChroma?.Invoke() ?? Task.CompletedTask);

    internal Task CancelStudioResumeAfterChromaAsync() => RunLightingOnDispatcherAsync(() =>
    {
        CancelStudioResumeAfterChroma?.Invoke();
        return Task.CompletedTask;
    });

    internal Task RunLightingOnDispatcherAsync(Func<Task> action)
    {
        if (_dispatcher is null || _dispatcher.HasThreadAccess) return action();
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!_dispatcher.TryEnqueue(async () =>
            {
                try { await action(); completion.TrySetResult(); }
                catch (Exception error) { completion.TrySetException(error); }
            }))
            completion.TrySetException(new InvalidOperationException("The lighting dispatcher is unavailable."));
        return completion.Task;
    }

    /// <summary>True while the Lighting Studio effect is the active lighting surface.</summary>
    internal Func<bool>? StudioLightingActive { get; set; }

    private readonly SemaphoreSlim _ruleLightingGate = new(1, 1);
    private volatile bool _ruleLightingActive;
    private volatile bool _ruleLightingManualOverride;

    /// <summary>True while a per-application profile owns the lighting output.</summary>
    internal bool RuleLightingActive => _ruleLightingActive;

    /// <summary>Blocks or replays Chroma frames while a profile owns lighting.</summary>
    internal Func<bool, Task>? SetChromaRuleBlocked { get; set; }

    internal Func<bool>? ChromaSessionActive { get; set; }

    internal void ResetRuleLightingOverride() => _ruleLightingManualOverride = false;

    /// <summary>
    /// A profile rule took the lighting from Studio/Chroma. The first rule to enter
    /// suspends the current owner; the last to leave hands output back.
    /// </summary>
    internal async Task SetRuleLightingAsync(
        bool active,
        IReadOnlyCollection<string>? instanceIds = null)
    {
        if (!active && !_ruleLightingActive) return;
        await _ruleLightingGate.WaitAsync().ConfigureAwait(true);
        try
        {
            if (active == _ruleLightingActive)
            {
                if (active && instanceIds is { Count: > 0 })
                    await RazerHid.SuspendLightingForRulesAsync(instanceIds).ConfigureAwait(true);
                return;
            }
            if (active && _ruleLightingManualOverride) return;
            if (active)
            {
                _ruleLightingActive = true;
                try
                {
                    if (SetChromaRuleBlocked is { } block) await block(true).ConfigureAwait(true);
                    await SuspendRuleLightingOutputsAsync(instanceIds).ConfigureAwait(true);
                }
                catch
                {
                    _ruleLightingActive = false;
                    await HandBackLightingAsync().ConfigureAwait(true);
                    throw;
                }
            }
            else
            {
                _ruleLightingActive = false;
                await HandBackLightingAsync().ConfigureAwait(true);
            }
        }
        finally { _ruleLightingGate.Release(); }
    }

    /// <summary>Manual Studio output always wins over a rule.</summary>
    internal async Task CancelRuleLightingTakeoverAsync()
    {
        _ruleLightingManualOverride = true;
        await SetRuleLightingAsync(false).ConfigureAwait(true);
    }

    private Task SuspendRuleLightingOutputsAsync(IReadOnlyCollection<string>? instanceIds) =>
        RunLightingOnDispatcherAsync(async () =>
        {
            if (SuspendStudioForChroma is { } suspend) await suspend();
            if (instanceIds is { Count: > 0 })
                await RazerHid.SuspendLightingForRulesAsync(instanceIds);
        });

    // Failure here must still lift the Chroma block and the Studio suspension, or the
    // lights stay dead until restart.
    private async Task HandBackLightingAsync()
    {
        var chromaActive = ChromaSessionActive?.Invoke() == true;
        try { await RestoreLightingAfterExternalAsync().ConfigureAwait(true); }
        catch (Exception exception)
        {
            _diagnosticLog.TryWrite("lighting-rules", $"restore failed: {exception.Message}");
        }
        try
        {
            if (SetChromaRuleBlocked is { } unblock) await unblock(false).ConfigureAwait(true);
        }
        catch (Exception exception)
        {
            _diagnosticLog.TryWrite("lighting-rules", $"chroma unblock failed: {exception.Message}");
        }
        // A still-connected game wins over Studio; otherwise the previous effect resumes.
        if (!chromaActive) await ResumeStudioAfterChromaAsync().ConfigureAwait(true);
    }

    // Shared hand-back path for Chroma hosts and Lighting Studio.
    internal Task RestoreLightingAfterExternalAsync() => RunLightingOnDispatcherAsync(async () =>
    {
        var failures = new List<Exception>();
        async Task RestoreAsync(Func<Task> restore)
        {
            try { await restore(); }
            catch (Exception error) { failures.Add(error); }
        }
        await RestoreAsync(() => Lighting.RestoreBladeLightingAfterExternalAsync());
        await RestoreAsync(() => RazerHid.RestoreLightingAfterExternalAsync());
        await RestoreAsync(() => Accessories.RestoreLightingAfterExternalAsync(
            CurrentPowerSource, CancellationToken.None));
        if (failures.Count != 0) throw new AggregateException("Lighting hand-back was incomplete.", failures);
    });

    /// <summary>Called after Studio has stopped writing the named owned instances.</summary>
    internal async Task RestoreStudioLightingAsync(IReadOnlyCollection<string> instanceIds)
    {
        ArgumentNullException.ThrowIfNull(instanceIds);
        var failures = new List<Exception>();
        foreach (var instanceId in instanceIds.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            try
            {
                ArgumentException.ThrowIfNullOrWhiteSpace(instanceId);
                if (CurrentDeviceDescriptors.Any(device =>
                        DeviceProtocolFamilies.IsBlade(device.ProtocolFamily) &&
                        StringComparer.OrdinalIgnoreCase.Equals(device.Id, instanceId)))
                {
                    await Lighting.RestoreBladeLightingAfterExternalAsync(instanceId).ConfigureAwait(true);
                }
                else if (RazerHid.CurrentConnections.Any(connection =>
                             StringComparer.OrdinalIgnoreCase.Equals(connection.InstanceId, instanceId)))
                {
                    await RazerHid.RestoreLightingAfterExternalAsync(
                        instanceIds: [instanceId]).ConfigureAwait(true);
                }
                else
                {
                    await Accessories.RestoreLightingAfterExternalAsync(
                        CurrentPowerSource, CancellationToken.None, [instanceId]).ConfigureAwait(true);
                }
            }
            catch (Exception exception)
            {
                failures.Add(new InvalidOperationException(
                    $"Lighting restore failed for {instanceId}: {exception.Message}", exception));
            }
        }

        if (failures.Count > 0)
        {
            throw new InvalidOperationException(
                string.Join(Environment.NewLine, failures.Select(failure => failure.Message)),
                new AggregateException(failures));
        }
    }

    internal bool StartupScanPending
    {
        get => field || PackMice.IsScanning;
        set { if (field != value) { field = value; NotifyScanChanged(); } }
    }

    private void NotifyScanChanged()
    {
        OnPropertyChanged(nameof(EmptyStateText));
        OnPropertyChanged(nameof(CanRefresh));
    }

    public string EmptyStateText => ConnectedDevices.Count != 0 ? string.Empty
        : AppStrings.Text(StartupScanPending ? "LaunchScanningDevices" : "Text_76BEF6E0");

    public Visibility EmptyStateVisibility => ConnectedDevices.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

    public string ActivePowerSourceText => AppStrings.FormatText(
        "ActivePowerSource",
        PowerSourcePresentation.Format(CurrentPowerSource));

    /// <summary>Chroma ownership also gates the selected RazerHid device's software lighting.</summary>
    private void SetRazerHidChromaEnabled(bool enabled) =>
        RazerHid.SelectedDevice?.SetChromaIntegrationEnabled(enabled);

    internal DevicePackWorkspace DevicePacks { get; } = new();
    internal PackMouseRuntime PackMice { get; }

    public void RefreshLocalization() => RefreshLocalizationCore();

    private PowerSourceKind CurrentPowerSource => CurrentPowerSourceEvidence.Kind;

    private IReadOnlySet<string> ConnectedProfileDeviceKeys()
    {
        var keys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var descriptor in _deviceDescriptors)
            keys.Add(ProfileResolver.GetDeviceKey(descriptor));
        foreach (var connection in RazerHid.CurrentConnections)
            keys.Add(ProfileResolver.GetDeviceKey(connection.ToDescriptor()));
        foreach (var keyboard in Accessories.KeyboardDevices)
            keys.Add(keyboard.Detail.ProfileDeviceKey);
        foreach (var mouse in PackMice.Rows.Where(row => row.Editor.Device.InstanceId is not null))
            keys.Add(ProfileResolver.GetDeviceKey(mouse.Editor.Device));
        return keys;
    }

    private PowerSourceResolver.PowerSourceEvidence CurrentPowerSourceEvidence =>
        PowerSourceResolver.ResolveEvidence(
            _powerSourceProvider.IsPluggedIn,
            Refresh?.LastTelemetry?.BladeAdapterPower);

    /// <summary>
    /// The profile changed, so everything that follows the active profile is refreshed here:
    /// the shortcut cycle, the Blade editors, and the macro bindings. The profile page has
    /// already rebuilt its own lists before calling this.
    /// </summary>
    private void ApplyProfileShortcuts(
        HashSet<BladePerformanceMode> cycleModes,
        IReadOnlyList<int>? refreshRates)
    {
        _internalDisplayRefreshRateCycleHertz = refreshRates?.ToHashSet();
        Blade.ApplyProfileShortcuts(cycleModes, _profile.Global.Blade);
        Macros.RefreshMacroState();
        OnPropertyChanged(nameof(InternalDisplayRefreshRateCycleHertz));
    }

    // False means a reported persistence failure; cancellation and unexpected errors propagate.
    private async Task<bool> SaveProfileAsync(CancellationToken cancellationToken)
    {
        try
        {
            await _profileStore.SaveAsync(_profile, cancellationToken);
            return true;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (InvalidDataException exception)
        {
            SetDeviceOperationError(AppStrings.FormatText("ProfileSaveError", exception.Message));
            return false;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            SetDeviceOperationError(AppStrings.FormatText("ProfileSaveError", exception.Message));
            return false;
        }
    }

    private async Task<bool> SaveMachineSettingsAsync(CancellationToken cancellationToken)
    {
        try
        {
            await _machineSettingsStore.SaveAsync(_machineSettings, cancellationToken);
            return true;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (InvalidDataException exception)
        {
            SetDeviceOperationError(AppStrings.FormatText("ProfileSaveError", exception.Message));
            return false;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            SetDeviceOperationError(AppStrings.FormatText("ProfileSaveError", exception.Message));
            return false;
        }
    }

    private ProfileDefinition GetActiveProfile() =>
        _profile.Profiles.TryGetValue(_profile.ActiveProfileName, out var profile)
            ? profile
            : throw new InvalidOperationException("The active profile is missing from the profile catalog.");

    private bool SetField<T>(ref T field, T value, [CallerMemberName] string? propertyName = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
        {
            return false;
        }

        field = value;
        OnPropertyChanged(propertyName);
        return true;
    }

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));

}
