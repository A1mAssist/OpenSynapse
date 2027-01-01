using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using OpenSynapse.App.Runtime;
using OpenSynapse.Core.Diagnostics;
using OpenSynapse.Core.Devices;
using OpenSynapse.Core.Macros;
using OpenSynapse.Core.Profiles;
using OpenSynapse.Core.Sensors;
using OpenSynapse.Windows.Audio;
using OpenSynapse.Windows.Devices;
using OpenSynapse.Windows.Input;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.App.ViewModels;

/// <summary>Discovery, selected device lifetime and UI state for USB accessory backends.</summary>
public sealed partial class UsbAccessoriesWorkspace : INotifyPropertyChanged, IAsyncDisposable
{
    private readonly LocalDiagnosticLog _diagnosticLog;
    private readonly RazerHidWorkspace _razerHid;
    private readonly MacroWorkspace _macros;
    private readonly Func<ProfileDocument>? _getProfile;
    private readonly Func<CancellationToken, Task<bool>>? _saveProfile;
    private readonly Action? _refreshDeviceUi;
    private readonly IPerformanceMonitor? _performanceMonitor;
    private readonly Func<PowerSourceKind>? _currentPowerSource;
    private readonly Action<Action>? _postToUi;
    private readonly IRazerFeatureTransport _featureTransport;
    private readonly ChromaAccessorySessions<MonitorStandButtonViewModel> _monitorStands;
    private readonly ChromaAccessorySessions<RazerPwmThermalSession> _pwmSessions;

    internal UsbAccessoriesWorkspace(
        LocalDiagnosticLog log,
        RazerHidWorkspace razerHid,
        MacroWorkspace macros,
        Func<ProfileDocument>? getActiveProfile = null,
        Func<CancellationToken, Task<bool>>? saveProfileAsync = null,
        Action? refreshDeviceUi = null,
        IPerformanceMonitor? performanceMonitor = null,
        Func<PowerSourceKind>? currentPowerSource = null,
        RazerGamepadSessionFactory? gamepadSessionFactory = null,
        IRazerFeatureTransport? featureTransport = null)
    {
        _diagnosticLog = log;
        _razerHid = razerHid;
        _macros = macros;
        _getProfile = getActiveProfile;
        _saveProfile = saveProfileAsync;
        _refreshDeviceUi = refreshDeviceUi;
        _performanceMonitor = performanceMonitor;
        _currentPowerSource = currentPowerSource;
        _featureTransport = featureTransport ?? new RazerFeatureTransport();
        _gamepadSessions = gamepadSessionFactory ?? new RazerGamepadSessionFactory(_featureTransport);
        var dispatcher = Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread();
        _postToUi = dispatcher is null
            ? null
            : action =>
            {
                if (dispatcher.HasThreadAccess) action();
                else _ = dispatcher.TryEnqueue(() => action());
            };
        _monitorStands = new(CreateMonitorStandAsync,
            (stand, token) => stand.ApplyPersistedProfileAsync(_currentPowerSource?.Invoke() ?? PowerSourceKind.Unknown, token),
            error => _diagnosticLog.TryWrite("chroma", $"monitor stand init failed: {error}"));
        _pwmSessions = new(CreatePwmSessionAsync,
            (session, token) => ApplyPwmProfileCoreAsync(session, _currentPowerSource?.Invoke() ?? PowerSourceKind.Unknown,
                token, applyDefaultIfInactive: false),
            error => _diagnosticLog.TryWrite("thermal", $"PWM fan controller init failed: {error}"));
        _macros.SetAccessoryButtonInputHandler(HandleMonitorStandInput);
        RazerIot = new RazerIotWorkspace(
            message => _diagnosticLog.TryWrite("razer-iot", message),
            _getProfile,
            _saveProfile,
            _refreshDeviceUi);
    }
    public event PropertyChangedEventHandler? PropertyChanged;
    public RazerIotWorkspace RazerIot { get; }
    private RazerHeadsetAudioDeviceRowViewModel? _selectedHeadsetAudioDevice;
    private RazerHeadsetAudioViewModel? _selectedHeadsetAudio;
    private int _headsetSelectionVersion;
    private bool _disposed;
    private RazerHeadsetAudioConnection? _preferredHeadsetConnection;
    private readonly HeadsetAudioSessions _headsetSessions = new();
    private readonly Dictionary<RazerHeadsetAudioConnection, RazerHeadsetAudioViewModel> _headsetEditors = [];
    private RazerHeadsetAudioViewModel HeadsetEditor(HeadsetAudioSession session) => _headsetEditors[session.Connection];
    private long _lastHeadsetPowerCheck;
    private readonly Dictionary<string, long> _carolMaintenanceAt = new(StringComparer.OrdinalIgnoreCase);
    internal Action<string>? ForgetAccessoryDiagnostic { get; set; }

    public ObservableCollection<RazerHeadsetAudioDeviceRowViewModel> HeadsetAudioDevices { get; } = new();
    internal IReadOnlyList<RazerHeadsetAudioConnection> HeadsetAudioConnections => _headsetSessions.Connections;
    internal Func<RazerHeadsetAudioConnection, string>? HeadsetRuleProfileName { get; set; }
    internal Func<RazerKeyboardConnection, string>? KeyboardRuleProfileName { get; set; }
    internal Func<bool>? IsExternalLightingActive { get; set; }

    public RazerHeadsetAudioViewModel? SelectedHeadsetAudio
    {
        get => _selectedHeadsetAudio;
        private set => SetField(ref _selectedHeadsetAudio, value);
    }

