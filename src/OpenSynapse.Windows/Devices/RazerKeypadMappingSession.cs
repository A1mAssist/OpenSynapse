using OpenSynapse.Core.Macros;
using OpenSynapse.Core.Storage;
using OpenSynapse.Windows.Input;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.Windows.Devices;

internal sealed partial class RazerKeypadMappingSession : IAsyncDisposable
{
    private static readonly uint[] MouseHooks = [0x00000030, 0x00780400, 0xFF880400];
    private readonly RazerFilterInputHost? _filter;
    private readonly RazerLegacyKeypadInputHost? _legacy;
    private readonly RazerKeypadAnalogInput? _analog;
    private readonly IRazerFeatureTransport? _modeTransport;
    private readonly BladeRecoveryClient? _recovery;
    private readonly RazerFilterMacroInputSink? _sink;
    private readonly Action<string>? _log;
    private readonly object _disposeGate = new();
    private Task? _disposeTask;
    private volatile Exception? _failure;

    internal RazerKeypadMappingSession(string devicePath, RazerKeypadMappingRuntime runtime,
        RazerLegacyMouseMappingControl? ouroboros = null, string ouroborosSnapshot = "",
        string legacyMouseHardwareSnapshot = "")
    {
        DevicePath = devicePath;
        Runtime = runtime;
        _legacyMouse = ouroboros;
        _legacyMouseSnapshot = ouroborosSnapshot;
        _legacyMouseHardwareSnapshot = legacyMouseHardwareSnapshot;
    }

    private RazerKeypadMappingSession(
        string devicePath,
        RazerKeypadMappingRuntime runtime,
        RazerFilterInputHost? filter,
        BladeRecoveryClient recovery,
        RazerFilterMacroInputSink? sink,
        Action<string>? log,
        RazerLegacyKeypadInputHost? legacy = null,
        RazerKeypadAnalogInput? analog = null,
        IRazerFeatureTransport? modeTransport = null,
        RazerLegacyMouseMappingControl? ouroboros = null, string ouroborosSnapshot = "")
        : this(devicePath, runtime, ouroboros, ouroborosSnapshot)
    {
        _filter = filter;
        _legacy = legacy;
        _analog = analog;
        _modeTransport = modeTransport;
        _recovery = recovery;
        _sink = sink;
        _log = log;
    }

    internal string DevicePath { get; }
    internal RazerKeypadMappingRuntime Runtime { get; }

    internal void RequireRunning()
    {
        if (_failure is { } failure)
            throw new RazerKeypadMappingUnavailableException(RazerKeypadMappingUnavailableReason.Stopped,
                "Keypad input mapping stopped. Rescan the device to reconnect.", failure);
        if (_disposeTask is not null)
            throw new RazerKeypadMappingUnavailableException(RazerKeypadMappingUnavailableReason.Stopped,
                "Keypad input mapping is stopping.");
    }

