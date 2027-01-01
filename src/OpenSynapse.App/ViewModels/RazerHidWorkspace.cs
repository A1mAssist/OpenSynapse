using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using Microsoft.UI.Dispatching;
using OpenSynapse.App.Runtime;
using OpenSynapse.Core.Diagnostics;
using OpenSynapse.Core.Devices;
using OpenSynapse.Core.Macros;
using OpenSynapse.Core.Profiles;
using OpenSynapse.Core.Sensors;
using OpenSynapse.Core.Storage;
using OpenSynapse.Windows.Devices;
using OpenSynapse.Windows.Input;
using OpenSynapse.Windows.Protocols;
using static OpenSynapse.Windows.Devices.RazerHidDeviceConnectionSiblings;

namespace OpenSynapse.App.ViewModels;

public sealed partial class RazerHidWorkspace : INotifyPropertyChanged, IAsyncDisposable
{
    /// <summary>Set while the Lighting Studio output pump owns the devices.</summary>
    internal Func<bool>? StudioLightingActive { get; set; }
    internal Func<CancellationToken, Task>? StopStudioLightingForShutdownAsync { get; set; }
    private volatile bool _lightingShutdown;
    internal Func<string, RazerHidLedZone, byte, CancellationToken, Task<bool>>?
        BrightnessStudioApplier { get; set; }

    private readonly RazerHidDeviceService? _deviceService;
    private readonly RazerHidChromaFrameSink? _chromaFrameSink;
    private readonly RazerHidSpecialLightingService? _specialLightingService;
    private readonly Func<PowerSourceKind> _currentPowerSource;
    private readonly Func<ProfileDocument> _getProfile;
    private readonly Func<ProfileDefinition> _getActiveProfile;
    private readonly Func<CancellationToken, Task<bool>> _saveProfileAsync;
    private readonly DeviceOperationGate? _profileOperationGate;
    private readonly LocalDiagnosticLog _diagnosticLog;
    private readonly Func<bool> _chromaIntegrationEnabled;
    private readonly Func<IReadOnlyList<MacroDefinition>> _localMacros;
    private readonly Func<string, MacroInput, MacroTriggerMode, MacroPlaybackMode, int, bool,
        MacroSoftwareBinding?, CancellationToken, Task<string?>>? _softwareMacroBinder;
    private readonly Func<string, MacroInput, bool, CancellationToken, Task<string?>>? _softwareMacroClearer;
    private readonly Func<MachineSettings> _getMachineSettings;
    private readonly Func<CancellationToken, Task<bool>> _saveMachineSettingsAsync;
    private readonly Func<CancellationToken, Task> _refreshDevicesAsync;
    private readonly IMacroInputSink? _mappingInputFallback;
    private readonly Action _refreshDeviceOverview;
    private readonly Action<string> _setDeviceOperationError;
    private readonly DispatcherQueue? _dispatcherQueue;
    // Device rows are rebuilt on the UI thread, but private-key triggers and the
    // lighting pump read connections from their own threads.
    private volatile RazerHidDeviceConnection[] _connectionSnapshot = [];
    private DateTimeOffset _lastLinkedRecoveryCheck;
    private IReadOnlyList<RazerHidSpecialLightingConnection> _krakenConnections = [];
    private readonly SemaphoreSlim _selectionGate = new(1, 1);
    private CancellationTokenSource? _selectionCancellation;
    private bool _selectionVisible = true;
    // Software frame-pump effects outlive a single apply call, so their view model must
    // stay alive instead of being disposed right after the profile is restored.
    private readonly RazerHidSoftwareLightingOwner _softwareLightingOwner;
    private readonly RazerMouseDockLightingController? _mouseDockLighting;
    private readonly LeviathanV2XReconnect _soundbars = new();
    private readonly IActiveApplicationProvider _activeApplicationProvider;
    private readonly RazerHapticBrowserModeRuntime? _hapticBrowserRuntime;
    private readonly ForegroundApplicationEvents? _hapticBrowserEvents;
    private readonly SemaphoreSlim _hapticBrowserGate = new(1, 1);
    private string? _lastHapticBrowserForeground;
    private PowerSourceKind? _lastHapticBrowserPower;
    private HapticBrowserModeTarget[] _lastHapticBrowserTargets = [];
    private int _hapticBrowserDisposed;
    private readonly StudioDeviceVisualLoader _matrixLayoutLoader = new();
    private readonly RazerMousePrivateKeyRuntime _privateKeyRuntime;
    private RazerHidDeviceViewModel? _selectedDevice;
    private RazerHidKrakenViewModel? _selectedKraken;

