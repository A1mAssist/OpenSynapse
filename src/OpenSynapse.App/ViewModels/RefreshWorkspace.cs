using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using OpenSynapse.Core.Devices;
using OpenSynapse.Core.Diagnostics;
using OpenSynapse.Core.Profiles;
using OpenSynapse.Core.Sensors;
using OpenSynapse.Windows.Devices;
using OpenSynapse.App.Runtime;
using OpenSynapse.Windows.Lighting;
using OpenSynapse.Windows.Protocols;
using static OpenSynapse.App.ViewModels.DeviceUiCatalog;

namespace OpenSynapse.App.ViewModels;

public sealed partial class RefreshWorkspace : INotifyPropertyChanged
{
    private readonly IDeviceDiscovery _discovery;
    private readonly IRazerDeviceTelemetryReader _deviceTelemetryReader;
    private readonly ProfileStore _profileStore;
    private readonly IPowerSourceProvider _powerSourceProvider;
    private readonly IActiveApplicationProvider _activeApplicationProvider;
    private readonly LocalDiagnosticLog _diagnosticLog;
    private readonly IBladeLightingController? _bladeLightingController;
    private readonly DeviceOperationGate _deviceOperationGate;
    private readonly Func<ProfileDocument> _getProfile;
    private readonly Action<ProfileDocument> _setProfile;
    private readonly Func<IReadOnlyList<DeviceDescriptor>> _deviceDescriptors;
    private readonly Action<IReadOnlyList<DeviceDescriptor>> _setDeviceDescriptors;
    private readonly Func<PowerSourceKind> _currentPowerSource;
    private readonly Func<DeviceDescriptor?, CancellationToken, Task<string?>> _readSerialAsync;
    private readonly Action _clearSerials;
    private readonly Func<CancellationToken, Task> _refreshAccessoriesAsync;
    private readonly Func<CancellationToken, Task> _pollHeadsetPower;
    private readonly BladeWorkspace _blade;
    private readonly DisplayWorkspace _display;
    private readonly FanWorkspace _fan;
    private readonly LightingWorkspace _lighting;
    private readonly RazerHidWorkspace _razerHid;
    private readonly UsbAccessoriesWorkspace? _accessories;
    private readonly TelemetryWorkspace _telemetry;
    private readonly ProfilesWorkspace _profiles;
    private readonly FirmwareWorkspace _firmware;
    private readonly ObservableCollection<DeviceRowViewModel> _devices;
    private readonly Action _refreshDeviceSelector;
    private readonly Action _refreshDeviceOverview;
    private readonly Action<string> _setDeviceQueryError;
    private readonly Action<string> _setDeviceOperationError;
    private readonly Action _resetDeviceTelemetry;
    private readonly Action<RazerDeviceTelemetry> _applyDeviceTelemetry;
    private readonly Action<DeviceSnapshot, RazerDeviceTelemetry, IReadOnlyList<string>> _rebuildDiagnostics;
    private readonly Func<int> _accessoryErrorCount;
    private readonly Action _resetBlackShark;
    private readonly Action<string> _notifyPropertyChanged;
    private readonly Func<PowerSourceKind, MouseDpiReplayKind, CancellationToken, Task>? _applyBleProfile;
    private readonly Func<PowerSourceKind, CancellationToken, Task>? _applyAccessoryProfiles;
    private readonly bool _liteMode;
    private readonly VerifiedProfileApplier _profileApplier = new();
    private readonly SemaphoreSlim _deviceWatchSignal = new(0, 1);
    internal Func<bool, IReadOnlyCollection<string>?, Task>? SetRuleLighting { get; set; }
    internal Func<StudioLightingTarget?, bool, Task<string?>>? SetStudioLightingTarget { get; set; }
    internal Func<Task>? RearmStudioLighting { get; set; }
    internal Func<bool>? IsRuleLightingActive { get; set; }
    internal Func<bool>? IsRuleLightingOverridden { get; set; }
    internal Action? ResetRuleLightingOverride { get; set; }
    /// <summary>Applies the profile's Product 184 button table before the shared RazerHid pass.</summary>
    internal Func<DeviceDescriptor?, PowerSourceKind, CancellationToken, Task<string?>>? ApplyViperMapping { get; set; }