    internal static async Task<RazerKeypadMappingSession> StartAsync(
        RazerHidDeviceConnection connection,
        IRazerFeatureTransport transport,
        IReadOnlyList<RazerHidButtonAssignment> assignments,
        Action<MacroInput, bool, bool> onInput,
        Action<string>? log,
        CancellationToken cancellationToken,
        RazerKeypadKeymapSet? keymaps = null,
        IRazerVirtualGamepadOutput? virtualGamepad = null,
        IMacroInputSink? mappingInputFallback = null)
    {
        var featurePath = connection.DevicePath!;
        var useAnalogInput = connection.Definition.ProductId == RazerKeypadInputCatalog.ProductId;
        var gamepadOutput = useAnalogInput
            ? virtualGamepad ?? new RazerViGEmVirtualGamepadOutput()
            : null;
        var keyboard = connection.UsesHostKeyboard;
        var keyboardHooks = keyboard ? RazerHostKeyboard.Hooks(connection.Definition.ProductId, assignments)
            : RazerKeypadInputCatalog.GetKeyboardHooks(connection.Definition.ProductId);
        var mouseHooks = !keyboard && RazerKeypadInputCatalog.HasWheel(connection.Definition.ProductId) ? MouseHooks : [];
        var legacyControl = RazerKeypadInputCatalog.IsLegacy(connection.Definition.ProductId)
            ? await Task.Run(() => RazerLegacyKeypadControl.Discover(featurePath,
                connection.Definition.ProductId, cancellationToken), cancellationToken).ConfigureAwait(false)
            : null;
        var filterPath = keyboard ? await RazerHostKeyboard.RequireFilterAsync(connection, cancellationToken).ConfigureAwait(false)
            : legacyControl?.Identity.Path ??
            await RazerFilterEndpointDiscovery.DiscoverProduct710ForFeatureAsync(
                featurePath, connection.Definition.ProductId, cancellationToken).ConfigureAwait(false)
            ?? throw new RazerKeypadMappingUnavailableException(RazerKeypadMappingUnavailableReason.DriverMissing,
                "Keypad mapping requires the Razer device filter driver. No RZCONTROL endpoint matched this device instance.");
        var recoveryPath = Path.Combine(AppContext.BaseDirectory, "OpenSynapse.RecoveryHost.exe");
        if (!File.Exists(recoveryPath))
            throw new RazerKeypadMappingUnavailableException(RazerKeypadMappingUnavailableReason.RecoveryMissing,
                "OpenSynapse.RecoveryHost.exe is missing. Repair the OpenSynapse installation before enabling keypad mapping.");

        // A readable instance-specific file also lets the next launch recover a stale session.
        var markerName = "keypad-" + string.Concat(connection.InstanceId.Select(
            ch => char.IsAsciiLetterOrDigit(ch) ? ch : '_')) + ".json";
        var recovery = await BladeRecoveryClient.StartAsync(
            recoveryPath, AppDataPaths.Combine(markerName), featurePath, filterPath,
            keyboardHooks, TimeSpan.FromSeconds(5), cancellationToken,
            mouseHooks: mouseHooks, restoreDeviceMode: useAnalogInput,
            legacyKeypadIdentity: legacyControl?.Identity.Value ?? 0,
            beforeArming: useAnalogInput
                ? token => RazerKeypadAnalogInput.RequireNormalModeAsync(transport, featurePath, token)
                : null).ConfigureAwait(false);
        RazerKeypadMappingRuntime? runtime = null;
        RazerFilterMacroInputSink? sink = null;
        RazerKeypadAnalogInput? analog = null;
        RazerKeypadMappingSession? session = null;
        try
        {
            if (useAnalogInput)
                analog = await RazerKeypadAnalogInput.OpenAsync(connection, log, cancellationToken).ConfigureAwait(false);
            if (legacyControl is null)
                sink = RazerFilterMacroInputSink.CreateForKeypad(filterPath, log, mappingInputFallback);
            IMacroInputSink output = sink is not null ? sink : mappingInputFallback ?? new WindowsMacroInputSink();
            void Held(IReadOnlyCollection<MacroInput> inputs) => recovery.UpdateSyntheticKeys(inputs.Select(ToRecoveryKey).ToArray());
            runtime = keyboard
                ? RazerKeypadMappingRuntime.CreateForKeyboard(connection.InstanceId, connection.Definition.ProductId, output, onInput, Held)
                : new RazerKeypadMappingRuntime(connection.InstanceId, output, onInput, Held,
                    connection.Definition.ProductId, useAnalogInput, gamepadOutput);
            var filter = legacyControl is null ? new RazerFilterInputHost(filterPath, keyboardHooks,
                input => (keyboard ? runtime.ProcessKeyboardAsync(input) : runtime.ProcessInputAsync(input)).GetAwaiter().GetResult(),
                mouseHooks: mouseHooks) : null;
            var legacy = legacyControl is null ? null : new RazerLegacyKeypadInputHost(
                new WindowsRazerFilterDriverChannel(filterPath, legacyKeypad: true),
                legacyControl.Enable, legacyControl.Restore, async input =>
                {
                    if (!await runtime.ProcessInputAsync(input).ConfigureAwait(false))
                        throw new InvalidDataException("Unexpected legacy keypad input. Mapping stopped to restore normal input.");
                });
            session = new RazerKeypadMappingSession(featurePath, runtime, filter, recovery, sink, log, legacy, analog,
                useAnalogInput ? transport : null);
            if (keymaps is { Keymaps.Count: > 0 })
            {
                await runtime.ReplaceKeymapsAsync(
                    keymaps.Keymaps, keymaps.ActiveKeymapId, cancellationToken).ConfigureAwait(false);
            }
            else
            {
                await runtime.ReplaceAssignmentsAsync(assignments, cancellationToken).ConfigureAwait(false);
            }
            if (recovery.Completion.IsCompleted)
                throw new InvalidOperationException("Keypad recovery host stopped before input hooks were enabled.");
            if (keyboard) RazerPrivateKeyInput.Observed += runtime.ObserveKeyboardFn;
            if (legacy is not null) await legacy.StartAsync(cancellationToken).ConfigureAwait(false);
            else await filter!.StartAsync(cancellationToken).ConfigureAwait(false);
            if (analog is not null)
            {
                await RazerKeypadAnalogInput.SetModeAsync(transport, featurePath,
                    RazerHidStandardProtocol.DriverDeviceMode, cancellationToken).ConfigureAwait(false);
                analog.Start(runtime, log);
            }
            _ = session.SuperviseAsync();
            session.RequireRunning();
            return session;
        }
        catch (Exception startupError)
        {
            try
            {
                if (session is not null)
                    await session.DisposeAsync().ConfigureAwait(false);
                else
                {
                    var cleanupErrors = new List<Exception>();
                    try { if (analog is not null) await analog.DisposeAsync().ConfigureAwait(false); }
                    catch (Exception exception) { cleanupErrors.Add(exception); }
                    try { if (runtime is not null) await runtime.DisposeAsync().ConfigureAwait(false); }
                    catch (Exception exception) { cleanupErrors.Add(exception); }
                    try { if (sink is not null) await sink.DisposeAsync().ConfigureAwait(false); }
                    catch (Exception exception) { cleanupErrors.Add(exception); }
                    try { await recovery.RecoverAndShutdownAsync().ConfigureAwait(false); }
                    catch (Exception exception) { cleanupErrors.Add(exception); }
                    finally { await recovery.DisposeAsync().ConfigureAwait(false); }
                    if (cleanupErrors.Count > 0) throw new AggregateException(cleanupErrors);
                }
            }
            catch (Exception cleanupError) { throw new AggregateException(startupError, cleanupError); }
            throw;
        }
    }