    internal RazerHidWorkspace(
        RazerHidDeviceService? deviceService,
        RazerHidSpecialLightingService? specialLightingService,
        Func<PowerSourceKind> currentPowerSource,
        Func<ProfileDocument> getProfile,
        Func<ProfileDefinition> getActiveProfile,
        Func<CancellationToken, Task<bool>> saveProfileAsync,
        LocalDiagnosticLog diagnosticLog,
        Func<bool> chromaIntegrationEnabled,
        Func<IReadOnlyList<MacroDefinition>> localMacros,
        Func<string, MacroInput, MacroTriggerMode, MacroPlaybackMode, int, bool,
            MacroSoftwareBinding?, CancellationToken, Task<string?>>? softwareMacroBinder,
        Func<string, MacroInput, bool, CancellationToken, Task<string?>>? softwareMacroClearer,
        Func<MachineSettings> getMachineSettings,
        Func<CancellationToken, Task<bool>> saveMachineSettingsAsync,
        Func<CancellationToken, Task> refreshDevicesAsync,
        Action refreshDeviceOverview,
        Action<string> setDeviceOperationError,
        DispatcherQueue? dispatcherQueue,
        DeviceOperationGate? profileOperationGate = null,
        IActiveApplicationProvider? activeApplicationProvider = null,
        IMacroInputSink? mappingInputFallback = null)
    {
        _deviceService = deviceService;
        _specialLightingService = specialLightingService;
        _currentPowerSource = currentPowerSource;
        _getProfile = getProfile;
        _getActiveProfile = getActiveProfile;
        _saveProfileAsync = saveProfileAsync;
        _profileOperationGate = profileOperationGate;
        _diagnosticLog = diagnosticLog;
        _chromaIntegrationEnabled = chromaIntegrationEnabled;
        _localMacros = localMacros;
        _softwareMacroBinder = softwareMacroBinder;
        _softwareMacroClearer = softwareMacroClearer;
        _getMachineSettings = getMachineSettings;
        _saveMachineSettingsAsync = saveMachineSettingsAsync;
        _refreshDevicesAsync = refreshDevicesAsync;
        _mappingInputFallback = mappingInputFallback;
        _refreshDeviceOverview = refreshDeviceOverview;
        _setDeviceOperationError = setDeviceOperationError;
        _dispatcherQueue = dispatcherQueue;
        _activeApplicationProvider = activeApplicationProvider ?? UnknownActiveApplicationProvider.Instance;
        if (_deviceService is not null)
        {
            _hapticBrowserRuntime = new RazerHapticBrowserModeRuntime(_deviceService);
            _hapticBrowserEvents = new ForegroundApplicationEvents(
                _activeApplicationProvider,
                () => _ = EvaluateHapticBrowserModesAsync(force: false, CancellationToken.None));
        }
        _softwareLightingOwner = new RazerHidSoftwareLightingOwner(
            CreateDeviceViewModel,
            message => _diagnosticLog.TryWrite("software-lighting", message));
        _mouseDockLighting = deviceService is null ? null : new RazerMouseDockLightingController(
            deviceService,
            () => CurrentConnections,
            message => diagnosticLog.TryWrite("mouse-dock", message));
        _privateKeyRuntime = new RazerMousePrivateKeyRuntime(
            message => diagnosticLog.TryWrite("mouse-private-key", message),
            modeStore: new FileDriverModeOwnershipStore(),
            isDeviceIoPaused: () => IsDeviceIoPaused);
        if (_deviceService is not null)
        {
            _deviceService.AnalogHosts.ResolveProfile = connection => RazerHidMappingProfileSnapshot.EffectiveKeyboard(
                GetDeviceProfileDefinition(connection), connection, _currentPowerSource());
            _deviceService.AnalogHosts.OnInput = (input, down, shift) => MouseHostInputHandler?.Invoke(input, down, shift) == true;
            _deviceService.KeypadMappingProfileResolver = connection =>
            {
                if (connection.UsesHostKeyboard) return RazerHostKeyboard.EffectiveMappings(GetDeviceProfileDefinition(connection), connection);
                var resolved = ProfileResolver.Resolve(
                    GetDeviceProfileDocument(connection),
                    connection.ToDescriptor(),
                    _currentPowerSource());
                if (RazerLegacyMouseMappingCatalog.Find(connection.Definition.ProductId) is not null)
                    return resolved.Viper.ButtonMappings ?? [];
                return resolved.Keyboard.ButtonMappings ?? [];
            };
            _deviceService.KeypadKeymapProfileResolver = connection =>
            {
                if (!RazerKeypadKeymapProfiles.SupportsKeymaps(connection.Definition.ProductId))
                    return null;
                var document = GetDeviceProfileDocument(connection);
                var descriptor = connection.ToDescriptor();
                var resolved = ProfileResolver.Resolve(document, descriptor, _currentPowerSource());
                var extras = ProfileResolver.ResolveDeviceExtras(document, descriptor, document.ActiveProfileName);
                return RazerKeypadKeymapProfiles.FromSettings(
                    resolved.Keyboard, extras, connection.Definition.ProductId);
            };
            _deviceService.KeypadKeymapsChanged += OnKeypadKeymapsChanged;
            _chromaFrameSink = new RazerHidChromaFrameSink(
                _deviceService,
                () => CurrentConnections,
                connection => IsLightingEnabled(connection) && MouseLightingSuspended?.Invoke(connection.InstanceId) != true,
                IsChromaOverrideEnabled,
                GetChromaFrameRateLimit,
                message => _diagnosticLog.TryWrite("chroma", message));
            _chromaFrameSink.OutputErrorChanged += UpdateChromaOutputError;
            ChromaOutputRetry = (instanceId, token) => _chromaFrameSink.RetryTargetAsync(instanceId, token);
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    internal event Action? ConnectionsChanged;

    internal Func<string, Func<Task>, CancellationToken, Task>? ChromaLightingSettingsApplier { get; set; }
    /// <summary>
    /// The Viper keeps its Product 184 mapping transport; every other device uses the
    /// shared RazerHid transport. A null result falls back to the shared transport.
    /// </summary>
    internal Func<RazerHidDeviceConnection, RazerHidMappingViewModel?>? MappingFactory { get; set; }
    internal Func<Func<ProfileDefinition>?, CancellationToken, Task<KeypadMacroBindingTransaction>>? KeypadMacroTransactionFactory { get; set; }
    internal Func<IReadOnlyList<(ushort ProductId, string InstanceId)>, CancellationToken, Task<bool>>? MigrateKeypadMacroTriggersAsync { get; set; }

    public ObservableCollection<RazerHidDeviceRowViewModel> Devices { get; } = new();
    public ObservableCollection<RazerHidKrakenDeviceRowViewModel> KrakenDevices { get; } = new();

    public RazerHidDeviceViewModel? SelectedDevice
    {
        get => _selectedDevice;
        private set
        {
            if (SetField(ref _selectedDevice, value))
            {
                OnPropertyChanged(nameof(CanScanHidCommands));
            }
        }
    }

    public bool CanScanHidCommands => SelectedDevice is { IsReady: true };

    public RazerHidKrakenViewModel? SelectedKraken
    {
        get => _selectedKraken;
        private set => SetField(ref _selectedKraken, value);
    }

    internal int ErrorCount
    {
        get
        {
            var count = Devices.Count(row => row.HasError);
            if (SelectedDevice is { HasError: true } selected &&
                !Devices.Any(row => StringComparer.OrdinalIgnoreCase.Equals(
                    row.Connection.InstanceId, selected.InstanceId) && row.HasError))
            {
                count++;
            }

            count += KrakenDevices.Count(row => !string.IsNullOrWhiteSpace(row.Error));
            if (SelectedKraken?.HasError == true &&
                !KrakenDevices.Any(row => StringComparer.OrdinalIgnoreCase.Equals(
                    row.Connection.InstanceId, SelectedKraken.InstanceId) &&
                    !string.IsNullOrWhiteSpace(row.Error)))
            {
                count++;
            }

            return count;
        }
    }

    internal RazerHidDeviceService? DeviceService => _deviceService;
    internal void InvalidateUnresolvedEndpointCache() => _deviceService?.InvalidateUnresolvedEndpointCache();
    internal bool InvalidateUnresolvedEndpointCacheIfNeeded() =>
        _deviceService?.InvalidateUnresolvedEndpointCacheIfNeeded() == true;
    internal void InvalidateKeyboardMappingReplay() => _deviceService?.InvalidateKeyboardMappingReplay();
    internal async Task<bool> RefreshLinkedDevicesAsync(CancellationToken cancellationToken)
    {
        if (IsDeviceIoPaused) return false;
        var now = DateTimeOffset.UtcNow;
        if (_deviceService is null || now - _lastLinkedRecoveryCheck < TimeSpan.FromSeconds(10))
            return false;
        _lastLinkedRecoveryCheck = now;
        return await _deviceService.HasReconnectedLinkedDeviceAsync(
            CurrentConnections, cancellationToken);
    }
    internal IReadOnlyList<RazerHidSpecialLightingConnection> KrakenConnections => _krakenConnections;

    internal IReadOnlyList<RazerHidDeviceConnection> CurrentConnections => _connectionSnapshot;
    internal RazerMouseDockLightingController? MouseDockLighting => _mouseDockLighting;
    internal RazerHidDeviceConnection? ResolveConnection(DeviceDescriptor descriptor) =>
        descriptor.Category == DeviceCategory.Mouse ? ResolveMouseConnection(CurrentConnections, descriptor) :
        CurrentConnections.FirstOrDefault(connection =>
            connection.Definition.ProductId == descriptor.ProductId &&
            connection.Definition.Category == descriptor.Category &&
            (descriptor.Id.Contains("/" + Uri.EscapeDataString(connection.InstanceId), StringComparison.OrdinalIgnoreCase) || StringComparer.OrdinalIgnoreCase.Equals(connection.DevicePath, descriptor.Id)));

    internal Task<bool> ApplyChromaFrameAsync(
        IReadOnlyList<RazerRgb> sourceFrame,
        CancellationToken cancellationToken = default) =>
        _chromaFrameSink?.ApplyAsync(sourceFrame, cancellationToken, waitForWrites: false) ??
        Task.FromResult(false);

    internal Task<bool> ApplyChromaFrameAsync(
        IReadOnlyList<RazerRgb> sourceFrame,
        int sourceRows,
        int sourceColumns,
        DeviceCategory category,
        CancellationToken cancellationToken = default) =>
        _chromaFrameSink?.ApplyAsync(sourceFrame, sourceRows, sourceColumns, category, cancellationToken, waitForWrites: false) ??
        Task.FromResult(false);

    internal void RefreshLocalization()
    {
        foreach (var row in Devices)
        {
            row.RefreshLocalization();
        }
        foreach (var row in KrakenDevices)
        {
            row.RefreshLocalization();
        }
        SelectedDevice?.RefreshLocalization();
        SelectedKraken?.RefreshLocalization();
    }

    internal async Task EvaluateHapticBrowserModesAsync(
        bool force,
        CancellationToken cancellationToken = default)
    {
        if (IsDeviceIoPaused || _deviceService is null || _hapticBrowserRuntime is null ||
            Volatile.Read(ref _hapticBrowserDisposed) != 0)
        {
            return;
        }

        // Foreground callbacks are fire-and-forget; serialize them and re-read the
        // current foreground after waiting so an older queued event cannot overwrite
        // the state for the window the user is actually looking at.
        await _hapticBrowserGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (Volatile.Read(ref _hapticBrowserDisposed) != 0)
            {
                return;
            }

            var foreground = _activeApplicationProvider.ExecutablePath;
            var power = _currentPowerSource();
            var targets = BuildHapticBrowserTargets(power);

            // Capture foreground history whenever a 00A7/00A8 is present so "add previous
            // app" works before the user enables the policy for the first time.
            if (targets.Length > 0)
            {
                _hapticBrowserEvents?.Start();
            }
            else
            {
                _hapticBrowserEvents?.Dispose();
            }

            if (!force && HapticBrowserStateMatches(foreground, power, targets))
            {
                return;
            }

            await _hapticBrowserRuntime.ApplyAsync(targets, foreground, cancellationToken)
                .ConfigureAwait(false);
            _lastHapticBrowserForeground = foreground;
            _lastHapticBrowserPower = power;
            _lastHapticBrowserTargets = targets
                .Select(target => new HapticBrowserModeTarget(
                    target.Connection, target.Settings.Clone()))
                .ToArray();
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            _diagnosticLog.TryWrite("haptic-browser",
                $"foreground policy failed: {exception.GetType().Name}: {exception.Message}");
        }
        finally
        {
            _hapticBrowserGate.Release();
        }
    }

    private HapticBrowserModeTarget[] BuildHapticBrowserTargets(PowerSourceKind power)
    {
        return _connectionSnapshot
            .Where(connection => connection.IsReady &&
                RazerHidDeviceService.SupportsHapticCurve(connection.Definition.ProductId) &&
                connection.Capabilities.Contains(RazerHidBackendCapability.HapticBrowserModeRead) &&
                connection.Capabilities.Contains(RazerHidBackendCapability.HapticBrowserModeWrite))
            .Select(connection =>
            {
                var resolved = ProfileResolver.Resolve(
                    GetDeviceProfileDocument(connection),
                    connection.ToDescriptor(),
                    power);
                return new HapticBrowserModeTarget(
                    connection,
                    resolved.Viper.HapticBrowserMode?.Clone() ?? new MouseHapticBrowserModeProfile());
            })
            .ToArray();
    }

    private bool HapticBrowserStateMatches(
        string? foreground,
        PowerSourceKind power,
        IReadOnlyList<HapticBrowserModeTarget> targets)
    {
        if (_lastHapticBrowserPower != power ||
            !StringComparer.OrdinalIgnoreCase.Equals(foreground, _lastHapticBrowserForeground) ||
            _lastHapticBrowserTargets.Length != targets.Count)
        {
            return false;
        }

        for (var index = 0; index < targets.Count; index++)
        {
            var previous = _lastHapticBrowserTargets[index];
            var current = targets[index];
            if (!ReferenceEquals(previous.Connection, current.Connection) ||
                previous.Settings.Enabled != current.Settings.Enabled ||
                previous.Settings.HighResolutionScrolling != current.Settings.HighResolutionScrolling ||
                !previous.Settings.ApplicationPaths.SequenceEqual(
                    current.Settings.ApplicationPaths, StringComparer.OrdinalIgnoreCase))
            {
                return false;
            }
        }

        return true;
    }

    internal async Task RefreshAsync(CancellationToken cancellationToken)
    {
        if (IsDeviceIoPaused) return;
        if (_deviceService is not null)
        {
            var connections = (await _deviceService.DiscoverAsync(cancellationToken))
                .OrderBy(connection => DeviceUiCatalog.DeviceCategoryOrder(connection.Definition.Category))
                .ThenBy(connection => connection.Definition.DisplayName, StringComparer.OrdinalIgnoreCase)
                .ToArray();
            await ReadMouseSerialsAsync(_deviceService, connections, cancellationToken);
            _connectionSnapshot = connections = Reconcile(_connectionSnapshot, connections, _getMachineSettings(), out var changed);
            await _softwareLightingOwner.PruneAsync(connections, cancellationToken);
            if (changed && !await _saveMachineSettingsAsync(cancellationToken))
                _setDeviceOperationError(AppStrings.FormatText("ProfileSaveError", "mouse identity"));
            _mouseDockLighting?.UpdateConnections();
            await SyncCommandDialConnectionsAsync(connections, cancellationToken)
                .ConfigureAwait(true);
            var operational = connections.Where(connection => !RazerPeripheralFirmwareMaintenance.IsMaintained(
                connection.Definition.ProductId, connection.InstanceId)).ToArray();
            // Arm private-key input before restoring a connected mouse's driver mode.
            ConnectionsChanged?.Invoke();
            await RestoreCalibrationsAsync(operational, cancellationToken).ConfigureAwait(true);
            await MigrateProfileInstanceKeysAsync(connections, cancellationToken).ConfigureAwait(true);
            if (MigrateKeypadMacroTriggersAsync is { } migrateKeypadMacros &&
                !await migrateKeypadMacros(operational.Where(connection => connection.IsReady &&
                    RazerKeypadInputCatalog.UsesHostMapping(connection.Definition.ProductId))
                    .Select(connection => (connection.Definition.ProductId, connection.InstanceId)).ToArray(), cancellationToken).ConfigureAwait(true))
            {
                _setDeviceOperationError(AppStrings.Text("MacroSaveFailed"));
            }
            await RestoreDeviceModesAsync(operational, cancellationToken);
            await _deviceService.AnalogHosts.SyncAsync(operational, cancellationToken);
            await _deviceService.SyncKeypadMappingsAsync(operational, cancellationToken).ConfigureAwait(true);
            await RestoreAnalogJoystickModesAsync(operational, cancellationToken);
            await SyncPrivateKeyDriverModeAsync(cancellationToken);
            // Rebuild bound collections before lighting writes so a slow device
            // cannot hide the other device rows during startup or refresh.
            if (Devices.Count != connections.Length ||
                !Devices.Zip(connections)
                    .All(pair => ConnectionMatches(pair.First.Connection, pair.Second)))
            {
                var selectedInstanceId = SelectedDevice?.InstanceId;
                var rows = connections.Select(connection =>
                    Devices.FirstOrDefault(row => ConnectionMatches(row.Connection, connection)) ??
                    new RazerHidDeviceRowViewModel(
                    connection, Devices.FirstOrDefault(row => StringComparer.OrdinalIgnoreCase.Equals(
                        row.Connection.InstanceId, connection.InstanceId)))).ToArray();
                Devices.Clear();
                foreach (var row in rows) Devices.Add(row);
                var selectedRow = Devices.FirstOrDefault(row =>
                    StringComparer.OrdinalIgnoreCase.Equals(row.Connection.InstanceId, selectedInstanceId));
                if (selectedRow is null)
                {
                    if (SelectedDevice is { } removed)
                    {
                        _selectionCancellation?.Cancel();
                        SelectedDevice = null;
                        await removed.DisposeAsync();
                    }
                }
                else if (SelectedDevice is { } unchangedDevice &&
                    ConnectionMatches(unchangedDevice.Connection, selectedRow.Connection))
                {
                    // Another device changing must not re-enter this keyboard's mapping mode.
                    unchangedDevice.ClearRequiresRescan();
                    selectedRow.AttachDetail(unchangedDevice);
                }
                else
                {
                    await SelectDeviceAsync(selectedRow, cancellationToken, forceReload: true);
                }
            }
            else if (SelectedDevice is { } selectedDevice)
            {
                // A device paused after a transport drop stays paused across rescans,
                // because every read path returns early while the flag is set. Clear it
                // so the rescan the user just asked for can actually recover.
                selectedDevice.ClearRequiresRescan();
            }
            SyncMouseDockBatteries();
            await RestoreInitialLightingAsync(
                operational, cancellationToken, powerSource: _currentPowerSource()).ConfigureAwait(true);
        }

        await SyncKeyboardAudioMuteRuntimesAsync(_connectionSnapshot, cancellationToken)
            .ConfigureAwait(true);

        if (_specialLightingService is not null)
        {
            var connections = await _specialLightingService.DiscoverAsync(cancellationToken);
            CacheArgb(connections);
            var previousKrakenConnections = _krakenConnections;
            _krakenConnections = connections.Where(connection =>
                    connection.Kind is RazerHidSpecialLightingKind.Kraken37 or
                        RazerHidSpecialLightingKind.KrakenV4 or
                        RazerHidSpecialLightingKind.KrystalT2 or
                        RazerHidSpecialLightingKind.Protocol40Chroma)
                .OrderBy(connection => connection.DisplayName, StringComparer.OrdinalIgnoreCase)
                .ToArray();
            foreach (var removed in previousKrakenConnections.Where(previous =>
                !_krakenConnections.Any(current =>
                    StringComparer.OrdinalIgnoreCase.Equals(current.InstanceId, previous.InstanceId))))
            {
                await _specialLightingService.ResetSessionAsync(
                    removed.DevicePath, cancellationToken);
            }
            // Headsets that already own an audio page get the lighting card there, so a
            // second lighting-only row for the same headset would be a duplicate.
            var krakenConnections = _krakenConnections
                .Where(connection => !connection.IsMergedIntoAudioPage)
                .ToArray();
            if (KrakenDevices.Count != krakenConnections.Length ||
                !KrakenDevices.Zip(krakenConnections)
                    .All(pair => KrakenConnectionMatches(pair.First.Connection, pair.Second)))
            {
                var selectedKrakenId = SelectedKraken?.InstanceId;
                KrakenDevices.Clear();
                foreach (var connection in krakenConnections) KrakenDevices.Add(new RazerHidKrakenDeviceRowViewModel(connection));
                var selectedKraken = KrakenDevices.FirstOrDefault(row =>
                    StringComparer.OrdinalIgnoreCase.Equals(row.Connection.InstanceId, selectedKrakenId));
                SelectedKraken = selectedKraken is null
                    ? null
                    : new(_specialLightingService, selectedKraken.Connection, _getProfile, _saveProfileAsync);
                if (SelectedKraken is { } kraken)
                    await kraken.LoadSerialAsync(cancellationToken);
            }
        }

        SelectedDevice?.RefreshDpiMatcherSources();
        NotifyDeviceOverview();
    }

    internal async Task RefreshSelectedStateAsync(CancellationToken cancellationToken)
    {
        if (!IsDeviceIoPaused && _deviceService is not null && !await _soundbars.RestoreAsync(_deviceService, CurrentConnections,
            _getMachineSettings(), IsDeviceExcluded, cancellationToken)) ReportOperationError(AppStrings.Text("LeviathanWriteFailed"));
        if (IsDeviceIoPaused || SelectedDevice is not { } selectedDevice || RazerPeripheralFirmwareMaintenance.IsMaintained(
            selectedDevice.Connection.Definition.ProductId, selectedDevice.InstanceId)) return;
        if (!_selectionVisible) { selectedDevice.RefreshOnResume = true; return; }
        using var refresh = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken,
            _selectionCancellation?.Token ?? default);
        try { await selectedDevice.RefreshCardStateAsync(refresh.Token); }
        catch (OperationCanceledException) when (refresh.IsCancellationRequested && !cancellationToken.IsCancellationRequested) { }
    }