    /// <summary>
    /// The selected studio-capable endpoint, or the first one before a page opens.
    /// </summary>
    internal RazerHeadsetAudioConnection? SelectedHeadsetAudioConnection =>
        _selectedHeadsetAudioDevice?.Connection is { } selected && SupportsStudio(selected)
            ? selected : HeadsetAudioConnections.FirstOrDefault(SupportsStudio);

    private bool SupportsStudio(RazerHeadsetAudioConnection connection) =>
        connection.HasControlInterface &&
        (connection.Transport == RazerHeadsetAudioTransport.Jolie64 ||
         connection.Transport == RazerHeadsetAudioTransport.KrakenBase37 &&
         _razerHid.FindKrakenConnection(connection) is { IsReady: true });

    internal Task RefreshHeadsetAudioAsync(CancellationToken cancellationToken) =>
        _headsetSessions.RunAsync(RefreshHeadsetAudioCoreAsync, cancellationToken, wait: true);

    private async Task RefreshHeadsetAudioCoreAsync(CancellationToken cancellationToken)
    {
        IReadOnlyList<RazerHeadsetAudioConnection> connections;
        try
        {
            connections = await RazerHeadsetAudioService.FindAllAsync(
                message => _diagnosticLog.TryWrite("headset-audio", message), cancellationToken);
        }
        catch (Exception exception) when (IsExpectedRuntimeException(exception))
        {
            _diagnosticLog.TryWrite("headset-audio", $"discovery failed: {exception}");
            return;
        }

        if (_disposed) return;

        foreach (var missing in _headsetSessions.MissingFrom(connections)) await RemoveHeadsetAsync(missing);

        foreach (var connection in connections)
        {
            try
            {
                if (_disposed) return;
                var connected = connection.HasControlInterface && connection.SupportsWirelessPowerSignal
                    ? await TryReadHeadsetPowerAsync(connection, cancellationToken) : null;
                if (_disposed) return;
                if (_headsetSessions.RecordPower(connection, connected) == false)
                {
                    await RemoveHeadsetAsync(connection);
                    continue;
                }
                await UpsertHeadsetAsync(connection, cancellationToken);
            }
            catch (Exception exception) when (IsExpectedRuntimeException(exception))
            {
                _diagnosticLog.TryWrite("headset-audio",
                    $"probe pid={connection.ProductId:X4} failed: {exception}");
            }
        }
    }

    private async Task UpsertHeadsetAsync(RazerHeadsetAudioConnection connection, CancellationToken cancellationToken)
    {
        if (_disposed) return;
        var row = HeadsetAudioDevices.FirstOrDefault(item =>
            StringComparer.OrdinalIgnoreCase.Equals(item.Connection.DevicePath, connection.DevicePath));
        if (row is not null && (row.Connection != connection ||
            _headsetSessions.Find(connection) is not { } existingSession ||
            !RazerHidSpecialLightingConnection.HasSameEndpoint(
                HeadsetEditor(existingSession).Lighting?.Connection, _razerHid.FindKrakenConnection(connection))))
        {
            await RemoveHeadsetAsync(row.Connection);
            row = null;
        }
        if (_disposed) return;
        if (row is null)
        {
            var candidate = new RazerHeadsetAudioViewModel(
                new OpenSynapse.App.Runtime.HeadsetAudioRuntime(connection,
                    message => _diagnosticLog.TryWrite("headset-audio", message)),
                connection, message => _diagnosticLog.TryWrite("headset-audio", message),
                _razerHid.CreateKrakenLighting(connection), _getProfile, _saveProfile,
                performanceMonitor: _performanceMonitor)
                { ProfileNameOverride = () => HeadsetRuleProfileName?.Invoke(connection) };
            if (!_headsetSessions.Add(connection, candidate.Runtime))
            {
                await candidate.Runtime.DisposeAsync();
                await candidate.DisposeAsync();
                return;
            }
            _headsetEditors.Add(connection, candidate);
            row = new RazerHeadsetAudioDeviceRowViewModel(connection);
            HeadsetAudioDevices.Add(row);
            _refreshDeviceUi?.Invoke();
        }
        else if (row.ProbeState is RazerHeadsetProbeState.Ready or RazerHeadsetProbeState.Partial)
        {
            return;
        }
        await ProbeHeadsetRowAsync(row, connection, cancellationToken);
        if (SelectedHeadsetAudio is null && _preferredHeadsetConnection is { } preferred &&
            SameHeadset(preferred, connection) && HeadsetAudioDevices.Contains(row))
        {
            await SelectHeadsetAudioAsync(row, cancellationToken);
        }
    }

    internal void TurnOffHeadsetLightingForShutdown(TimeSpan timeout)
    {
        var sessions = _headsetSessions.Active.Select(session => (Session: session, Editor: HeadsetEditor(session))).ToArray();
        foreach (var (session, _) in sessions) session.CancelOperations();
        var task = Task.Run(() => Task.WhenAll(sessions.Select(async item =>
        {
            var connection = item.Session.Connection;
            try
            {
                using var deadline = new CancellationTokenSource(timeout);
                // WM_ENDSESSION blocks the UI thread; never wait for a UI-owned session operation here.
                if (await item.Editor.TurnOffLightingForShutdownAsync(deadline.Token, fadeOut: false))
                {
                    _diagnosticLog.TryWrite(
                        "lighting-shutdown",
                        $"headset {connection.ProductId:X4} off request sent.");
                }
            }
            catch (Exception exception)
            {
                _diagnosticLog.TryWrite(
                    "lighting-shutdown",
                    $"headset {connection.ProductId:X4} off failed: {exception.Message}");
            }
        })));
        try
        {
            if (!task.Wait(timeout))
            {
                _diagnosticLog.TryWrite(
                    "lighting-shutdown",
                    $"headset off timed out after {timeout.TotalSeconds:0.#}s.");
            }
        }
        catch (AggregateException exception)
        {
            _diagnosticLog.TryWrite(
                "lighting-shutdown",
                $"headset off failed: {exception.GetBaseException().Message}");
        }
    }