    internal static BladeRecoverySyntheticKey ToRecoveryKey(MacroInput input) =>
        input.Kind == MacroInputKind.MouseButton
            ? new(checked((ushort)input.MouseButton), false, IsMouseButton: true)
            : input.ScanCode != 0
                ? new(checked((ushort)input.ScanCode), input.Extended)
                : new(0, input.Extended, VirtualKey: checked((ushort)input.VirtualKey));

    private async Task SuperviseAsync()
    {
        var channels = new List<Task> { _legacy?.Completion ?? _filter!.Completion, _recovery!.Completion };
        if (_analog is not null) channels.Add(_analog.Completion);
        var completed = await Task.WhenAny(channels).ConfigureAwait(false);
        lock (_disposeGate)
        {
            if (_disposeTask is not null) return;
            _failure = new IOException("The keypad input or recovery channel closed unexpectedly.",
                completed.Exception?.GetBaseException());
        }
        _log?.Invoke(_failure.ToString());
        try { await DisposeAsync().ConfigureAwait(false); }
        catch (Exception exception) { _log?.Invoke($"keypad cleanup failed: {exception.Message}"); }
    }

    public ValueTask DisposeAsync()
    {
        lock (_disposeGate)
            return new ValueTask(_disposeTask ??= DisposeCoreAsync());
    }

    private async Task DisposeCoreAsync()
    {
        RazerPrivateKeyInput.Observed -= Runtime.ObserveKeyboardFn;
        var errors = new List<Exception>();
        if (_analog is not null)
        {
            try { await _analog.DisposeAsync().ConfigureAwait(false); }
            catch (Exception exception) { errors.Add(exception); }
        }
        if (_legacy is not null)
        {
            try { await _legacy.DisposeAsync().ConfigureAwait(false); }
            catch (Exception exception) { errors.Add(exception); }
        }
        if (_legacyMouse is not null)
        {
            try { await RestoreLegacyMouseAsync().ConfigureAwait(false); }
            catch (Exception exception) { errors.Add(exception); }
        }
        if (_filter is not null)
        {
            try { await _filter.DisposeAsync().ConfigureAwait(false); }
            catch (Exception exception) { errors.Add(exception); }
        }
        try { await Runtime.DisposeAsync().ConfigureAwait(false); }
        catch (Exception exception) { errors.Add(exception); }
        if (_modeTransport is not null)
        {
            using var restoreTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            try
            {
                await RazerKeypadAnalogInput.SetModeAsync(_modeTransport, DevicePath,
                    RazerHidStandardProtocol.NormalDeviceMode, restoreTimeout.Token).ConfigureAwait(false);
            }
            catch (Exception exception) { errors.Add(exception); }
        }
        if (_sink is not null)
        {
            try { await _sink.DisposeAsync().ConfigureAwait(false); }
            catch (Exception exception) { errors.Add(exception); }
        }
        if (_recovery is not null)
        {
            try
            {
                if (errors.Count == 0)
                    await _recovery.CompleteNormalShutdownAsync().ConfigureAwait(false);
                else
                    await _recovery.RecoverAndShutdownAsync().ConfigureAwait(false);
            }
            catch (Exception exception) { errors.Add(exception); }
            finally { await _recovery.DisposeAsync().ConfigureAwait(false); }
        }
        if (errors.Count > 0) throw new AggregateException("Keypad mapping cleanup failed.", errors);
    }
}