    public async Task SelectDeviceAsync(RazerHidDeviceRowViewModel row,
        CancellationToken cancellationToken = default, bool forceReload = false)
    {
        if (_deviceService is null || row.Connection.IsDisconnected) return;
        var previous = SelectedDevice;
        var tracked = Devices.Contains(row);
        bool Stale() => row.Connection.IsDisconnected || tracked && !Devices.Contains(row);
        // Serialize ownership of the lighting pump, never a device read.
        await _selectionGate.WaitAsync(cancellationToken);
        try
        {
            if (Stale() || forceReload && !ReferenceEquals(previous, SelectedDevice)) return;
            var selected = SelectedDevice;
            if (forceReload || selected is null || !ConnectionMatches(selected.Connection, row.Connection))
            {
                await ReleaseSelectedDeviceAsync();
                cancellationToken.ThrowIfCancellationRequested();
                if (Stale()) return;
                selected = await _softwareLightingOwner.TakeAsync(row.Connection);
                cancellationToken.ThrowIfCancellationRequested();
                if (Stale()) return;
                selected ??= CreateDeviceViewModel(row.Connection);
                selected.BeginSelection();
            }
            row.AttachDetail(selected);
            SelectedKraken = null;
            SelectedDevice = selected;
            selected.RefreshDpiMatcherSources();
            SetSelectionVisible(_selectionVisible, cancellationToken);
            NotifyDeviceOverview();
        }
        finally { _selectionGate.Release(); }
    }