    /// <summary>Set while the Lighting Studio output pump owns the devices.</summary>
    internal Func<bool>? StudioLightingActive { get; set; }
    internal Func<bool>? IsFullscreenGameActive { get; set; }
    internal Func<bool>? IsMediaPlaybackActive { get; set; }
    private DeviceApplicationSwitchCoordinator _applicationSwitch;
    private StudioLightingTarget? _lastStudioLightingTarget;
    private Func<DeviceApplicationRuleDocument> _rulesDocument;
    private Action _rulesChanged;
    private PowerSourceKind? _lastPowerState;
    private PowerSourceKind? _lastDisplayPowerState;
    private RazerDeviceTelemetry? _lastTelemetry;
    private bool _bladeHidContended;
    private readonly DeviceQueryStatus _deviceQueryStatus = new();
    private string _deviceFingerprint = string.Empty;
    private string _lastRefreshText = AppStrings.Text("Text_E19E170A");
    private string? _lastObservedForegroundExecutablePath;
    private int _deviceRefreshRequested;
    private string _deviceRefreshReason = "unspecified";
    private int _applicationSwitchRequested;
    private int _displayProfileApplyRequested;
    private int _deviceReadoutSamplingEnabled = 1;
    private int _diagnosticsRebuildEnabled = 1;
    private int _deviceWatchActive = 1;
    private int _displayAvailable = 1;
    private int _sessionLocked;
    private int _deviceIoWakeEpoch;
    private int _peripheralWakeRequested;
    private int _displayBrightnessRestorePending;
    private long _lastReadoutLogTimestamp;
    private bool _startupDeviceDiscoveryPending = true;
    private const long DeviceIdleSuspendMilliseconds =
        OpenSynapse.Windows.Input.DeviceIoIdlePolicy.SuspendMilliseconds;
    private int _deviceIoPausedForIdle;
    private uint _idlePauseInputTick;
    internal RefreshWorkspace(
        IDeviceDiscovery discovery,
        IRazerDeviceTelemetryReader deviceTelemetryReader,
        ProfileStore profileStore,
        IPowerSourceProvider powerSourceProvider,
        IActiveApplicationProvider activeApplicationProvider,
        LocalDiagnosticLog diagnosticLog,
        IBladeLightingController? bladeLightingController,
        DeviceOperationGate deviceOperationGate,
        Func<ProfileDocument> getProfile,
        Action<ProfileDocument> setProfile,
        Func<IReadOnlyList<DeviceDescriptor>> deviceDescriptors,
        Action<IReadOnlyList<DeviceDescriptor>> setDeviceDescriptors,
        Func<PowerSourceKind> currentPowerSource,
        Func<DeviceDescriptor?, CancellationToken, Task<string?>> readSerialAsync,
        Action clearSerials,
        Func<CancellationToken, Task> refreshAccessoriesAsync,
        Func<CancellationToken, Task> pollHeadsetPower,
        BladeWorkspace blade,
        DisplayWorkspace display,
        FanWorkspace fan,
        LightingWorkspace lighting,
        RazerHidWorkspace razerHid,
        TelemetryWorkspace telemetry,
        ProfilesWorkspace profiles,
        FirmwareWorkspace firmware,
        ObservableCollection<DeviceRowViewModel> devices,
        Action refreshDeviceSelector,
        Action refreshDeviceOverview,
        Action<string> setDeviceQueryError,
        Action<string> setDeviceOperationError,
        Action resetDeviceTelemetry,
        Action<RazerDeviceTelemetry> applyDeviceTelemetry,
        Action<DeviceSnapshot, RazerDeviceTelemetry, IReadOnlyList<string>> rebuildDiagnostics,
        Func<int> accessoryErrorCount,
        Action resetBlackShark,
        Action<string> notifyPropertyChanged,
        Func<PowerSourceKind, MouseDpiReplayKind, CancellationToken, Task>? applyBleProfile = null,
        Func<PowerSourceKind, CancellationToken, Task>? applyAccessoryProfiles = null,
        DeviceApplicationSwitchCoordinator? applicationSwitch = null,
        Func<DeviceApplicationRuleDocument>? rulesDocument = null,
        Action? rulesChanged = null,
        bool liteMode = false,
        UsbAccessoriesWorkspace? accessories = null)
    {
        _discovery = discovery;
        _deviceTelemetryReader = deviceTelemetryReader;
        _profileStore = profileStore;
        _powerSourceProvider = powerSourceProvider;
        _activeApplicationProvider = activeApplicationProvider;
        _diagnosticLog = diagnosticLog;
        _bladeLightingController = bladeLightingController;
        _deviceOperationGate = deviceOperationGate;
        _getProfile = getProfile;
        _setProfile = setProfile;
        _deviceDescriptors = deviceDescriptors;
        _setDeviceDescriptors = setDeviceDescriptors;
        _currentPowerSource = currentPowerSource;
        _readSerialAsync = readSerialAsync;
        _clearSerials = clearSerials;
        _refreshAccessoriesAsync = refreshAccessoriesAsync;
        _pollHeadsetPower = pollHeadsetPower;
        _blade = blade;
        _display = display;
        _fan = fan;
        _lighting = lighting;
        _razerHid = razerHid;
        _accessories = accessories;
        _razerHid.MouseLightingPowerManaged = HasMouseLightingPower;
        _razerHid.MouseLightingSuspended = IsMouseLightingSuspended;
        _razerHid.MouseLightingProfileName = GetMappingProfileName;
        _razerHid.DeviceProfileNameResolver = GetMappingProfileName;
        if (_accessories is not null) _accessories.MouseLightingPowerManaged = HasMouseLightingPower;
        _telemetry = telemetry;
        _profiles = profiles;
        _firmware = firmware;
        _devices = devices;
        _refreshDeviceSelector = refreshDeviceSelector;
        _refreshDeviceOverview = refreshDeviceOverview;
        _setDeviceQueryError = setDeviceQueryError;
        _setDeviceOperationError = setDeviceOperationError;
        _resetDeviceTelemetry = resetDeviceTelemetry;
        _applyDeviceTelemetry = applyDeviceTelemetry;
        _rebuildDiagnostics = rebuildDiagnostics;
        _accessoryErrorCount = accessoryErrorCount;
        _resetBlackShark = resetBlackShark;
        _notifyPropertyChanged = notifyPropertyChanged;
        _applyBleProfile = applyBleProfile;
        _applyAccessoryProfiles = applyAccessoryProfiles;
        _liteMode = liteMode;
        _applicationSwitch = applicationSwitch ?? new DeviceApplicationSwitchCoordinator();
        _rulesDocument = rulesDocument ?? (() => new DeviceApplicationRuleDocument(1, true, []));
        _rulesChanged = rulesChanged ?? (() => { });
        if (razerHid.DeviceService is { } razerHidService)
        {
            razerHidService.LightingPowerSuspended = IsMouseLightingSuspended;
            _hidSettingsApplier = new RazerHidProfileApplier(
                razerHidService, razerHid.ResolveConnection,
                () => StudioLightingActive?.Invoke() == true, razerHid.KeyboardMappingPolicy,
                razerHid.MouseDockLighting, razerHid.CommandDialHost);
            _razerHidProfileApplier = new DeviceProfileApplyCoordinator([_hidSettingsApplier]);
        }
    }