    private async Task ProbeHeadsetRowAsync(
        RazerHeadsetAudioDeviceRowViewModel row,
        RazerHeadsetAudioConnection connection,
        CancellationToken cancellationToken)
    {
        if (_headsetSessions.Find(connection) is { } session &&
            await session.RunAsync(token => HeadsetEditor(session).LoadAsync(token), cancellationToken) &&
            HeadsetAudioDevices.Contains(row))
        {
            UpdateHeadsetRow(row, HeadsetEditor(session));
        }
    }

    private void UpdateHeadsetRow(RazerHeadsetAudioDeviceRowViewModel row, RazerHeadsetAudioViewModel probe)
    {
        row.SetProbeResult(probe.ProbeState, probe.CapabilityText, probe.ErrorText, probe.BatteryPercent);
        if (row.SetEdition(probe.EditionId)) _refreshDeviceUi?.Invoke();
    }

    private async Task RemoveHeadsetAsync(RazerHeadsetAudioConnection connection)
    {
        _carolMaintenanceAt.Remove(connection.DevicePath);
        var row = HeadsetAudioDevices.FirstOrDefault(item =>
            StringComparer.OrdinalIgnoreCase.Equals(item.Connection.DevicePath, connection.DevicePath));
        var stopped = _headsetSessions.RemoveAsync(connection.DevicePath);
        if (row is not null) HeadsetAudioDevices.Remove(row);
        if (StringComparer.OrdinalIgnoreCase.Equals(
            _selectedHeadsetAudioDevice?.Connection.DevicePath, connection.DevicePath))
        {
            _headsetSelectionVersion++;
            _selectedHeadsetAudioDevice = null;
            SelectedHeadsetAudio = null;
        }
        try { await stopped; }
        finally { if (_headsetEditors.Remove(connection, out var editor)) await editor.DisposeAsync(); }
        ForgetAccessoryDiagnostic?.Invoke("headset-audio:" + connection.DevicePath);
        if (row is not null) _refreshDeviceUi?.Invoke();
    }

    internal void RequestThxRecovery()
    {
        foreach (var session in _headsetSessions.Active) session.RequestThxRecovery();
    }

    internal Task PollHeadsetPowerAsync(CancellationToken token) => PollHeadsetPowerAsync(token, thxOnly: false);

    internal Task PollHeadsetPowerAsync(CancellationToken cancellationToken, bool thxOnly)
    {
        if (_disposed || Environment.TickCount64 - _lastHeadsetPowerCheck < 5000 ||
            SelectedHeadsetAudio is { IsBusy: true }) return Task.CompletedTask;
        return _headsetSessions.RunAsync(token => PollHeadsetPowerCoreAsync(token, thxOnly), cancellationToken, wait: false);
    }

    private async Task PollHeadsetPowerCoreAsync(CancellationToken cancellationToken, bool thxOnly)
    {
        _lastHeadsetPowerCheck = Environment.TickCount64;
        foreach (var (connection, previous) in _headsetSessions.Receivers)
        {
            if (_disposed) return;
            if (thxOnly && !WindowsThxHeadsetController.IsSupported(connection.ProductId)) continue;
            try
            {
                var connected = await TryReadHeadsetPowerAsync(connection, cancellationToken);
                if (_disposed) return;
                if (connected is null) continue;
                if (connected == false) await RemoveHeadsetAsync(connection);
                else if (previous != true)
                {
                    await _razerHid.ResetSpecialLightingSessionAsync(connection.DevicePath, cancellationToken);
                    await UpsertHeadsetAsync(connection, cancellationToken);
                }
                if (_disposed) return;
                _headsetSessions.RecordPower(connection, connected);
                if (connected == true && !thxOnly) await MaintainCarolPowerAsync(connection, cancellationToken);
                if (connected == true) await RecoverThxAsync(connection, cancellationToken);
            }
            catch (Exception exception) when (IsExpectedRuntimeException(exception))
            {
                _diagnosticLog.TryWrite("headset-audio",
                    $"power refresh pid={connection.ProductId:X4} failed: {exception.Message}");
            }
        }
        foreach (var connection in HeadsetAudioConnections.Where(c => !c.SupportsWirelessPowerSignal))
            await RecoverThxAsync(connection, cancellationToken);
        if (!thxOnly) await RefreshSelectedHeadsetBatteryAsync(cancellationToken);
    }

    private async Task RecoverThxAsync(RazerHeadsetAudioConnection connection, CancellationToken token)
    {
        if (!connection.HasControlInterface || !WindowsThxHeadsetController.IsSupported(connection.ProductId) ||
            _headsetSessions.Find(connection) is not { } session) return;
        try
        {
            await session.RecoverThxIfPendingAsync(
                () => _headsetEditors.GetValueOrDefault(connection)?.IsBusy == true, async (reset, ct) =>
                {
                    var editor = _headsetEditors.GetValueOrDefault(connection);
                    if (editor?.SkipThxRecovery == true) return true;
                    var document = _getProfile?.Invoke();
                    if (document is not null && HeadsetRuleProfileName?.Invoke(connection) is { } name &&
                        document.Profiles.ContainsKey(name) && name != document.ActiveProfileName)
                        document = DeviceProfileSelection.For(document, name);
                    var desired = document is null ? null : ProfileResolver.Resolve(document,
                        HeadsetAudioRuntime.CreateProfileDescriptor(connection),
                        _currentPowerSource?.Invoke() ?? PowerSourceKind.Unknown).Headset.ThxSpatialEnabled;
                    return await session.Runtime.RecoverThxAsync(desired, reset, ct,
                        () => editor?.CanAcceptThxRecovery != false, status => editor?.AcceptThxRecovery(status));
                }, token);
        }
        catch (Exception e) when (IsExpectedRuntimeException(e))
        {
            _diagnosticLog.TryWrite("headset-audio", $"THX recovery pid={connection.ProductId:X4} failed: {e.Message}");
        }
    }