    private async Task ReleaseSelectedDeviceAsync()
    {
        _selectionCancellation?.Cancel();
        if (SelectedDevice is not { } previous) return;
        SelectedDevice = null;
        if (!await _softwareLightingOwner.RetainIfRunningAsync(previous, _connectionSnapshot))
            await previous.DisposeAsync();
    }

    internal void SetSelectionVisible(bool visible, CancellationToken lifetime)
    {
        _selectionVisible = visible;
        if (!visible) { _selectionCancellation?.Cancel(); return; }
        if (IsDeviceIoPaused || SelectedDevice is not { IsReady: true } selected ||
            _selectionCancellation is { IsCancellationRequested: false }) return;
        _selectionCancellation?.Dispose();
        _selectionCancellation = CancellationTokenSource.CreateLinkedTokenSource(lifetime);
        selected.SelectionRead = ReadSelectionAsync(selected, _selectionCancellation.Token);
    }

    private async Task ReadSelectionAsync(RazerHidDeviceViewModel selected, CancellationToken token)
    {
        try
        {
            await selected.SelectionRead;
            await selected.LoadSelectionAsync(token);
            if (!token.IsCancellationRequested && ReferenceEquals(selected, SelectedDevice)) NotifyDeviceOverview();
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception error)
        {
            _diagnosticLog.TryWrite("razer-hid", $"Device selection failed: {error}");
            if (!token.IsCancellationRequested && ReferenceEquals(selected, SelectedDevice)) ReportOperationError(error.Message);
        }
    }