    internal void ConfigureDeviceApplicationSwitch(
        DeviceApplicationSwitchCoordinator applicationSwitch,
        Func<DeviceApplicationRuleDocument> rulesDocument,
        Action rulesChanged)
    {
        _applicationSwitch = applicationSwitch;
        _rulesDocument = rulesDocument;
        _rulesChanged = rulesChanged;
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    public string LastRefreshText
    {
        get => _lastRefreshText;
        private set
        {
            if (EqualityComparer<string>.Default.Equals(_lastRefreshText, value))
            {
                return;
            }

            _lastRefreshText = value;
            OnPropertyChanged();
        }
    }

    public void RequestDeviceRefresh(string reason = "unspecified")
    {
        Volatile.Write(ref _deviceRefreshReason, reason);
        if (IsPeripheralWakeReason(reason)) Interlocked.Exchange(ref _peripheralWakeRequested, 1);
        Interlocked.Exchange(ref _deviceRefreshRequested, 1);
        SignalDeviceWatch();
    }

    private static bool IsPeripheralWakeReason(string reason) =>
        reason is "wireless-change" or "wireless-wake" or "battery-wake" or
            "device-io-resumed" or "session-unlock" or "peripheral-input-wake";

    private void SignalDeviceWatch()
    {
        try
        {
            _deviceWatchSignal.Release();
        }
        catch (SemaphoreFullException)
        {
            // One pending signal is enough; the refresh flag retains the request.
        }
    }

    internal void SetDeviceWatchActive(bool active)
    {
        Volatile.Write(ref _deviceWatchActive, active ? 1 : 0);
        if (active)
        {
            try
            {
                _deviceWatchSignal.Release();
            }
            catch (SemaphoreFullException)
            {
            }
        }
    }

    internal void SetDeviceReadoutSamplingEnabled(bool enabled) =>
        Interlocked.Exchange(ref _deviceReadoutSamplingEnabled, enabled ? 1 : 0);
    internal void SetDiagnosticsRebuildEnabled(bool enabled) =>
        Interlocked.Exchange(ref _diagnosticsRebuildEnabled, enabled ? 1 : 0);
    internal bool DiagnosticsRebuildEnabled => Volatile.Read(ref _diagnosticsRebuildEnabled) != 0;
    internal bool IsDeviceIoPaused => _razerHid.IsDeviceIoPaused;

    /// <summary>
    /// A locked session must stop touching Razer devices immediately: the
    /// wireless link and the filter driver otherwise keep the display awake
    /// for the whole lock-screen timeout.
    /// </summary>
    internal void SetSessionLocked(bool locked)
    {
        var previous = Interlocked.Exchange(ref _sessionLocked, locked ? 1 : 0);
        if (previous != (locked ? 1 : 0))
        {
            Interlocked.Increment(ref _deviceIoWakeEpoch);
        }
        SignalDeviceWatch();
        if (locked)
        {
            // WTS_SESSION_LOCK must release devices immediately. Waiting for the
            // ordinary watch tick can leave a filter hook or HID reader working
            // throughout the lock-screen display timeout.
            _ = PauseRazerDeviceIoForLockAsync();
        }
        else
        {
            Volatile.Write(ref _deviceIoPausedForIdle, 0);
            OpenSynapse.Windows.Input.PhysicalInputTracker.NoteSystemActivity();
            RequestDeviceRefresh("session-unlock");
        }
    }

    private async Task PauseRazerDeviceIoForLockAsync()
    {
        try
        {
            await _razerHid.PauseDeviceIoAsync(CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception exception) when (RuntimeErrors.IsExpected(exception))
        {
            _diagnosticLog.TryWrite(
                "device-watch", $"immediate lock pause failed: {exception.Message}");
        }
    }

    private static bool TryReadSystemLastInput(out uint tick, out long idleMilliseconds)
    {
        var info = new LastInputInfo { Size = (uint)Marshal.SizeOf<LastInputInfo>() };
        if (!GetLastInputInfo(ref info))
        {
            tick = 0;
            idleMilliseconds = 0;
            return false;
        }
        tick = info.Tick;
        idleMilliseconds = unchecked((uint)Environment.TickCount - info.Tick);
        return true;
    }

    private static long ReadSystemIdleMilliseconds()
    {
        if (!TryReadSystemLastInput(out _, out var idleMilliseconds))
        {
            return 0;
        }
        return idleMilliseconds;
    }

    private bool IsDeviceIoIdle()
    {
        if (Volatile.Read(ref _sessionLocked) != 0) return true;
        if (IsFullscreenGameActive?.Invoke() == true) return false;
        // Video and music playback produce no input samples; do not mistake it
        // for the user having left. The polling service refreshes this window
        // while playback is reported.
        if (IsMediaPlaybackActive?.Invoke() == true) return false;
        if (Volatile.Read(ref _deviceIoPausedForIdle) != 0 && _razerHid.IsDeviceIoPaused)
        {
            // The hook is gone while paused for idle. Only input newer than the
            // pause baseline can represent the user returning; the system idle
            // timer itself starts near zero because the pause just stopped the
            // device heartbeat that had been resetting it.
            var baselineTick = Volatile.Read(ref _idlePauseInputTick);
            if (!TryReadSystemLastInput(out var tick, out var systemIdleMilliseconds))
            {
                return false;
            }
            return OpenSynapse.Windows.Input.DeviceIoIdlePolicy.IsIdleWhilePausedForIdle(
                locked: false,
                newInputSincePause: tick != baselineTick,
                systemIdleMilliseconds);
        }
        return OpenSynapse.Windows.Input.DeviceIoIdlePolicy.IsIdle(
            locked: false,
            tracking: OpenSynapse.Windows.Input.PhysicalInputTracker.IsTracking,
            physicalIdleMilliseconds: (long)OpenSynapse.Windows.Input.PhysicalInputTracker.IdleFor.TotalMilliseconds,
            systemIdleMilliseconds: ReadSystemIdleMilliseconds());
    }

    private TimeSpan CurrentInputIdleTime()
    {
        // Device I/O pause disposes the input hook, so its physical timestamp
        // freezes while paused. Keep using that accumulated idle duration instead
        // of falling back to a system timer that was recently reset by the device.
        if (OpenSynapse.Windows.Input.PhysicalInputTracker.IsTracking || _razerHid.IsDeviceIoPaused)
        {
            return OpenSynapse.Windows.Input.PhysicalInputTracker.IdleFor;
        }
        return TimeSpan.FromMilliseconds(ReadSystemIdleMilliseconds());
    }

    private async Task<bool> UpdateDeviceIoPauseAsync(CancellationToken cancellationToken)
    {
        var idle = IsDeviceIoIdle();
        if (idle && !_razerHid.IsDeviceIoPaused)
        {
            var idlePauseCandidate = Volatile.Read(ref _sessionLocked) == 0 && IsDisplayAvailable;
            var wakeEpoch = Volatile.Read(ref _deviceIoWakeEpoch);
            await _razerHid.PauseDeviceIoAsync(cancellationToken).ConfigureAwait(false);
            if (idlePauseCandidate &&
                Volatile.Read(ref _deviceIoWakeEpoch) == wakeEpoch &&
                Volatile.Read(ref _sessionLocked) == 0 && IsDisplayAvailable &&
                TryReadSystemLastInput(out var tick, out _))
            {
                Volatile.Write(ref _idlePauseInputTick, tick);
                Volatile.Write(ref _deviceIoPausedForIdle, 1);
            }
        }
        else if (!idle && _razerHid.IsDeviceIoPaused)
        {
            await _razerHid.ResumeDeviceIoAsync(
                cancellationToken, () => IsDisplayAvailable && !IsDeviceIoIdle()).ConfigureAwait(false);
            if (_razerHid.IsDeviceIoPaused) return true;
            _accessories?.RequestThxRecovery();
            Volatile.Write(ref _deviceIoPausedForIdle, 0);
            RequestDeviceRefresh("device-io-resumed");
        }
        return idle;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct LastInputInfo
    {
        internal uint Size;
        internal uint Tick;
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetLastInputInfo(ref LastInputInfo info);

    internal void RequestProfileApply(bool resuming = false)
    {
        if (resuming)
        {
            _resumeProfileRequested = true;
            _accessories?.RequestThxRecovery();
        }
        else
        {
            _razerHid.DeviceService?.ClearManualOnboardSelections();
            _profiles.ApplicationQueued();
        }
        Interlocked.Exchange(ref _displayProfileApplyRequested, 1);
        RequestDeviceRefresh();
    }

    /// <summary>
    /// Re-evaluates power-scoped profiles without requesting USB device discovery.
    /// The watch loop applies display power settings before any slower peripheral work.
    /// </summary>
    internal void RequestPowerSourceRefresh()
    {
        Interlocked.Exchange(ref _displayProfileApplyRequested, 1);
        SignalDeviceWatch();
    }

    internal void RequestApplicationSwitch()
    {
        // A foreground change only re-evaluates the per-application rules. The watch
        // loop already does that on every wake, so a full HID discovery here turned
        // every window activation into a device rescan.
        SignalDeviceWatch();
    }

    internal void RequestApplicationSwitch(bool manualChange)
    {
        _applicationSwitchRequested = manualChange ? 2 : 1;
        SignalDeviceWatch();
    }

    internal void RequestDeviceReadout() => SignalDeviceWatch();

    internal Task SwitchDeviceProfilesAsync(string? executablePath, CancellationToken token) =>
        ApplyDeviceApplicationRulesAsync(executablePath, token);

    internal bool IsDisplayAvailable => Volatile.Read(ref _displayAvailable) != 0;

    internal bool IsBrightnessRestorePending => Volatile.Read(ref _displayBrightnessRestorePending) != 0;

    internal void SetDisplayAvailableFlag(bool available)
    {
        var previous = Interlocked.Exchange(ref _displayAvailable, available ? 1 : 0);
        if (previous != (available ? 1 : 0))
        {
            Interlocked.Increment(ref _deviceIoWakeEpoch);
            _telemetry.NotifySamplingStateChanged();
            if (available) _accessories?.RequestThxRecovery();
        }
        var lightingHardwareControlDisabled =
            OpenSynapse.Core.Storage.LightingHardwareControlPolicy.IsDisabled;
        _deviceQueryStatus.SetLightingSuspended(!available || lightingHardwareControlDisabled);
        if (available && !lightingHardwareControlDisabled) _deviceQueryStatus.ClearLightingErrors();
        UpdateDeviceQueryError();
        Interlocked.Exchange(ref _displayBrightnessRestorePending, 1);
        if (!available && !_liteMode)
        {
            _blade.OnDisplayAvailabilityChanged(false);
        }
        if (available)
        {
            Volatile.Write(ref _deviceIoPausedForIdle, 0);
            OpenSynapse.Windows.Input.PhysicalInputTracker.NoteSystemActivity();
        }
        // Wake immediately for both transitions: display-off releases HID readers,
        // display-on resets the idle timestamp and resumes device I/O.
        SignalDeviceWatch();
    }

    public Task RefreshDevicesAsync(CancellationToken cancellationToken = default) =>
        RunOnUiAsync(() => RefreshDevicesCoreAsync(null, cancellationToken));

    /// <summary>
    /// Rebuilds the device rows from the last snapshot without touching hardware.
    /// Window restore uses this so the shell paints before discovery starts.
    /// </summary>
    internal void RehydrateCachedDevices()
    {
        if (_devices.Count > 0 || ActiveDescriptors.Count == 0 || _lastTelemetry is null) return;
        _refreshDeviceSelector();
        PopulateDeviceRows(ActiveDescriptors, _lastTelemetry);
    }

    /// <summary>
    /// Runs a device write under the same gate as profile application, without
    /// touching the page-level busy state.
    /// </summary>
    internal async Task<bool> RunDeviceOperationAsync(
        Func<CancellationToken, Task> operation,
        CancellationToken cancellationToken)
    {
        if (!await TryEnterOperationAsync(cancellationToken))
        {
            return false;
        }

        try
        {
            await operation(cancellationToken);
            return true;
        }
        finally
        {
            _deviceOperationGate.Release();
        }
    }

    /// <summary>
    /// Reads the device telemetry again so the live readouts on the device page keep up.
    /// Regular ticks only read state. A confirmed wireless reconnect may restore that
    /// device's saved surface calibration once; game and power profiles are not reapplied.
    /// </summary>
    private async Task RefreshDeviceReadoutsAsync(CancellationToken cancellationToken)
    {
        // A one-second poll must never queue ahead of a user write. Skip this tick
        // when a device operation already holds the gate; the next tick retries.
        if (Volatile.Read(ref _deviceReadoutSamplingEnabled) == 0 ||
            cancellationToken.IsCancellationRequested ||
            !_deviceOperationGate.Wait(0))
        {
            return;
        }

        var fullRead = DiagnosticsRebuildEnabled || _deviceQueryStatus.ShouldRetryFullRead(Environment.TickCount64);
        var readingTelemetry = false;
        try
        {
            if (_razerHid.SelectedDevice is { } razerHidDevice)
            {
                await razerHidDevice.RefreshActiveOnboardProfileAsync(cancellationToken);
            }
            await _razerHid.RestoreCalibrationsAsync(_razerHid.CurrentConnections, cancellationToken);
            if (ActiveDescriptors.Count == 0)
            {
                return;
            }
            if (fullRead)
            {
                // The diagnostics page lists every capability, and this tick is the only
                // thing that refreshes it: a scan that came back empty used to freeze the
                // card until the user pressed 重新检查.
                _deviceQueryStatus.FullReadStarted(Environment.TickCount64);
                readingTelemetry = true;
                var telemetry = MergeReadoutTelemetry(
                    await _deviceTelemetryReader.ReadAsync(
                        PeripheralDescriptors, cancellationToken, readLighting: IsDisplayAvailable));
                _lastTelemetry = telemetry;
                _deviceQueryStatus.TelemetryReadCompleted(telemetry.Errors, fullRead: true);
                readingTelemetry = false;
                _applyDeviceTelemetry(telemetry);
            }
            else
            {
                readingTelemetry = true;
                var live = await _deviceTelemetryReader.ReadLiveAsync(
                    PeripheralDescriptors, cancellationToken, readLighting: IsDisplayAvailable);
                _deviceQueryStatus.TelemetryReadCompleted(live.Errors, fullRead: false,
                    confirmedFanMode: live.BladeFanMode is not null || live.BladeFanModeRaw is not null,
                    confirmedPerformanceMode: live.BladePerformanceMode is not null);
                readingTelemetry = false;
                _blade.ApplyLiveTelemetry(live);
            }
            UpdateDeviceQueryError();
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception) when (IsExpectedRuntimeException(exception))
        {
            if (readingTelemetry)
            {
                _deviceQueryStatus.TelemetryReadCompleted([RuntimeErrors.Format(exception)], fullRead);
                UpdateDeviceQueryError();
            }
            LogReadoutFailure(exception);
        }
        finally
        {
            _deviceOperationGate.Release();
        }
    }

    private async Task RefreshDevicesCoreAsync(
        DeviceSnapshot? knownSnapshot,
        CancellationToken cancellationToken,
        bool applyDisplayProfile = false,
        bool discoveryPerformed = true)
    {
        if (!await TryEnterOperationAsync(cancellationToken))
        {
            return;
        }
        _setDeviceOperationError(string.Empty);
        var powerState = _lastPowerState ?? _currentPowerSource();
        var discoveryCompleted = false;
        var telemetryApplied = false;
        var readingTelemetry = false;
        _startupDeviceDiscoveryPending = true;
        try
        {
            // A queued refresh may acquire the gate after the display-off writes have finished.
            if (!IsDisplayAvailable)
            {
                Interlocked.Exchange(ref _deviceRefreshRequested, 1);
                if (applyDisplayProfile) Interlocked.Exchange(ref _displayProfileApplyRequested, 1);
                return;
            }
            var snapshot = knownSnapshot ?? await _discovery.DiscoverAsync(cancellationToken);
            discoveryCompleted = true;
            if (discoveryPerformed) _deviceQueryStatus.DiscoveryCompleted(snapshot.ErrorMessage);
            else snapshot = snapshot with { ErrorMessage = _deviceQueryStatus.DiscoveryError };
            // WindowsHidDiscovery reports a soft failure as an empty snapshot plus an
            // error instead of throwing. Keep the last known devices so a transient
            // enumeration failure cannot blank the Blade page.
            if (snapshot.Devices.Count == 0 &&
                ActiveDescriptors.Count > 0 &&
                !string.IsNullOrWhiteSpace(snapshot.ErrorMessage))
            {
                snapshot = snapshot with { Devices = ActiveDescriptors };
            }
            if (_liteMode)
            {
                snapshot = snapshot with
                {
                    Devices = snapshot.Devices
                        .Where(device => !DeviceProtocolFamilies.IsBlade(device.ProtocolFamily))
                        .ToArray(),
                };
            }
            var nextFingerprint = CreateDeviceFingerprint(snapshot);
            if (!StringComparer.Ordinal.Equals(_deviceFingerprint, nextFingerprint))
            {
                _resetDeviceTelemetry();
                _clearSerials();
            }
            _deviceFingerprint = nextFingerprint;
            _setDeviceDescriptors(snapshot.Devices);
            // Show discovered base devices before the slower HID/accessory probes. A
            // responsive Blade must not look missing while another endpoint times out.
            _refreshDeviceSelector();
            PopulateDeviceRows(snapshot.Devices);

            var blade = _liteMode
                ? null
                : snapshot.Devices.FirstOrDefault(device =>
                    DeviceProtocolFamilies.IsBlade(device.ProtocolFamily));
            if (!_liteMode)
            {
                await _blade.RefreshCoolingPadPresenceAsync(cancellationToken);
                _blade.UpdateDevice(blade, FormatDeviceStatus(blade));
                _blade.SetSerial(await _readSerialAsync(blade, cancellationToken));
            }

            _deviceQueryStatus.FullReadStarted(Environment.TickCount64);
            readingTelemetry = true;
            var telemetry = MergeReadoutTelemetry(
                await _deviceTelemetryReader.ReadAsync(
                    PeripheralDescriptors, cancellationToken, readLighting: IsDisplayAvailable));
            _lastTelemetry = telemetry;
            _deviceQueryStatus.TelemetryReadCompleted(telemetry.Errors, fullRead: true);
            readingTelemetry = false;
            _applyDeviceTelemetry(telemetry);
            telemetryApplied = true;
            // A sleeping wireless mouse can hold endpoint probing for seconds. Read the
            // Blade first so its lighting and brightness never wait on another device.
            await _razerHid.RefreshAsync(cancellationToken);
            _profiles.RefreshDeviceDetails();
            // Headset sessions attach lighting from the HID discovery snapshot.
            await _refreshAccessoriesAsync(cancellationToken);
            // The pre-read only has the previous snapshot; this reading came with the
            // devices just queried, so a transient mismatch must not survive the pass.
            powerState = PowerSourceResolver.Resolve(
                _powerSourceProvider.IsPluggedIn,
                telemetry.BladeAdapterPower);
            var powerChanged = _lastPowerState != powerState;
            applyDisplayProfile |= powerChanged;
            if (powerChanged && !_liteMode)
            {
                await _telemetry.RefreshBatteryHealthAsync(cancellationToken);
            }
            _lastPowerState = powerState;
            var applyEcoDisplay = false;
            if (!_liteMode)
            {
                try
                {
                    applyEcoDisplay = await _blade.RefreshGpuDisplayPolicyAsync(
                        powerState, cancellationToken);
                }
                catch (Exception exception) when (IsExpectedRuntimeException(exception))
                {
                    // GPU routing is optional; a failed read must not abort the
                    // telemetry and profile work that follows it.
                    _diagnosticLog.TryWrite(
                        "gpu-mode",
                        $"refresh failed; keeping the last GPU state: {exception}");
                }
            }
            _notifyPropertyChanged(nameof(MainViewModel.ActivePowerSourceText));
            if (!_liteMode)
            {
                await _display.RefreshInternalDisplayAsync(
                    powerState, applyDisplayProfile || applyEcoDisplay, cancellationToken);
                _lastDisplayPowerState = powerState;
            }
            var ruleTargets = ResolveRuleTargetInstanceIds();
            var profileOutputErrors = new List<string>();
            if (!_liteMode && blade is not null && !ruleTargets.Contains(blade.Id))
            {
                var configuredMode = ProfileResolver.Resolve(Profile, blade, powerState).Blade.PerformanceMode;
                var evidence = PowerSourceResolver.ResolveEvidence(
                    _powerSourceProvider.IsPluggedIn, telemetry.BladeAdapterPower);
                if (configuredMode is byte rawMode &&
                    Enum.IsDefined(typeof(BladePerformanceMode), rawMode) &&
                    BladeModelCapabilities.RequiresAutomaticFanControl(
                        blade.ProductId, (BladePerformanceMode)rawMode) &&
                    telemetry.BladePerformanceMode is not null &&
                    powerState == PowerSourceKind.FullPowerAdapter &&
                    PowerSourceResolver.IsVerifiedFullPower(evidence) &&
                    (_blade.CoolingPadConnected || _blade.PadlessHyperBoostAccepted))
                {
                    // The profile is about to hand the fans to HyperBoost. Stop the
                    // fixed/curve owner first so its next tick cannot race the EC preset.
                    var stopError = await _fan.StopAsync("hyperboost-profile", restoreAutomatic: true);
                    if (stopError is not null)
                        profileOutputErrors.Add(AppStrings.FormatText("FanControlError", stopError));
                }
            }
            if (applyDisplayProfile && StudioLightingActive?.Invoke() != true)
            {
                try
                {
                    await _razerHid.RestoreLightingAfterExternalAsync(cancellationToken);
                    if (_razerHid.SelectedDevice is { } selectedRazerHid &&
                        !ruleTargets.Contains(selectedRazerHid.Connection.InstanceId) &&
                        !selectedRazerHid.HasRunningSoftwareLighting)
                    {
                        await selectedRazerHid.ApplyConfiguredLightingAsync(cancellationToken);
                    }
                }
                catch (Exception exception) when (IsExpectedRuntimeException(exception))
                {
                    _diagnosticLog.TryWrite("lighting-restore", $"device refresh: {exception}");
                    profileOutputErrors.Add(AppStrings.FormatText("LightingError", RuntimeErrors.Format(exception)));
                }
            }
            _profiles.ApplicationStarted();
            BeginMouseProfileReplay(powerState);
            var profileApply = await ApplyLoadedProfileAsync(telemetry, powerState, cancellationToken, ruleTargets);
            await ApplyDeviceApplicationRulesCoreAsync(_activeApplicationProvider.ExecutablePath, cancellationToken, profileOutputErrors);
            await _razerHid.RefreshSelectedStateAsync(cancellationToken);
            if (applyDisplayProfile || _mouseDpiReplay != MouseDpiReplayKind.Reconnect)
            {
                await ApplyBleProfileAsync(powerState, _mouseDpiReplay, cancellationToken, profileOutputErrors);
                await ApplyAccessoryProfilesAsync(powerState, cancellationToken, profileOutputErrors);
            }
            if (!_liteMode)
            {
                _blade.RefreshLightingEditor();
                _blade.RefreshPerformanceEditor();
                _blade.RefreshLogoEditor();
            }
            var viper = snapshot.Devices.FirstOrDefault(device =>
                device.ProtocolFamily == DeviceProtocolFamilies.Viper);
            var bladeRuleTargeted = blade is not null && ruleTargets.Contains(blade.Id);
            var viperRuleTargeted = viper is not null && _razerHid.CurrentConnections.Any(connection =>
                connection.Definition.ProductId == viper.ProductId &&
                ruleTargets.Contains(connection.InstanceId));
            var bladeProfileBlocked = profileApply?.Errors.Any(error =>
                error.StartsWith("Blade", StringComparison.OrdinalIgnoreCase)) == true;
            var fanApply = _liteMode || bladeRuleTargeted
                ? new BladeFanProfileApplyResult(null, Changed: false)
                : bladeProfileBlocked
                    ? new BladeFanProfileApplyResult(
                        await _fan.StopAsync("profile-error"),
                        Changed: true)
                    : await _fan.ApplyProfileAsync(
                        blade, powerState, cancellationToken,
                        effectivePerformanceMode:
                            profileApply?.EffectiveBladePerformanceMode ?? telemetry.BladePerformanceMode);
            var viperMappingError = ApplyViperMapping is { } applyViperMapping
                && !viperRuleTargeted
                ? await applyViperMapping(viper, powerState, cancellationToken)
                : null;
            var lightingError = _liteMode || bladeRuleTargeted
                ? null
                : await _lighting.ApplyLoadedProfileAsync(blade, powerState, cancellationToken);
            var operationErrors = profileOutputErrors.ToList();
            if (profileApply is { Errors.Count: > 0 })
            {
                operationErrors.AddRange(profileApply.Errors
                    .Select(error => AppStrings.FormatText("ProfileApplyError", DeviceErrorPresenter.FormatBladeModes(error))));
            }
            if (!string.IsNullOrWhiteSpace(lightingError))
            {
                operationErrors.Add(AppStrings.FormatText("LightingError", lightingError));
            }
            if (!string.IsNullOrWhiteSpace(fanApply.Error))
            {
                operationErrors.Add(AppStrings.FormatText("FanControlError", fanApply.Error));
            }
            if (!string.IsNullOrWhiteSpace(viperMappingError))
            {
                operationErrors.Add(viperMappingError);
            }
            _setDeviceOperationError(string.Join(Environment.NewLine, operationErrors));
            if (profileApply is { AppliedCount: > 0 } || fanApply.Changed)
            {
                _deviceQueryStatus.FullReadStarted(Environment.TickCount64);
                readingTelemetry = true;
                telemetry = await _deviceTelemetryReader.ReadAsync(
                    PeripheralDescriptors, cancellationToken, readLighting: IsDisplayAvailable);
                _lastTelemetry = telemetry;
                _deviceQueryStatus.TelemetryReadCompleted(telemetry.Errors, fullRead: true);
                readingTelemetry = false;
                _applyDeviceTelemetry(telemetry);
            }
            _refreshDeviceSelector();
            PopulateDeviceRows(snapshot.Devices, telemetry);
            if (!string.IsNullOrWhiteSpace(snapshot.ErrorMessage))
            {
                operationErrors.Insert(0, snapshot.ErrorMessage);
            }

            var razerHidErrorCount = _razerHid.ErrorCount;
            var accessoryErrorCount = _accessoryErrorCount();

            if (!_liteMode && IsDisplayAvailable &&
                Interlocked.Exchange(ref _displayBrightnessRestorePending, 0) != 0)
            {
                _blade.RefreshLightingEditor();
            }

            if (Volatile.Read(ref _diagnosticsRebuildEnabled) != 0)
            {
                _rebuildDiagnostics(snapshot, telemetry, telemetry.Errors.Concat(operationErrors).ToList());
            }
            // A diagnostic poll is independent of the verified profile writes.
            // Failed and skipped operations already carry their own errors.
            if (razerHidErrorCount + accessoryErrorCount > 0)
                operationErrors.Add(AppStrings.FormatText("ProfileApplyDeviceIssues", razerHidErrorCount, accessoryErrorCount));
            _profiles.ApplicationFinished(operationErrors, ActiveDescriptors.Count > 0 || _razerHid.CurrentConnections.Count > 0);
            UpdateDeviceQueryError();
            LastRefreshText = AppStrings.FormatText("DeviceScanTime",
                snapshot.CapturedAt.ToLocalTime());
            _notifyPropertyChanged(nameof(MainViewModel.EmptyStateText));
            _notifyPropertyChanged(nameof(MainViewModel.EmptyStateVisibility));
            _startupDeviceDiscoveryPending =
                !string.IsNullOrWhiteSpace(snapshot.ErrorMessage) ||
                snapshot.Devices.Count == 0 && _razerHid.CurrentConnections.Count == 0 ||
                _razerHid.CurrentConnections.Any(connection => connection.EndpointState is
                    RazerHidEndpointState.RecognizedButUnresolved or RazerHidEndpointState.BusyOrUnavailable);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            _profiles.ApplicationInterrupted();
        }
        catch (Exception exception) when (IsExpectedRuntimeException(exception))
        {
            var hadBlade = ActiveDescriptors.Any(device => DeviceProtocolFamilies.IsBlade(device.ProtocolFamily));
            var error = DeviceErrorPresenter.Format(exception) is { Length: > 0 } formatted
                ? formatted
                : exception.GetType().Name;
            _profiles.ApplicationFinished([error], hasDevices: true);
            _refreshDeviceSelector();
            // A pass that already read the Blade answered for it. Keep that live state
            // instead of blanking brightness and lighting until the next successful pass.
            if (!telemetryApplied)
            {
                _resetBlackShark();
                if (!_liteMode)
                {
                    _blade.SetSerial(null);
                    if (_bladeLightingController is not null && _lighting.LightingDevicePath.Length > 0)
                    {
                        try
                        {
                            await _bladeLightingController.StopAsync();
                        }
                        catch (Exception restoreException) when (IsExpectedRuntimeException(restoreException))
                        {
                            _diagnosticLog.TryWrite(
                                "keyboard-lighting",
                                $"refresh-failure restore failed: {restoreException}");
                        }
                    }
                    _ = await _fan.StopAsync("refresh-failure");
                    // A failed pass is not evidence that the Blade left. Nulling the control
                    // device here tore down the Fn runtime and left the touchpad and
                    // game-mode keys dead until the next enumeration. The next successful
                    // pass decides whether the interface is really gone.
                    _lighting.ShadowFingerprint = string.Empty;
                    _lighting.LightingDevicePath = string.Empty;
                    await _display.RefreshInternalDisplayAsync(powerState, applyDisplayProfile, cancellationToken);
                    _lastDisplayPowerState = powerState;
                    _blade.SetStatus(hadBlade ? AppStrings.Text("Text_A70924BE") : AppStrings.Text("Text_DB0974DC"));
                }
            }
            if (hadBlade)
            {
                _diagnosticLog.TryWrite(
                    "blade-fn",
                    $"refresh failed; keeping the last control device: {exception}");
            }
            _lastPowerState = powerState;
            _notifyPropertyChanged(nameof(MainViewModel.ActivePowerSourceText));
            if (!discoveryCompleted) _deviceQueryStatus.DiscoveryCompleted(error);
            else if (!telemetryApplied || readingTelemetry)
                _deviceQueryStatus.TelemetryReadCompleted([error], fullRead: true);
            else _setDeviceOperationError(error);
            UpdateDeviceQueryError();
            LastRefreshText = AppStrings.Text("Text_F9E7EDEF");
            _notifyPropertyChanged(nameof(MainViewModel.EmptyStateText));
            _notifyPropertyChanged(nameof(MainViewModel.EmptyStateVisibility));
        }
        finally
        {
            _deviceOperationGate.Release();
            _firmware.NotifyDeviceStateChanged();
        }
    }

    private DeviceOperationGate.TryAwaiter TryEnterOperationAsync(CancellationToken cancellationToken) =>
        _deviceOperationGate.TryEnterAsync(cancellationToken);

    private void UpdateDeviceQueryError()
    {
        var thermalWarnings = _deviceQueryStatus.ThermalWarnings.ToArray();
        var queryCount = _deviceQueryStatus.FailureCount - thermalWarnings.Length;
        var hidCount = _razerHid.ErrorCount;
        var accessoryCount = _accessoryErrorCount();
        _setDeviceQueryError(string.Join(Environment.NewLine, new[]
        {
            _bladeHidContended &&
            !OpenSynapse.Core.Storage.LightingHardwareControlPolicy.IsDisabled
                ? AppStrings.Text("BladeHidChannelBusy")
                : queryCount == 0
                    ? null
                    : AppStrings.FormatText("HardwareQueryFailureCount", queryCount),
            hidCount + accessoryCount == 0 ? null :
                AppStrings.FormatText("ProfileApplyDeviceIssues", hidCount, accessoryCount),
        }.Where(error => !string.IsNullOrWhiteSpace(error))
            .Concat(thermalWarnings.Select(DeviceErrorPresenter.FormatBladeModes))));
    }

    private RazerDeviceTelemetry MergeReadoutTelemetry(RazerDeviceTelemetry telemetry)
    {
        _bladeHidContended = telemetry.BladeHidContended;
        var merged = RazerDeviceTelemetryMerge.KeepLastBladeValues(telemetry, _lastTelemetry);
        merged = RazerDeviceTelemetryMerge.KeepSuspendedBladeLighting(merged, _lastTelemetry);
        merged = RazerDeviceTelemetryMerge.KeepLastViperValues(merged, _lastTelemetry);
        return telemetry.BladeHidContended
            ? RazerDeviceTelemetryMerge.RecalculateCapabilitySummaries(
                merged,
                PeripheralDescriptors)
            : merged;
    }
    private void RefreshDeviceRowsIfStale(RazerDeviceTelemetry telemetry)
    {
        var descriptors = PeripheralDescriptors;
        var rowIds = _devices.Select(row => row.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var descriptor in descriptors)
        {
            if (DeviceVisibilityPolicy.IsVisible(descriptor, telemetry) != rowIds.Contains(descriptor.Id))
            {
                PopulateDeviceRows(descriptors, telemetry);
                return;
            }
        }

        foreach (var row in _devices)
        {
            var descriptor = descriptors.FirstOrDefault(device =>
                StringComparer.OrdinalIgnoreCase.Equals(device.Id, row.Id));
            if (descriptor is null)
            {
                PopulateDeviceRows(descriptors, telemetry);
                return;
            }

            var declaredCapabilities = telemetry.DeclaredCapabilities?.GetValueOrDefault(descriptor.Id);
            var summary = telemetry.CapabilitySummaries?.GetValueOrDefault(descriptor.Id)
                ?? DeviceCapabilitySummaryCalculator.Calculate(descriptor, telemetry, declaredCapabilities);
            if (row.CapabilitySummary != summary)
            {
                PopulateDeviceRows(descriptors, telemetry);
                return;
            }
        }
    }

    private void PopulateDeviceRows(IReadOnlyList<DeviceDescriptor> devices, RazerDeviceTelemetry? telemetry = null)
    {
        var pending = telemetry is null;
        telemetry ??= new(null, null, null, null, null, null, null, null, null, null, [], DateTimeOffset.UtcNow);
        _devices.Clear();
        foreach (var device in devices
                     .Where(device => !_liteMode || !DeviceProtocolFamilies.IsBlade(device.ProtocolFamily))
                     .Where(device => DeviceVisibilityPolicy.IsVisible(device, telemetry))
                     .OrderBy(device => DeviceUiCatalog.DeviceCategoryOrder(device.Category))
                     .ThenBy(device => device.Name, StringComparer.OrdinalIgnoreCase))
            _devices.Add(new DeviceRowViewModel(device, telemetry, pending));
        _refreshDeviceOverview();
    }

    private static string CreateDeviceFingerprint(DeviceSnapshot snapshot) =>
        string.Join(
            "|",
            snapshot.Devices
                .OrderBy(device => device.ProductId)
                .ThenBy(device => device.Id, StringComparer.OrdinalIgnoreCase)
                .Select(device => $"{device.ProductId:X4}:{device.Id}:{device.Access}:{device.Capability}")) +
        $"|{snapshot.ErrorMessage}";

    private static bool IsExpectedRuntimeException(Exception exception) =>
        exception is Win32Exception or IOException or UnauthorizedAccessException or
        InvalidOperationException or NotSupportedException or System.Runtime.InteropServices.COMException;

    private void LogReadoutFailure(Exception exception)
    {
        // The readout loop wakes every second. One line per 30 s keeps a sleeping
        // endpoint from turning into a synchronous file append on every tick.
        var now = Environment.TickCount64;
        var last = Interlocked.Read(ref _lastReadoutLogTimestamp);
        if (now - last < 30_000 ||
            Interlocked.CompareExchange(ref _lastReadoutLogTimestamp, now, last) != last)
        {
            return;
        }

        var message = $"readout refresh failed: {exception.Message}";
        _ = Task.Run(() => _diagnosticLog.TryWrite("device-readout", message));
    }

    private ProfileDocument Profile => _getProfile();

    private IReadOnlyList<DeviceDescriptor> ActiveDescriptors => _deviceDescriptors();

    private IReadOnlyList<DeviceDescriptor> PeripheralDescriptors => _liteMode
        ? ActiveDescriptors
            .Where(device => !DeviceProtocolFamilies.IsBlade(device.ProtocolFamily))
            .ToArray()
        : ActiveDescriptors;

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}