    internal async Task RefreshSelectedHeadsetBatteryAsync(CancellationToken cancellationToken = default)
    {
        if (SelectedHeadsetAudio is not { } selected || _selectedHeadsetAudioDevice is not { } row ||
            _headsetSessions.Find(selected.Connection) is not { } session) return;
        await session.RunAsync(token => HeadsetEditor(session).RefreshBatteryStateAsync(token), cancellationToken);
        if (!ReferenceEquals(SelectedHeadsetAudio, selected) ||
            !ReferenceEquals(_selectedHeadsetAudioDevice, row)) return;
        row.SetProbeResult(row.ProbeState, row.CapabilityText, row.Error, selected.BatteryPercent);
    }

    private async Task<bool?> TryReadHeadsetPowerAsync(
        RazerHeadsetAudioConnection connection,
        CancellationToken cancellationToken)
    {
        if (!connection.SupportsWirelessPowerSignal)
        {
            return null;
        }

        try
        {
            return await Task.Run(() => ReadWirelessPowerAsync(connection, cancellationToken),
                cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception) when (IsExpectedRuntimeException(exception))
        {
            _diagnosticLog.TryWrite("headset-audio", $"power check failed: {exception.Message}");
            return null;
        }
    }

    private async Task<bool?> ReadWirelessPowerAsync(
        RazerHeadsetAudioConnection connection,
        CancellationToken cancellationToken)
    {
        void Diagnostic(string message) => _diagnosticLog.TryWrite("headset-audio", message);

        switch (connection.Transport)
        {
            case RazerHeadsetAudioTransport.Protocol25Feature65 when RazerCarolAudioProtocol.IsSupported(connection.ProductId):
                return await OpenCarolService(connection).TryReadCarolLinkStatusAsync(cancellationToken).ConfigureAwait(false);
            case RazerHeadsetAudioTransport.NxpSerial:
                await using (var nxp = new RazerNxpHeadsetService(connection.DevicePath, Diagnostic))
                {
                    return await nxp.TryReadLinkStatusAsync(cancellationToken).ConfigureAwait(false);
                }
            case RazerHeadsetAudioTransport.AvneraFeature65:
                await using (var avnera = new RazerAvneraHeadsetService(
                    connection.DevicePath, Diagnostic, connection.FeatureReportByteLength, connection.ProductId))
                {
                    return await avnera.TryReadLinkStatusAsync(cancellationToken).ConfigureAwait(false);
                }
            case RazerHeadsetAudioTransport.Gip60:
                await using (var gip = new RazerGipHeadsetService(connection, Diagnostic))
                {
                    return await gip.TryReadLinkStatusAsync(cancellationToken).ConfigureAwait(false);
                }
            case RazerHeadsetAudioTransport.Valkyrie64:
            case RazerHeadsetAudioTransport.Billie64:
                if (RazerValkyrieHeadsetService.IsReadBackedOff(connection.DevicePath)) return null;
                await using (var valkyrie = new RazerValkyrieHeadsetService(
                    connection.ProductId, connection.DevicePath, Diagnostic))
                {
                    return await valkyrie.TryReadWirelessConnectionAsync(cancellationToken).ConfigureAwait(false);
                }
            default:
                await using (var mxic = new RazerMxicHeadsetService(
                    connection.ProductId, connection.DevicePath, Diagnostic, connection.ContainerId))
                {
                    return await mxic.TryReadWirelessConnectionAsync(cancellationToken).ConfigureAwait(false);
                }
        }
    }

    private RazerHeadsetAudioService OpenCarolService(RazerHeadsetAudioConnection connection) =>
        new(_featureTransport, connection.DevicePath, TimeSpan.FromMilliseconds(20),
            message => _diagnosticLog.TryWrite("headset-audio", message), connection.Transport, connection.ProductId);

    private async Task MaintainCarolPowerAsync(RazerHeadsetAudioConnection connection, CancellationToken cancellationToken)
    {
        if (!RazerCarolAudioProtocol.IsSupported(connection.ProductId) ||
            _headsetSessions.Find(connection) is not { } session ||
            _carolMaintenanceAt.TryGetValue(connection.DevicePath, out var last) && Environment.TickCount64 - last < 10_000)
            return;
        _carolMaintenanceAt[connection.DevicePath] = Environment.TickCount64;
        try
        {
            await session.RunAsync(token => OpenCarolService(connection).MaintainCarolPowerAsync(token), cancellationToken);
        }
        catch (Exception exception) when (IsExpectedRuntimeException(exception))
        {
            _diagnosticLog.TryWrite("headset-audio", $"Carol power maintenance failed: {exception.Message}");
        }
    }

    public async Task SelectHeadsetAudioAsync(
        RazerHeadsetAudioDeviceRowViewModel row,
        CancellationToken cancellationToken = default)
    {
        if (_disposed || !HeadsetAudioDevices.Contains(row) ||
            _headsetSessions.Find(row.Connection) is not { } session) return;
        _preferredHeadsetConnection = row.Connection;
        if (ReferenceEquals(SelectedHeadsetAudio, HeadsetEditor(session)) &&
            row.ProbeState is RazerHeadsetProbeState.Ready or RazerHeadsetProbeState.Partial) return;

        var selectionVersion = ++_headsetSelectionVersion;
        _selectedHeadsetAudioDevice = row;
        var selected = HeadsetEditor(session);
        SelectedHeadsetAudio = selected;
        if (row.ProbeState is not (RazerHeadsetProbeState.Ready or RazerHeadsetProbeState.Partial))
            await session.RunAsync(token => HeadsetEditor(session).LoadAsync(token, forceRetry: true), cancellationToken);
        // A device refresh can clear the selection while LoadAsync runs.
        if (!cancellationToken.IsCancellationRequested && selectionVersion == _headsetSelectionVersion &&
            ReferenceEquals(SelectedHeadsetAudio, selected))
        {
            UpdateHeadsetRow(row, selected);
        }
    }

    internal async Task RefreshSelectedHeadsetAudioAsync(CancellationToken cancellationToken = default)
    {
        if (SelectedHeadsetAudio is not { } selected) return;
        if (_headsetSessions.Find(selected.Connection) is not { } session) return;
        await session.RunAsync(token => HeadsetEditor(session).LoadAsync(token, forceRetry: true), cancellationToken);
        if (ReferenceEquals(SelectedHeadsetAudio, selected) &&
            _selectedHeadsetAudioDevice is { } row)
        {
            UpdateHeadsetRow(row, selected);
        }
    }

    internal Task RunHeadsetOperationAsync(RazerHeadsetAudioViewModel target,
        Func<RazerHeadsetAudioViewModel, CancellationToken, Task> action, CancellationToken cancellationToken) =>
        _headsetSessions.Find(target.Connection) is { } session &&
        ReferenceEquals(HeadsetEditor(session), target)
            ? session.RunAsync(token => action(target, token), cancellationToken) : Task.CompletedTask;

    private RazerKeyboardDeviceRowViewModel? _selectedKeyboardDevice;
    private RazerKeyboardViewModel? _selectedKeyboard;
    private RazerKeyboardConnection[] _keyboardConnections = [];
    private readonly ConcurrentDictionary<string, byte> _wirelessIdleKeyboards =
        new(StringComparer.OrdinalIgnoreCase);

    public ObservableCollection<RazerKeyboardDeviceRowViewModel> KeyboardDevices { get; } = new();

    /// <summary>Thread-safe snapshot read by the input hook and output routers.</summary>
    internal bool HasWirelessIdleKeyboard => !_wirelessIdleKeyboards.IsEmpty;

    internal bool IsKeyboardWirelessIdle(string instanceId) =>
        !string.IsNullOrWhiteSpace(instanceId) && _wirelessIdleKeyboards.ContainsKey(instanceId);

    /// <summary>
    /// A background-safe snapshot for services that must not read the bound
    /// ObservableCollection while the device page is being rebuilt.
    /// </summary>
    internal IReadOnlyList<RazerKeyboardConnection> KeyboardConnections =>
        Volatile.Read(ref _keyboardConnections);

    public RazerKeyboardViewModel? SelectedKeyboard
    {
        get => _selectedKeyboard;
        private set
        {
            if (ReferenceEquals(_selectedKeyboard, value)) return;
            _selectedKeyboard?.CancelOnboardMacroRecording();
            SetField(ref _selectedKeyboard, value);
        }
    }

    internal async Task RefreshKeyboardsAsync(CancellationToken cancellationToken)
    {
        IReadOnlyList<RazerKeyboardConnection> connections;
        try
        {
            connections = await RazerKeyboardService.FindAllAsync(
                message => _diagnosticLog.TryWrite("keyboard", message), cancellationToken);
        }
        catch (Exception exception) when (IsExpectedRuntimeException(exception))
        {
            _diagnosticLog.TryWrite("keyboard", $"discovery failed: {exception}");
            return;
        }

        Volatile.Write(ref _keyboardConnections, connections.ToArray());
        if (connections.Count == 0)
        {
            if (KeyboardDevices.Count == 0 && SelectedKeyboard is null) return;
            foreach (var row in KeyboardDevices)
            {
                row.Detail.Shutdown();
                UpdateTrackedKeyboardIdle(row.Connection, idle: false);
            }
            KeyboardDevices.Clear();
            _selectedKeyboardDevice = null;
            SelectedKeyboard = null;
            return;
        }

        if (KeyboardDevices.Count == connections.Count &&
            KeyboardDevices.Zip(connections).All(pair =>
                StringComparer.OrdinalIgnoreCase.Equals(
                    pair.First.Connection.DevicePath, pair.Second.DevicePath) &&
                pair.First.Connection.ProductId == pair.Second.ProductId))
        {
            // Discovery is event-driven, so refresh the existing keyboard state here
            // instead of rebuilding the row when a wireless deck wakes or sleeps.
            foreach (var row in KeyboardDevices)
            {
                await row.Detail.RefreshWirelessStateAsync(force: true, cancellationToken)
                    .ConfigureAwait(true);
            }
            return;
        }

        var selectedPath = _selectedKeyboardDevice?.Connection.DevicePath;
        foreach (var row in KeyboardDevices)
        {
            row.Detail.Shutdown();
            UpdateTrackedKeyboardIdle(row.Connection, idle: false);
        }
        KeyboardDevices.Clear();
        foreach (var connection in connections)
        {
            var row = new RazerKeyboardDeviceRowViewModel(
                connection,
                message => _diagnosticLog.TryWrite("keyboard", message),
                _getProfile,
                _saveProfile,
                _performanceMonitor)
            {
                Detail =
                {
                    Onboard = { LocalMacroProvider = () => _macros.Items.Select(macro => macro.Definition).ToArray() },
                    SoftwareMacroBinder = _macros.TryApplyMacroBindingAsync,
                    SoftwareMacroClearer = _macros.TryClearMacroTriggerAsync,
                    PrivateKeyReader = _macros.GetPrivateKeyReaderCompletionAsync,
                    ProfileNameOverride = () => KeyboardRuleProfileName?.Invoke(connection),
                    IsExternalLightingActive = () => IsExternalLightingActive?.Invoke() == true,
                },
            };
            row.Detail.PropertyChanged += (_, args) =>
            {
                if (args.PropertyName == nameof(RazerKeyboardViewModel.IsWirelessIdle))
                {
                    UpdateTrackedKeyboardIdle(connection, row.Detail.IsWirelessIdle);
                }
            };
            UpdateTrackedKeyboardIdle(connection, row.Detail.IsWirelessIdle);
            KeyboardDevices.Add(row);
        }

        _selectedKeyboardDevice = KeyboardDevices.FirstOrDefault(row =>
            StringComparer.OrdinalIgnoreCase.Equals(row.Connection.DevicePath, selectedPath));
        SelectedKeyboard = _selectedKeyboardDevice?.Detail;
        foreach (var row in KeyboardDevices)
        {
            await row.EnsureLoadedAsync(cancellationToken);
        }
    }

    internal async Task RefreshKeyboardStatesAsync(CancellationToken cancellationToken)
    {
        foreach (var row in KeyboardDevices.ToArray())
        {
            cancellationToken.ThrowIfCancellationRequested();
            await row.Detail.RefreshWirelessStateAsync(force: false, cancellationToken)
                .ConfigureAwait(true);
        }
    }

    private void UpdateTrackedKeyboardIdle(RazerKeyboardConnection connection, bool idle)
    {
        var studioId = StudioKeyboardCatalog.CreateConnection(connection)?.InstanceId;
        if (idle)
        {
            if (!string.IsNullOrWhiteSpace(connection.DevicePath))
                _wirelessIdleKeyboards.TryAdd(connection.DevicePath, 0);
            if (!string.IsNullOrWhiteSpace(studioId))
                _wirelessIdleKeyboards.TryAdd(studioId, 0);
            return;
        }
        _wirelessIdleKeyboards.TryRemove(connection.DevicePath, out _);
        if (!string.IsNullOrWhiteSpace(studioId))
            _wirelessIdleKeyboards.TryRemove(studioId, out _);
    }

    public async Task SelectKeyboardAsync(
        RazerKeyboardDeviceRowViewModel row,
        CancellationToken cancellationToken = default)
    {
        _selectedKeyboardDevice = row;
        SelectedKeyboard = row.Detail;
        await row.EnsureLoadedAsync(cancellationToken);
    }

    private int _chromaSelectionVersion;
    private RazerChromaDeviceRowViewModel? _selectedChromaDevice;
    private RazerChromaViewModel? _selectedChroma;

    public ObservableCollection<RazerChromaDeviceRowViewModel> ChromaDevices { get; } = new();

    public RazerChromaViewModel? SelectedChroma
    {
        get => _selectedChroma;
        private set => SetField(ref _selectedChroma, value);
    }

    internal async Task RefreshChromaAsync(CancellationToken cancellationToken)
    {
        if (_disposed) return;
        IReadOnlyList<RazerChromaDeviceConnection> connections;
        try
        {
            connections = await RazerChromaStandardService.FindAllAsync(
                message => _diagnosticLog.TryWrite("chroma", message), cancellationToken,
                _razerHid.Devices.Select(row => row.Connection).ToArray());
        }
        catch (Exception exception) when (IsExpectedRuntimeException(exception))
        {
            _diagnosticLog.TryWrite("chroma", $"discovery failed: {exception}");
            return;
        }

        await _monitorStands.SyncAsync(connections.Where(c => c.ProductId is 0x0F59 or 0x0F5A).ToArray(), cancellationToken);
        await _pwmSessions.SyncAsync(connections.Where(c => c.ProductId == RazerThermalAccessoryProtocol.PwmProductId).ToArray(), cancellationToken);
        if (_disposed) return;

        if (connections.Count == 0)
        {
            if (ChromaDevices.Count == 0 && SelectedChroma is null) return;
            ChromaDevices.Clear();
            _selectedChromaDevice = null;
            await ClearSelectedChromaAsync().ConfigureAwait(true);
            return;
        }

        if (ChromaDevices.Count == connections.Count &&
            ChromaDevices.Zip(connections).All(pair =>
                pair.First.Connection == pair.Second))
        {
            return;
        }

        var selectedConnection = _selectedChromaDevice?.Connection;
        ChromaDevices.Clear();
        foreach (var connection in connections)
        {
            ChromaDevices.Add(new RazerChromaDeviceRowViewModel(connection));
        }

        _selectedChromaDevice = ChromaDevices.FirstOrDefault(row =>
            row.Connection == selectedConnection);
        if (_selectedChromaDevice is null)
        {
            await ClearSelectedChromaAsync().ConfigureAwait(true);
        }
    }

    public async Task SelectChromaAsync(
        RazerChromaDeviceRowViewModel row,
        CancellationToken cancellationToken = default, CancellationToken selectionToken = default)
    {
        if (_disposed || selectionToken.IsCancellationRequested || !ChromaDevices.Contains(row)) return;
        var version = ++_chromaSelectionVersion;
        if (SelectedChroma?.Connection == row.Connection) return;
        MonitorStandButtonViewModel? monitorStand = null;
        if (row.Connection.ProductId is 0x0F59 or 0x0F5A)
        {
            monitorStand = await _monitorStands.GetAsync(row.Connection, cancellationToken)
                .ConfigureAwait(true);
        }
        RazerPwmThermalRuntime? pwmRuntime = null;
        if (row.Connection.ProductId == RazerThermalAccessoryProtocol.PwmProductId)
        {
            var session = await _pwmSessions.GetAsync(row.Connection, cancellationToken)
                .ConfigureAwait(true);
            pwmRuntime = session?.Runtime;
        }
        if (selectionToken.IsCancellationRequested || cancellationToken.IsCancellationRequested ||
            version != _chromaSelectionVersion || !ChromaDevices.Contains(row)) return;
        var previous = SelectedChroma;
        var selected = new RazerChromaViewModel(
            row.Connection,
            message => _diagnosticLog.TryWrite("chroma", message),
            _razerHid.SpecialLightingService,
            _getProfile,
            _saveProfile,
            _performanceMonitor,
            monitorStand,
            pwmRuntime,
            _currentPowerSource);
        _selectedChromaDevice = row;
        SelectedChroma = selected;
        if (previous is not null)
        {
            await previous.DisposeAsync().ConfigureAwait(true);
        }
        if (ReferenceEquals(SelectedChroma, selected)) await selected.LoadAsync(cancellationToken);
    }

    internal bool HasMonitorStandControllers => !_monitorStands.IsEmpty;
    internal bool HasPwmControllers => !_pwmSessions.IsEmpty;

    internal Task RefreshRazerIotAsync(CancellationToken cancellationToken) =>
        RazerIot.ScanAsync(cancellationToken);

    [NotProfileScoped]
    internal async Task ApplyMonitorStandProfilesAsync(
        PowerSourceKind powerSource,
        CancellationToken cancellationToken)
    {
        foreach (var controller in _monitorStands.Values.ToArray())
        {
            try
            {
                await controller.ApplyPersistedProfileAsync(powerSource, cancellationToken)
                    .ConfigureAwait(true);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception exception) when (IsExpectedRuntimeException(exception))
            {
                _diagnosticLog.TryWrite(
                    "chroma", $"monitor stand profile apply failed: {exception.Message}");
            }
        }
    }

    [NotProfileScoped]
    internal async Task ApplyPwmProfilesAsync(
        PowerSourceKind powerSource,
        CancellationToken cancellationToken)
    {
        foreach (var session in _pwmSessions.Values.ToArray())
        {
            try
            {
                await ApplyPwmProfileCoreAsync(
                    session,
                    powerSource,
                    cancellationToken,
                    applyDefaultIfInactive: true).ConfigureAwait(true);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception exception) when (IsExpectedRuntimeException(exception))
            {
                _diagnosticLog.TryWrite(
                    "thermal", $"PWM fan profile apply failed: {exception.Message}");
            }
        }
    }

    private Task<MonitorStandButtonViewModel?> CreateMonitorStandAsync(
        RazerChromaDeviceConnection connection, CancellationToken token) =>
        Task.FromResult<MonitorStandButtonViewModel?>(new MonitorStandButtonViewModel(
            connection,
            message => _diagnosticLog.TryWrite("chroma", message),
            _getProfile,
            _saveProfile,
            getMacros: _macros.GetMonitorStandMacroOptions,
            playMacro: _macros.PlayMonitorStandMacroAsync,
            postToUi: _postToUi));

    private async Task<RazerPwmThermalSession?> CreatePwmSessionAsync(
        RazerChromaDeviceConnection connection, CancellationToken token)
    {
        void Diagnostic(string message) => _diagnosticLog.TryWrite("thermal", message);
        var service = await RazerThermalAccessoryService.ConnectAsync(
            connection.ProductId, connection.InstanceId, Diagnostic, token);
        if (service is null)
        {
            Diagnostic("PWM fan controller control channel was not found.");
            return null;
        }
        try
        {
            var key = await ResolvePwmDeviceKeyAsync(connection, token);
            token.ThrowIfCancellationRequested();
            var runtime = new RazerPwmThermalRuntime(service, CreateCpuTemperatureSampler(), diagnostic: Diagnostic);
            return new(connection, runtime, key);
        }
        catch
        {
            await service.DisposeAsync();
            throw;
        }
    }

    private Func<CancellationToken, ValueTask<double?>>? CreateCpuTemperatureSampler()
    {
        if (_performanceMonitor is null) return null;
        var monitor = _performanceMonitor;
        return async token =>
        {
            var (cpu, _) = await monitor.SampleTemperaturesAsync(
                includeCpu: true, includeGpu: false, token).ConfigureAwait(false);
            return cpu;
        };
    }

    private async Task<string> ResolvePwmDeviceKeyAsync(
        RazerChromaDeviceConnection connection,
        CancellationToken cancellationToken)
    {
        try
        {
            var service = new RazerChromaStandardService(
                _featureTransport,
                connection.DevicePath,
                TimeSpan.FromMilliseconds(20),
                message => _diagnosticLog.TryWrite("thermal", message),
                connection.Channel,
                connection.ProductId);
            var state = await service.ReadStateAsync(cancellationToken).ConfigureAwait(true);
            if (!string.IsNullOrWhiteSpace(state.SerialNumber))
            {
                return state.SerialNumber.Trim();
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception) when (IsExpectedRuntimeException(exception))
        {
            _diagnosticLog.TryWrite(
                "thermal", $"PWM fan controller identity read failed: {exception.Message}");
        }
        return $"1532:{connection.ProductId:X4}";
    }

    [NotProfileScoped]
    private async Task ApplyPwmProfileCoreAsync(
        RazerPwmThermalSession session,
        PowerSourceKind powerSource,
        CancellationToken cancellationToken,
        bool applyDefaultIfInactive)
    {
        if (_getProfile?.Invoke() is not { } document) return;
        var active = ActiveProfileDefinition(document);
        var powerLayer = powerSource switch
        {
            PowerSourceKind.FullPowerAdapter => active.PluggedIn,
            PowerSourceKind.LowPowerAdapter => active.LowPowerAdapter,
            PowerSourceKind.Battery => active.OnBattery,
            _ => null,
        };
        var deviceSettings = FindProfileDevice(active, session.DeviceKey);
        var explicitConfigured =
            RazerPwmThermalDefaults.IsExplicitlyConfigured(powerLayer?.Thermal) ||
            RazerPwmThermalDefaults.IsExplicitlyConfigured(deviceSettings?.Thermal) ||
            RazerPwmThermalDefaults.IsExplicitlyConfigured(active.Global?.Thermal);
        if (!explicitConfigured &&
            !(applyDefaultIfInactive && session.Runtime.HasAppliedSettings))
        {
            return;
        }

        var target = explicitConfigured
            ? ProfileResolver.ResolveWithDeviceKey(
                document,
                new DeviceDescriptor(
                    session.Connection.DevicePath,
                    session.Connection.Name,
                    0x1532,
                    session.Connection.ProductId,
                    DeviceAccessState.Available,
                    DeviceCapabilityState.PendingValidation,
                    65,
                    0,
                    0,
                    "thermal",
                    DeviceCategory.Accessory,
                    session.Connection.InstanceId),
                powerSource,
                session.DeviceKey).Thermal
            : RazerPwmThermalDefaults.Create();
        await session.Runtime.ApplySettingsAsync(target, cancellationToken).ConfigureAwait(true);
    }

    private static ProfileDefinition ActiveProfileDefinition(ProfileDocument document)
    {
        if (document.Profiles.TryGetValue(document.ActiveProfileName, out var active) &&
            active is not null)
        {
            return active;
        }
        return new ProfileDefinition
        {
            Global = document.Global,
            Devices = document.Devices,
            PluggedIn = document.PluggedIn,
            LowPowerAdapter = document.LowPowerAdapter,
            OnBattery = document.OnBattery,
        };
    }

    private static DeviceProfileSettings? FindProfileDevice(
        ProfileDefinition profile,
        string deviceKey)
    {
        if (profile.Devices.TryGetValue(deviceKey, out var exact))
        {
            return exact;
        }
        foreach (var pair in profile.Devices)
        {
            if (StringComparer.OrdinalIgnoreCase.Equals(pair.Key, deviceKey))
            {
                return pair.Value;
            }
        }
        return null;
    }

    private bool HandleMonitorStandInput(MacroInput input, bool isDown, bool isCancellation)
    {
        if (input.Kind != MacroInputKind.RazerKey ||
            input.DeviceId is not (0x0F59 or 0x0F5A) ||
            input.RazerKeyCode != RazerMonitorStandDefaults.ButtonKeyCode)
        {
            return false;
        }
        var controller = _monitorStands.FindForInput(input.DeviceId, input.InstanceId);
        // Consume the stand key even during discovery so it never leaks into a
        // generic macro trigger or double-executes with the default action.
        controller?.HandleInput(input, isDown, isCancellation);
        return true;
    }

    private async Task ClearSelectedChromaAsync()
    {
        var stale = SelectedChroma;
        SelectedChroma = null;
        if (stale is not null)
        {
            await stale.DisposeAsync().ConfigureAwait(true);
        }
    }

    public async ValueTask DisposeAsync()
    {
        _disposed = true;
        _chromaSelectionVersion++;
        _macros.SetAccessoryButtonInputHandler(null);
        var stands = _monitorStands.DisposeAsync().AsTask();
        var pwm = _pwmSessions.DisposeAsync().AsTask();
        var headsets = _headsetSessions.StopAsync();
        foreach (var row in KeyboardDevices) row.Detail.Shutdown();
        _wirelessIdleKeyboards.Clear();
        _headsetSelectionVersion++;
        _selectedHeadsetAudioDevice = null;
        SelectedHeadsetAudio = null;
        try { await Task.WhenAll(headsets, stands, pwm, ClearSelectedChromaAsync(), RazerIot.DisposeAsync().AsTask()); }
        finally
        {
            var editors = _headsetEditors.Values.ToArray();
            _headsetEditors.Clear();
            await Task.WhenAll(editors.Select(editor => editor.DisposeAsync().AsTask()));
        }
    }

    private static bool SameHeadset(RazerHeadsetAudioConnection left, RazerHeadsetAudioConnection right) =>
        left.ProductId == right.ProductId &&
        (Guid.TryParse(left.ContainerId, out var leftId) && Guid.TryParse(right.ContainerId, out var rightId)
            ? leftId == rightId
            : !string.IsNullOrWhiteSpace(left.PhysicalDeviceKey) && !string.IsNullOrWhiteSpace(right.PhysicalDeviceKey)
                ? StringComparer.OrdinalIgnoreCase.Equals(left.PhysicalDeviceKey, right.PhysicalDeviceKey)
                : StringComparer.OrdinalIgnoreCase.Equals(left.DevicePath, right.DevicePath));

    private static bool IsExpectedRuntimeException(Exception exception) =>
        RuntimeErrors.IsExpected(exception) ||
        exception is InvalidDataException or TimeoutException or
            System.Runtime.InteropServices.COMException;

    private void SetField<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return;
        field = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }
}