    public async Task SelectKrakenAsync(RazerHidKrakenDeviceRowViewModel row,
        CancellationToken token = default, CancellationToken? initializationToken = null)
    {
        if (_specialLightingService is null) return;
        RazerHidKrakenViewModel selected;
        await _selectionGate.WaitAsync(token);
        try
        {
            await ReleaseSelectedDeviceAsync();
            token.ThrowIfCancellationRequested();
            if (!KrakenDevices.Contains(row)) return;
            SelectedKraken = selected = new(_specialLightingService, row.Connection, _getProfile, _saveProfileAsync);
        }
        finally { _selectionGate.Release(); }
        // Serial discovery also replays the saved profile; leaving the page only cancels selection.
        await selected.LoadSerialAsync(initializationToken ?? token);
    }

    internal async Task RefreshKrakenThxAsync(RazerHidKrakenViewModel device, CancellationToken lifetime)
    {
        try { await device.RefreshThxAsync(lifetime); }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
        catch (Exception error) { _diagnosticLog.TryWrite("kraken", $"THX refresh failed: {error}"); }
    }

    [NotProfileScoped]
    internal async Task ApplyKrakenProfilesAsync(
        PowerSourceKind powerSource,
        CancellationToken cancellationToken)
    {
        if (_specialLightingService is null) return;
        foreach (var row in KrakenDevices.ToArray())
        {
            try
            {
                var viewModel = new RazerHidKrakenViewModel(
                    _specialLightingService, row.Connection, _getProfile, _saveProfileAsync);
                await viewModel.LoadSerialAsync(cancellationToken, powerSource);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception exception)
            {
                _diagnosticLog.TryWrite("kraken", $"profile replay failed: {exception.Message}");
            }
        }
    }

    /// <summary>
    /// Scans the selected RazerHid device, so a model the catalog does not describe
    /// can be mapped without touching another connected device.
    /// </summary>
    internal async Task<string> ScanSelectedDeviceAsync(CancellationToken cancellationToken = default)
    {
        if (_deviceService is null)
        {
            throw new InvalidOperationException("RazerHid support is unavailable in this build.");
        }

        // Discovery is event driven, so the list can still be empty right after a wake.
        await _refreshDevicesAsync(cancellationToken).ConfigureAwait(false);
        var connection = SelectedDevice?.Connection;
        if (connection is null || !connection.IsReady)
        {
            throw new InvalidOperationException("No RazerHid device is selected.");
        }

        var scan = await _deviceService
            .ScanCommandSpaceAsync(connection, cancellationToken).ConfigureAwait(false);
        var directory = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
            "OpenSynapse");
        Directory.CreateDirectory(directory);
        var path = Path.Combine(
            directory,
            $"hid-scan-{connection.Definition.ProductId:X4}-{DateTime.Now:yyyyMMdd-HHmmss}.txt");
        await File.WriteAllTextAsync(path, scan, cancellationToken).ConfigureAwait(false);
        return path;
    }

    internal Task PrepareStudioLightingAsync(string instanceId) =>
        RunOnDispatcherAsync(async () =>
        {
            var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { instanceId };
            if (SelectedDevice is { } selected && ids.Contains(selected.InstanceId))
                await selected.StopLightingRuntimeAsync(CancellationToken.None, restore: false);
            await _softwareLightingOwner.StopAllAsync(CancellationToken.None, restore: false, instanceIds: ids);
            if (_lightingShutdown || LightingHardwareControlPolicy.IsDisabled ||
                _deviceService is null ||
                CurrentConnections.FirstOrDefault(connection =>
                    connection.IsReady && ids.Contains(connection.InstanceId)) is not { } connection) return;
            await RestoreStudioHardwareLightingAsync(connection);
        });

    internal void RearmSoftwareLighting()
    {
        _softwareLightingOwner.RearmSoftwareLighting();
        SelectedDevice?.RearmSoftwareLighting();
    }

    /// <summary>
    /// A device-page software effect can outlive the selected row. Background
    /// profile restores must not mistake that live pump for an unapplied profile.
    /// </summary>
    internal bool HasRunningSoftwareLighting =>
        _softwareLightingOwner.HasAnyRunning ||
        SelectedDevice?.HasRunningSoftwareLighting == true;

    internal async Task SuspendLightingForChromaAsync()
    {
        if (LightingHardwareControlPolicy.IsDisabled)
        {
            return;
        }
        if (_mouseDockLighting is not null)
            await _mouseDockLighting.SuspendAsync(null).ConfigureAwait(false);
        if (SelectedDevice is { } selected)
            await selected.StopLightingRuntimeAsync(CancellationToken.None, restore: false);
        await _softwareLightingOwner.StopAllAsync(CancellationToken.None, restore: false);
    }

    /// <summary>Application-rule takeover stops only the devices that rule targets.</summary>
    internal Task SuspendLightingForRulesAsync(IReadOnlyCollection<string> instanceIds) =>
        RunOnDispatcherAsync(async () =>
        {
            if (LightingHardwareControlPolicy.IsDisabled)
            {
                return;
            }
            var ids = new HashSet<string>(instanceIds, StringComparer.OrdinalIgnoreCase);
            if (ids.Count == 0) return;
            if (_mouseDockLighting is not null)
                await _mouseDockLighting.SuspendAsync(ids).ConfigureAwait(false);
            if (SelectedDevice is { } selected && ids.Contains(selected.InstanceId))
                await selected.StopLightingRuntimeAsync(CancellationToken.None, restore: false);
            await _softwareLightingOwner.StopAllAsync(
                CancellationToken.None, restore: false, instanceIds: ids);
        });

    internal async Task RestoreLightingAfterExternalAsync(
        CancellationToken cancellationToken = default,
        IReadOnlyCollection<string>? instanceIds = null)
    {
        if (LightingHardwareControlPolicy.IsDisabled)
        {
            return;
        }
        if (!_displayLightingAvailable) return;
        var targets = instanceIds?.ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (targets is { Count: 0 }) return;
        if (_deviceService is null)
        {
            if (targets is not null)
                throw new InvalidOperationException("The HID lighting service is unavailable.");
            return;
        }

        var connections = CurrentConnections
            .Where(connection => targets is null || targets.Contains(connection.InstanceId)).ToArray();
        if (targets is not null && targets.Any(id => !connections.Any(connection =>
                connection.IsReady && StringComparer.OrdinalIgnoreCase.Equals(connection.InstanceId, id))))
        {
            throw new InvalidOperationException("A requested HID lighting instance is offline or unavailable.");
        }
        var selected = SelectedDevice is { } device &&
            (targets is null || targets.Contains(device.InstanceId)) ? device : null;
        var failed = await _softwareLightingOwner.RestoreAsync(
            connections, selected, cancellationToken, targets,
            requireRestore: targets is not null).ConfigureAwait(false);
        foreach (var instanceId in failed)
        {
            _diagnosticLog.TryWrite(
                "chroma", $"lighting restore after external source failed for {instanceId}.");
        }
        if (targets is not null && failed.Count > 0)
            throw new InvalidOperationException($"HID lighting restore failed for {string.Join(", ", failed)}.");
    }

    /// <summary>A Chroma session ended; hand back the keyboards it left on custom frames.</summary>
    internal Task RestoreChromaFrameSinkAsync(CancellationToken cancellationToken = default, bool restoreLighting = true) =>
        LightingHardwareControlPolicy.IsDisabled
            ? Task.CompletedTask
            : _chromaFrameSink?.RestoreAsync(cancellationToken, restoreLighting) ?? Task.CompletedTask;

    /// <summary>Session-end HID writes run on a worker with a bounded wait, never delaying shutdown indefinitely.</summary>
    internal void TurnOffLightingForShutdown(TimeSpan timeout)
    {
        if (LightingHardwareControlPolicy.IsDisabled || _deviceService is null)
        {
            return;
        }

        _lightingShutdown = true;
        _displayLightingAvailable = false;
        var connections = CurrentConnections;
        var selected = SelectedDevice;
        var cancellation = new CancellationTokenSource(timeout);
        var task = Task.Run(() => TurnOffLightingForShutdownAsync(
            connections, selected, cancellation.Token));
        try
        {
            if (!task.Wait(timeout))
            {
                cancellation.Cancel();
                _diagnosticLog.TryWrite(
                    "lighting-shutdown",
                    $"timed out after {timeout.TotalSeconds:0.#}s.");
            }
        }
        catch (AggregateException exception)
        {
            _diagnosticLog.TryWrite(
                "lighting-shutdown",
                $"failed: {exception.GetBaseException().Message}");
        }
        finally
        {
            if (task.IsCompleted) cancellation.Dispose();
            else _ = task.ContinueWith(
                _ => cancellation.Dispose(),
                CancellationToken.None,
                TaskContinuationOptions.ExecuteSynchronously,
                TaskScheduler.Default);
        }
    }

    private async Task TurnOffLightingForShutdownAsync(
        IReadOnlyList<RazerHidDeviceConnection> connections,
        RazerHidDeviceViewModel? selected,
        CancellationToken cancellationToken)
    {
        var readyConnections = connections
            .Where(connection => connection.IsReady &&
                connection.Definition.Category != DeviceCategory.Laptop)
            .OrderBy(connection => connection.Definition.ProductId == 0x00A4 ? 0 : 1)
            .ToArray();
        var turnedOff = 0;
        try
        {
            await Task.WhenAll(RunShutdownStepAsync(
                "mouse dock lighting suspend",
                TimeSpan.FromMilliseconds(350),
                token => _mouseDockLighting?.SuspendAsync(null, token) ?? Task.CompletedTask, cancellationToken),
            RunShutdownStepAsync(
                "Studio lighting stop", TimeSpan.FromMilliseconds(700),
                token => StopStudioLightingForShutdownAsync?.Invoke(token) ?? Task.CompletedTask, cancellationToken),
            RunShutdownStepAsync(
                "Chroma lighting stop", TimeSpan.FromMilliseconds(700),
                token => RestoreChromaFrameSinkAsync(token, restoreLighting: false), cancellationToken),
            RunShutdownStepAsync(
                "software lighting stop",
                TimeSpan.FromMilliseconds(700),
                token => _softwareLightingOwner.StopAllAsync(token, restore: false),
                cancellationToken)).ConfigureAwait(false);
            if (selected is not null)
            {
                await RunShutdownStepAsync(
                    "selected lighting stop",
                    TimeSpan.FromMilliseconds(300),
                    token => selected.StopLightingRuntimeAsync(token, restore: false),
                    cancellationToken).ConfigureAwait(false);
            }

            var service = _deviceService;
            if (service is null) return;

            foreach (var connection in readyConnections)
            {
                foreach (var (zone, capabilities) in connection.LightingZones)
                {
                    if (cancellationToken.IsCancellationRequested) break;
                    using var zoneTimeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                    zoneTimeout.CancelAfter(TimeSpan.FromMilliseconds(400));
                    try
                    {
                        if (capabilities.CanWriteState)
                        {
                            await service.SetLedStateAsync(
                                connection,
                                connection.Definition.DefaultStorage,
                                zone,
                                false,
                                zoneTimeout.Token).ConfigureAwait(false);
                            turnedOff++;
                        }
                        else if (capabilities.LightingEffects.Contains(RazerHidLightingEffect.Off))
                        {
                            await service.SetLightingAsync(
                                connection,
                                new RazerHidLightingSettings(RazerHidLightingEffect.Off, Zone: zone),
                                zoneTimeout.Token).ConfigureAwait(false);
                            turnedOff++;
                        }
                    }
                    catch (OperationCanceledException) when (zoneTimeout.IsCancellationRequested)
                    {
                        _diagnosticLog.TryWrite(
                            "lighting-shutdown",
                            $"1532:{connection.Definition.ProductId:X4} {zone}: timed out.");
                    }
                    catch (Exception exception)
                    {
                        _diagnosticLog.TryWrite(
                            "lighting-shutdown",
                            $"1532:{connection.Definition.ProductId:X4} {zone}: {exception.Message}");
                    }
                }
            }
        }
        finally
        {
            _diagnosticLog.TryWrite(
                "lighting-shutdown",
                $"off requests sent for {turnedOff} zone(s) across {readyConnections.Length} ready device(s).");
        }
    }

    private async Task RunShutdownStepAsync(
        string label,
        TimeSpan timeout,
        Func<CancellationToken, Task> step,
        CancellationToken cancellationToken)
    {
        if (cancellationToken.IsCancellationRequested) return;
        using var stepTimeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        stepTimeout.CancelAfter(timeout);
        try
        {
            await step(stepTimeout.Token).WaitAsync(stepTimeout.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (stepTimeout.IsCancellationRequested)
        {
            _diagnosticLog.TryWrite("lighting-shutdown", $"{label} timed out.");
        }
        catch (Exception exception)
        {
            _diagnosticLog.TryWrite("lighting-shutdown", $"{label} failed: {exception.Message}");
        }
    }

    internal RazerHidKrakenViewModel? CreateKrakenLighting(RazerHeadsetAudioConnection connection)
    {
        if (_specialLightingService is null) return null;
        return FindKrakenConnection(connection) is { } kraken
            ? new RazerHidKrakenViewModel(
                _specialLightingService,
                kraken,
                _getProfile,
                _saveProfileAsync)
            : null;
    }

    internal RazerHidSpecialLightingConnection? FindKrakenConnection(RazerHeadsetAudioConnection connection) =>
        _krakenConnections.FirstOrDefault(item => item.MatchesAudioConnection(connection));

    internal Task ResetSpecialLightingSessionAsync(
        string? devicePath,
        CancellationToken cancellationToken = default) =>
        _specialLightingService?.ResetSessionAsync(devicePath, cancellationToken) ??
        Task.CompletedTask;

    public async ValueTask DisposeAsync()
    {
        _selectionCancellation?.Cancel();
        _selectionCancellation?.Dispose();
        _selectionCancellation = null; // Unloaded can stop polling again after the window has closed.
        await DisposeCommandDialHostAsync().ConfigureAwait(false);
        if (SelectedDevice is { } calibrationDevice)
            await calibrationDevice.CancelSurfaceCalibrationAsync().ConfigureAwait(false);
        await _privateKeyRuntime.ResetAsync().ConfigureAwait(false);
        await DisposeKeyboardAudioMuteRuntimesAsync().ConfigureAwait(false);
        foreach (var session in _mouseHostSessions.Values)
        {
            try { await session.DisposeAsync().ConfigureAwait(false); }
            catch (Exception exception)
            {
                _diagnosticLog.TryWrite("mouse-host-mapping", $"shutdown failed: {exception.Message}");
            }
        }
        _mouseHostSessions.Clear();
        if (_deviceService is not null)
        {
            await _deviceService.StopKeypadMappingsAsync().ConfigureAwait(false);
            _deviceService.KeypadMappingProfileResolver = null;
            _deviceService.KeypadKeymapProfileResolver = null;
            _deviceService.KeypadKeymapsChanged -= OnKeypadKeymapsChanged;
        }
        if (_mouseDockLighting is not null)
            await _mouseDockLighting.DisposeAsync().ConfigureAwait(false);
        if (_hapticBrowserRuntime is not null)
        {
            Volatile.Write(ref _hapticBrowserDisposed, 1);
            _hapticBrowserEvents?.Dispose();
            await _hapticBrowserGate.WaitAsync().ConfigureAwait(false);
            try
            {
                var targets = CurrentConnections
                    .Where(connection => connection.IsReady &&
                        RazerHidDeviceService.SupportsHapticCurve(connection.Definition.ProductId) &&
                        connection.Capabilities.Contains(RazerHidBackendCapability.HapticBrowserModeWrite))
                    .Select(connection => new HapticBrowserModeTarget(
                        connection, new MouseHapticBrowserModeProfile()))
                    .ToArray();
                await _hapticBrowserRuntime.RestoreAsync(targets).ConfigureAwait(false);
            }
            finally
            {
                _hapticBrowserGate.Release();
            }
            _hapticBrowserRuntime.Dispose();
        }
        _hapticBrowserEvents?.Dispose();
        await _softwareLightingOwner.DisposeAsync().ConfigureAwait(false);
        if (SelectedDevice is { AnalogJoystickActive: true } joystickDevice)
        {
            try
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
                await joystickDevice.DisableAnalogJoystickOnExitAsync(timeout.Token)
                    .ConfigureAwait(false);
            }
            catch (Exception exception)
            {
                _diagnosticLog.TryWrite("analog-joystick",
                    $"shutdown restore failed: {exception.GetType().Name}: {exception.Message}");
            }
        }
        if (SelectedDevice is { } device)
        {
            await device.DisposeAsync().ConfigureAwait(false);
            SelectedDevice = null;
        }
        SelectedKraken = null;
        _matrixLayoutLoader.Dispose();
    }

    /// <summary>
    /// Replays an unclaimed private key while the host owns its native action.
    /// </summary>
    internal async Task HandleUnhandledRazerKeyAsync(MacroInput input, bool hyperShift)
    {
        if (IsDeviceIoPaused) return;
        if (input.Kind != MacroInputKind.RazerKey ||
            input.DeviceId is not (> 0 and <= 0xFFFF) ||
            RazerLegacyMouseMappingCatalog.Find((ushort)input.DeviceId) is not null)
        {
            return;
        }

        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            if (RazerPrivateKeyCatalog.IsProfileSwitch((ushort)input.DeviceId, input.RazerKeyCode))
            {
                if (_deviceService is null) return;
                var connection = RazerHidDeviceService.ResolveProfileButtonConnection(CurrentConnections, input);
                if (connection is null)
                {
                    _diagnosticLog.TryWrite("mouse-private-key",
                        $"profile-button device={input.DeviceId:X4} instance={input.InstanceId}: no unique connected mouse");
                    return;
                }
                if (await _deviceService.HandleProfileButtonAsync(connection, (byte)input.RazerKeyCode,
                        hyperShift, timeout.Token).ConfigureAwait(false) is not null)
                {
                    await RunOnDispatcherAsync(async () =>
                    {
                        var detail = Devices.FirstOrDefault(row =>
                            StringComparer.OrdinalIgnoreCase.Equals(row.Connection.InstanceId, connection.InstanceId))?.Detail;
                        if (detail is not null)
                            await detail.RefreshActiveOnboardProfileAsync(force: true);
                    }).ConfigureAwait(false);
                }
                return;
            }
            if (input.RazerKeyCode is not (32 or 33 or 82)) return;
            await _privateKeyRuntime
                .HandleAsync((ushort)input.DeviceId, (byte)input.RazerKeyCode, timeout.Token)
                .ConfigureAwait(false);
        }
        catch (Exception exception) when (
            exception is OperationCanceledException or Win32Exception or IOException or
                InvalidOperationException or NotSupportedException)
        {
            _diagnosticLog.TryWrite(
                "mouse-private-key",
                $"default action for key 0x{input.RazerKeyCode:X2} failed: {exception.Message}");
            if (RazerPrivateKeyCatalog.IsProfileSwitch((ushort)input.DeviceId, input.RazerKeyCode))
                ReportOperationError(AppStrings.Text("RazerHidOnboardProfileFailed"));
        }
    }

    private async Task RestoreDeviceModesAsync(
        IReadOnlyList<RazerHidDeviceConnection> connections,
        CancellationToken cancellationToken)
    {
        if (_deviceService is null) return;
        PruneDriverModeChecked(connections);

        foreach (var connection in connections)
        {
            var pid = connection.Definition.ProductId;
            var category = connection.Definition.Category;
            if (!connection.IsReady || _driverModeChecked.ContainsKey(connection.InstanceId) ||
                RazerLegacyMouseMappingCatalog.Find(pid) is not null ||
                // A rescan must not end an active analog input session.
                pid == RazerKeypadInputCatalog.ProductId || _deviceService.AnalogHosts.Active(connection) is not null ||
                category is not (DeviceCategory.Mouse or DeviceCategory.Keyboard or DeviceCategory.Gamepad) ||
                category == DeviceCategory.Mouse && !connection.Capabilities.Contains(RazerHidBackendCapability.DeviceModeWrite))
                continue;

            try
            {
                if (category == DeviceCategory.Mouse)
                    await _deviceService.EnsureDriverModeAsync(connection, cancellationToken).ConfigureAwait(false);
                else
                    await _deviceService.EnsureNormalModeAsync(connection, cancellationToken).ConfigureAwait(false);
                _driverModeChecked.TryAdd(connection.InstanceId, 0);
            }
            catch (Exception exception) when (
                exception is NotSupportedException or InvalidOperationException or
                System.ComponentModel.Win32Exception or System.IO.IOException or
                System.IO.InvalidDataException or
                RazerCommandRejectedException or RazerDeviceTimeoutException)
            {
                _diagnosticLog.TryWrite("razer-driver-mode",
                    $"1532:{connection.Definition.ProductId:X4} restore failed: {exception.Message}");
                ReportOperationError(AppStrings.FormatText("RazerHidDriverModeRestoreFailed",
                    connection.Definition.DisplayName, exception.Message));
            }
        }
    }

    internal bool IsLightingEnabled(RazerHidDeviceConnection connection) =>
        !_lightingShutdown && (GetDeviceSettings(connection).LightingEnabled ?? true);

    internal bool IsChromaOverrideEnabled(RazerHidDeviceConnection connection) =>
        GetDeviceSettings(connection).ChromaOverrideEnabled ?? true;

    private async Task<bool> SaveLightingSettingsAsync(
        RazerHidDeviceConnection connection,
        bool lightingEnabled,
        bool chromaOverrideEnabled,
        CancellationToken cancellationToken)
    {
        var active = GetDeviceProfileDefinition(connection);
        var key = ProfileResolver.GetDeviceKey(connection.ToDescriptor());
        if (ProfileDeviceBindings.IsExcluded(active, key))
        {
            return false;
        }
        if (!active.Devices.TryGetValue(key, out var settings))
        {
            settings = new DeviceProfileSettings();
            active.Devices[key] = settings;
        }

        var previousLightingEnabled = settings.LightingEnabled;
        var previousChromaOverrideEnabled = settings.ChromaOverrideEnabled;
        settings.LightingEnabled = lightingEnabled;
        settings.ChromaOverrideEnabled = chromaOverrideEnabled;
        var saved = false;
        try
        {
            saved = await _saveProfileAsync(cancellationToken);
            return saved;
        }
        finally
        {
            if (!saved)
            {
                settings.LightingEnabled = previousLightingEnabled;
                settings.ChromaOverrideEnabled = previousChromaOverrideEnabled;
            }
        }
    }

    private DeviceProfileSettings GetDeviceSettings(RazerHidDeviceConnection connection) =>
        GetDeviceProfileDefinition(connection).Devices.GetValueOrDefault(ProfileResolver.GetDeviceKey(connection.ToDescriptor()))
            ?? new DeviceProfileSettings();

    private static LightingProfile CloneLightingProfile(LightingProfile profile) => new()
    {
        Effect = profile.Effect,
        Parameters = new Dictionary<string, string>(profile.Parameters, StringComparer.OrdinalIgnoreCase),
    };

    private static bool KrakenConnectionMatches(
        RazerHidSpecialLightingConnection previous,
        RazerHidSpecialLightingConnection current) =>
        StringComparer.OrdinalIgnoreCase.Equals(previous.InstanceId, current.InstanceId) &&
        StringComparer.OrdinalIgnoreCase.Equals(previous.DevicePath, current.DevicePath) &&
        StringComparer.Ordinal.Equals(previous.Error, current.Error);

    private void NotifyDeviceOverview() => DispatchDeviceUpdate(_refreshDeviceOverview);
    private void ReportOperationError(string message) => DispatchDeviceUpdate(() => _setDeviceOperationError(message));

    private void DispatchDeviceUpdate(Action update)
    {
        if (_dispatcherQueue is { HasThreadAccess: false } dispatcher)
            dispatcher.TryEnqueue(() => update());
        else update();
    }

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

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null)
    {
        if (_dispatcherQueue is { HasThreadAccess: false } dispatcher)
        {
            dispatcher.TryEnqueue(() => PropertyChanged?.Invoke(
                this, new PropertyChangedEventArgs(propertyName)));
            return;
        }

        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
    }
}
