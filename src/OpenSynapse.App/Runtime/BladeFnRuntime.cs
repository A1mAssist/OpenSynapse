using System.Text.Json.Nodes;
using System.Threading.Channels;
using OpenSynapse.Core.Storage;
using OpenSynapse.Windows.Devices;
using OpenSynapse.Windows.Input;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.App.Runtime;

/// <summary>
/// The Razer filter driver for this Blade model is absent or not bound to this device, so Fn
/// remapping cannot work here at all. Retrying cannot change that, so callers must treat
/// this as unsupported rather than as a transient failure.
/// </summary>
internal sealed class BladeFilterEndpointMissingException(string message) : InvalidOperationException(message);

/// <summary>
/// The RZCONTROL endpoint exists but the DKM lower filter is not bound to the USB
/// composite function that owns the Fn row, so every Fn key reads zero. The vendor
/// driver package leaves this filter out; it has to be completed separately.
/// </summary>
internal sealed class BladeFilterDriverIncompleteException(string message) : InvalidOperationException(message);

internal sealed class BladeFnRuntime : IAsyncDisposable
{
    private static readonly TimeSpan RecoveryReadyTimeout = TimeSpan.FromSeconds(5);
    private static readonly string RecoveryHostPath = Path.Combine(
        AppContext.BaseDirectory,
        "OpenSynapse.RecoveryHost.exe");
    private static readonly string RecoveryMarkerPath =
        AppDataPaths.Combine("blade-mapping-session.json");

    private readonly IRazerFeatureTransport _transport;
    private readonly string _featureDevicePath;
    private readonly ushort _productId;
    private readonly BladeSoftwareModeCoordinator _modeCoordinator;
    private readonly Func<BladeMappingAction, CancellationToken, ValueTask> _leafExecutor;
    private readonly Action<BladeMappingInputEvent> _inputObserver;
    private readonly Action<string>? _diagnostic;
    private readonly HashSet<(int Code, bool IsDown)> _diagnosticRazerKeys = [];
    private readonly string _mappingPreset;
    private readonly bool _initialSnapTapEnabled;
    private readonly Action<bool> _snapTapChanged;
    private readonly Action<bool>? _hyperShiftChanged;
    private bool? _functionPrimary;
    private readonly Channel<BladeMappingInputEvent> _queue =
        Channel.CreateUnbounded<BladeMappingInputEvent>(new UnboundedChannelOptions
        {
            SingleReader = true,
            SingleWriter = false,
        });
    private readonly CancellationTokenSource _stop = new();
    private IRazerFeatureSession? _session;
    private BladeSoftwareModeCoordinator.BladeSoftwareModeLease? _lease;
    private BladeRecoveryClient? _recovery;
    private BladeMappingInputRuntime? _mapping;
    private BladeMappingActionExecutor? _executor;
    private RazerFilterInputHost? _filter;
    private BladeFnKeySender? _keySender;
    private Task? _inputConsumer;
    private Task? _consumer;
    private int _started;
    private int _disposed;
    private readonly object _cleanupGate = new();
    private Task? _stopInputTask;
    private Task? _disposeTask;

    internal BladeFnRuntime(
        IRazerFeatureTransport transport,
        string featureDevicePath,
        ushort productId,
        BladeSoftwareModeCoordinator modeCoordinator,
        Func<BladeMappingAction, CancellationToken, ValueTask> leafExecutor,
        Action<BladeMappingInputEvent> inputObserver,
        string mappingPreset,
        bool initialSnapTapEnabled,
        Action<bool> snapTapChanged,
        Action<bool>? hyperShiftChanged = null,
        Action<string>? diagnostic = null,
        bool? confirmedFunctionPrimary = null)
    {
        _transport = transport ?? throw new ArgumentNullException(nameof(transport));
        ArgumentException.ThrowIfNullOrWhiteSpace(featureDevicePath);
        _featureDevicePath = featureDevicePath;
        _productId = productId;
        _modeCoordinator = modeCoordinator ?? throw new ArgumentNullException(nameof(modeCoordinator));
        _leafExecutor = leafExecutor ?? throw new ArgumentNullException(nameof(leafExecutor));
        _inputObserver = inputObserver ?? throw new ArgumentNullException(nameof(inputObserver));
        _diagnostic = diagnostic;
        ArgumentException.ThrowIfNullOrWhiteSpace(mappingPreset);
        _mappingPreset = mappingPreset;
        _initialSnapTapEnabled = initialSnapTapEnabled;
        _snapTapChanged = snapTapChanged ?? throw new ArgumentNullException(nameof(snapTapChanged));
        _hyperShiftChanged = hyperShiftChanged;
        _functionPrimary = confirmedFunctionPrimary;
    }

    internal Task Completion => _consumer ?? Task.CompletedTask;

    /// <summary>The filter runtime only runs for a model whose key graph we ship.</summary>
    internal static bool HasMapping(ushort productId) => File.Exists(MappingPathFor(productId));

    internal void SetGameModeEnabled(bool enabled) => _mapping?.SetGameModeEnabled(enabled);

    internal void SendTouchpadKey(ushort virtualKey, uint flags) =>
        (_keySender ?? throw new InvalidOperationException("Blade Fn input is not running."))
            .SendVirtualKey(virtualKey, flags);

    internal async Task ReassertFunctionRowAsync()
    {
        if (_session is not { } session || Volatile.Read(ref _disposed) != 0) return;
        try
        {
            if (await BladeFunctionRowState.ReassertPrimaryAsync(
                    session, _productId, _functionPrimary, _stop.Token).ConfigureAwait(false))
                WriteDiagnostic($"fn row lighting synchronized: functionPrimary={_functionPrimary}");
        }
        catch (Exception exception) when (
            RazerCapabilityClient.IsExpectedHardwareException(exception) || exception is TimeoutException)
        {
            // An indicator failure must not tear down working keyboard input.
            WriteDiagnostic($"fn row lighting synchronization failed: {exception.Message}");
        }
    }

    private void WriteDiagnostic(string message)
    {
        try
        {
            _diagnostic?.Invoke(message);
        }
        catch
        {
            // Diagnostics must never interfere with input routing.
        }
    }

    private void LogDkmTable(string filterDevicePath)
    {
        if (_diagnostic is null)
        {
            return;
        }

        if (!RazerDkmTableReader.TryRead(filterDevicePath, out var table, out var error))
        {
            WriteDiagnostic($"dkm table unavailable: {error}");
            return;
        }

        var nonZero = 0;
        foreach (var value in table)
        {
            if (value != 0)
            {
                nonZero++;
            }
        }

        WriteDiagnostic(
            $"dkm table readable; nonZero={nonZero}; head={Convert.ToHexString(table.AsSpan(0, 16))}");
    }

    internal async Task StartAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        if (Interlocked.Exchange(ref _started, 1) != 0)
        {
            throw new InvalidOperationException("Blade Fn runtime is already started.");
        }

        try
        {
            var filterDevicePath = await RazerFilterEndpointDiscovery
                .DiscoverProduct710ForFeatureAsync(
                    _featureDevicePath,
                    _productId,
                    cancellationToken)
                .ConfigureAwait(false)
                ?? throw new BladeFilterEndpointMissingException(
                    $"Could not uniquely identify the RZCONTROL endpoint for PID 0x{_productId:X4}.");

            if (!RazerFilterInfBinder.IsDkmAttached(_productId))
            {
                throw new BladeFilterDriverIncompleteException(
                    $"The DKM lower filter RzDev_{_productId:X4} is missing from " +
                    $@"USB\VID_1532&PID_{_productId:X4}&MI_*; Fn keys cannot reach the driver.");
            }

            LogDkmTable(filterDevicePath);

            _session = await _transport
                .OpenSessionAsync(_featureDevicePath, cancellationToken)
                .ConfigureAwait(false);
            await BladeAudioMuteRuntime
                .InitializeSessionAsync(_session, cancellationToken)
                .ConfigureAwait(false);
            _functionPrimary ??= await BladeFunctionRowState.TryReadPrimaryAsync(
                    _session,
                    WriteDiagnostic,
                    cancellationToken)
                .ConfigureAwait(false);
            _mapping = await LoadMappingAsync(
                    _productId,
                    _mappingPreset,
                    _functionPrimary ?? true,
                    cancellationToken)
                .ConfigureAwait(false);
            _mapping.AddGameModeWindowsKeySuppression();
            var hooks = _mapping.Rules
                .Where(static rule => rule.InputKind == BladeMappingInputKind.Keyboard)
                .Select(static rule => (
                    ScanCode: checked((ushort)rule.InputCode),
                    Flag: (ushort)(rule.InputExtended ? 2 : 0)))
                .Distinct()
                .OrderBy(static hook => hook.ScanCode)
                .ToArray();

            _recovery = await BladeRecoveryClient.StartAsync(
                    RecoveryHostPath,
                    RecoveryMarkerPath,
                    _featureDevicePath,
                    filterDevicePath,
                    hooks,
                    RecoveryReadyTimeout,
                    cancellationToken)
                .ConfigureAwait(false);
            _filter = new RazerFilterInputHost(
                filterDevicePath,
                hooks,
                input =>
                {
                    if (!_queue.Writer.TryWrite(input) && !_stop.IsCancellationRequested)
                    {
                        throw new InvalidOperationException("Blade Fn input queue is closed.");
                    }
                },
                keyboardStateChanged: UpdateRecoveryKeys);
            // Mapped Fn keys need the same driver path as pass-through keys in exclusive games.
            _keySender = new BladeFnKeySender(_filter, WriteDiagnostic);
            _executor = new BladeMappingActionExecutor(
                _keySender.Send,
                _leafExecutor,
                static (milliseconds, token) => new ValueTask(Task.Delay(milliseconds, token)));
            _executor.SendRuntimeOutputs(_mapping.SetSnapTapEnabled(_initialSnapTapEnabled));

            var inputConsumer = ConsumeAsync(_mapping, _executor, _filter, _stop.Token);
            _inputConsumer = inputConsumer;
            if (_recovery.Completion.IsCompleted)
            {
                throw new InvalidOperationException("RecoveryHost stopped before input redirect was enabled.");
            }
            await _filter.StartAsync(cancellationToken).ConfigureAwait(false);
            _consumer = SuperviseAsync(
                inputConsumer,
                _filter,
                _mapping,
                _executor,
                _recovery,
                _stop.Token);
            _lease = await _modeCoordinator.AcquireAsync(
                    _featureDevicePath,
                    token => BladeAudioMuteRuntime.SetDeviceModeAsync(
                        _session,
                        softwareMode: true,
                        token),
                    () => BladeAudioMuteRuntime.SetDeviceModeAsync(
                        _session,
                        softwareMode: false,
                        CancellationToken.None),
                    cancellationToken)
                .ConfigureAwait(false);

            if (_consumer.IsCompleted)
            {
                await _consumer.ConfigureAwait(false);
                throw new InvalidOperationException("Blade Fn input consumer stopped during startup.");
            }
        }
        catch (Exception startupError)
        {
            try
            {
                await DisposeAsync().ConfigureAwait(false);
            }
            catch (Exception cleanupError)
            {
                throw new AggregateException(startupError, cleanupError);
            }

            throw;
        }
    }

    public ValueTask DisposeAsync()
    {
        lock (_cleanupGate) return new ValueTask(_disposeTask ??= DisposeCoreAsync());
    }

    private async Task DisposeCoreAsync()
    {
        Volatile.Write(ref _disposed, 1);

        var errors = new List<Exception>();
        await TryAsync(() => new ValueTask(StopInputAsync()), errors).ConfigureAwait(false);
        _filter = null;
        var consumer = Interlocked.Exchange(ref _consumer, null);
        if (consumer is not null)
        {
            await TryAsync(() => new ValueTask(consumer), errors).ConfigureAwait(false);
        }
        _inputConsumer = null;

        var mapping = Interlocked.Exchange(ref _mapping, null);
        var executor = Interlocked.Exchange(ref _executor, null);
        if (executor is not null)
        {
            await TryAsync(executor.DisposeAsync, errors).ConfigureAwait(false);
        }
        if (mapping is not null) Try(mapping.Dispose, errors);
        _keySender = null;

        var session = Interlocked.Exchange(ref _session, null);
        var lease = Interlocked.Exchange(ref _lease, null);
        if (session is not null && lease is not null)
        {
            await TryAsync(
                () => lease.ReleaseAsync(() => BladeAudioMuteRuntime.SetDeviceModeAsync(
                    session,
                    softwareMode: false,
                    CancellationToken.None)),
                errors).ConfigureAwait(false);
        }
        if (session is not null)
        {
            await TryAsync(session.DisposeAsync, errors).ConfigureAwait(false);
        }

        var recovery = Interlocked.Exchange(ref _recovery, null);
        if (recovery is not null)
        {
            if (errors.Count == 0)
            {
                await TryAsync(
                    () => new ValueTask(recovery.CompleteNormalShutdownAsync()),
                    errors).ConfigureAwait(false);
            }
            else
            {
                await TryAsync(
                    () => new ValueTask(recovery.RecoverAndShutdownAsync()),
                    errors).ConfigureAwait(false);
            }
            await TryAsync(recovery.DisposeAsync, errors).ConfigureAwait(false);
        }

        _stop.Dispose();
        if (errors.Count != 0)
        {
            throw new AggregateException("Blade Fn runtime cleanup was incomplete.", errors);
        }
    }

    private async Task ConsumeAsync(
        BladeMappingInputRuntime mapping,
        BladeMappingActionExecutor executor,
        RazerFilterInputHost filter,
        CancellationToken cancellationToken)
    {
        try
        {
            await foreach (var input in _queue.Reader
                               .ReadAllAsync(cancellationToken)
                               .ConfigureAwait(false))
            {
                _inputObserver(input);
                var snapTapBefore = mapping.SnapTapEnabled;
                var hyperShiftBefore = mapping.HyperShiftEnabled;
                var outputs = mapping.Process(input, out var action, out var passThrough);
                if (hyperShiftBefore != mapping.HyperShiftEnabled)
                {
                    _hyperShiftChanged?.Invoke(mapping.HyperShiftEnabled);
                }
                if (input.Kind == BladeMappingInputKind.RazerKey &&
                    _diagnostic is not null &&
                    _diagnosticRazerKeys.Add((input.Code, input.IsDown)))
                {
                    var detail = action switch
                    {
                        BladeCommandMappingAction command =>
                            $" -> {command.CommandKind}:{command.Command}",
                        BladeAudioMappingAction audio =>
                            $" -> audio:{audio.Command}:{audio.Mute}",
                        BladeBacklightMappingAction backlight =>
                            $" -> backlight:{backlight.Command}",
                        _ when outputs.Count > 0 => $" -> keys:{outputs.Count}",
                        _ => string.Empty,
                    };
                    WriteDiagnostic(
                        $"razerKey {input.Code} (0x{input.Code:X2}) " +
                        $"{(input.IsDown ? "down" : "up")}{detail}");
                }
                if (input.Kind == BladeMappingInputKind.Keyboard &&
                    _diagnostic is not null)
                {
                    var detail = action switch
                    {
                        BladeCommandMappingAction command =>
                            $" -> {command.CommandKind}:{command.Command}",
                        BladeBacklightMappingAction backlight =>
                            $" -> backlight:{backlight.Command}",
                        _ when action is not null => $" -> {action.Kind}",
                        _ when passThrough => " -> pass-through",
                        _ when outputs.Count > 0 => $" -> keys:{outputs.Count}",
                        _ => string.Empty,
                    };
                    WriteDiagnostic(
                        $"keyboard {input.Code} (0x{input.Code:X2}) {(input.IsDown ? "down" : "up")} " +
                        $"hypershift={mapping.HyperShiftEnabled}{detail}");
                }
                if (passThrough)
                {
                    filter.SendKeyboardInput(input);
                    continue;
                }
                executor.SendRuntimeOutputs(outputs);
                if (snapTapBefore != mapping.SnapTapEnabled)
                {
                    _snapTapChanged(mapping.SnapTapEnabled);
                }
                if (action is not null)
                {
                    if (action is BladeCommandMappingAction
                        {
                            Kind: BladeMappingOutputKind.Display,
                        } display)
                    {
                        try
                        {
                            filter.SendConsumerUsage(display.Command switch
                            {
                                BladeMappingCommand.DriverBrightnessDown => 0x70,
                                BladeMappingCommand.DriverBrightnessUp => 0x6F,
                                BladeMappingCommand.DriverBrightnessStop => 0,
                                _ => throw new InvalidOperationException(
                                    $"Unsupported display command: {display.Command}."),
                            });
                        }
                        catch (Exception exception) when (exception is System.ComponentModel.Win32Exception or IOException)
                        {
                            WriteDiagnostic($"display {display.Command} submission failed: {exception.Message}");
                        }
                    }
                    else if (action is BladeCommandMappingAction or
                        BladeBacklightMappingAction or
                        BladeAudioMappingAction)
                    {
                        executor.QueueLeafAction(input, action);
                    }
                    else
                    {
                        await executor.ExecuteAsync(input, action, cancellationToken)
                            .ConfigureAwait(false);
                    }
                }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
    }

    private async Task SuperviseAsync(
        Task inputConsumer,
        RazerFilterInputHost filter,
        BladeMappingInputRuntime mapping,
        BladeMappingActionExecutor executor,
        BladeRecoveryClient recovery,
        CancellationToken cancellationToken)
    {
        Exception? failure = null;
        try
        {
            var completed = await Task.WhenAny(
                    inputConsumer,
                    filter.Completion,
                    executor.Completion,
                    recovery.Completion)
                .ConfigureAwait(false);
            var component = ReferenceEquals(completed, inputConsumer)
                ? "input consumer"
                : ReferenceEquals(completed, filter.Completion)
                    ? "filter input"
                    : ReferenceEquals(completed, executor.Completion)
                        ? "mapping executor"
                        : "RecoveryHost";
            try
            {
                await completed.ConfigureAwait(false);
            }
            catch (Exception exception)
            {
                throw new InvalidOperationException($"Blade Fn {component} failed.", exception);
            }
            if (!cancellationToken.IsCancellationRequested)
            {
                var exitCode = ReferenceEquals(completed, recovery.Completion) &&
                               recovery.ExitCode is { } code
                    ? $" (exit code {code})"
                    : string.Empty;
                throw new InvalidOperationException(
                    $"Blade Fn {component} stopped unexpectedly{exitCode}.");
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (Exception exception)
        {
            failure = exception;
        }

        if (failure is null)
        {
            try
            {
                await Task.WhenAll(inputConsumer, filter.Completion).ConfigureAwait(false);
                return;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception exception)
            {
                failure = exception;
            }
        }

        var errors = new List<Exception> { failure };
        await TryAsync(() => new ValueTask(StopInputAsync()), errors).ConfigureAwait(false);
        throw new AggregateException("Blade Fn input failed closed.", errors);
    }

    private Task StopInputAsync()
    {
        lock (_cleanupGate) return _stopInputTask ??= StopInputCoreAsync();
    }

    private async Task StopInputCoreAsync()
    {
        // Publish both cleanup tasks before invoking observers that can re-enter disposal.
        await Task.Yield();
        var errors = new List<Exception>();
        Try(_stop.Cancel, errors);
        Try(() => _hyperShiftChanged?.Invoke(false), errors);
        _queue.Writer.TryComplete();
        var executorStop = _executor?.StopAsync();
        if (_filter is { } filter) await TryAsync(filter.DisposeAsync, errors).ConfigureAwait(false);
        if (_inputConsumer is { } input)
            await TryAsync(() => new ValueTask(input), errors).ConfigureAwait(false);
        if (_mapping is { } mapping) Try(() => mapping.Stop(), errors);
        if (executorStop is not null)
            await TryAsync(() => new ValueTask(executorStop), errors).ConfigureAwait(false);
        // Keep the failure on the shared task: a second cleanup must not erase the recovery snapshot.
        if (errors.Count != 0) throw new AggregateException("Blade Fn input cleanup was incomplete.", errors);
    }

    private void UpdateRecoveryKeys(IReadOnlyList<BladeMappingOutputEvent> outputs)
    {
        var keys = outputs
            .Where(static output => output.IsDown)
            .Select(static output => new BladeRecoverySyntheticKey(
                checked((ushort)output.ScanCode),
                output.Extended))
            .ToArray();
        (_recovery ?? throw new InvalidOperationException("RecoveryHost is not ready."))
            .UpdateSyntheticKeys(keys);
    }

    private static async Task<BladeMappingInputRuntime> LoadMappingAsync(
        ushort productId,
        string mappingPreset,
        bool functionPrimary,
        CancellationToken cancellationToken)
    {
        if (!StringComparer.Ordinal.Equals(
                mappingPreset,
                OpenSynapse.Core.Profiles.BladeProfileSettings.Product710DefaultMappingPreset))
        {
            throw new InvalidDataException($"Unsupported Blade mapping preset: {mappingPreset}.");
        }
        var json = await File.ReadAllTextAsync(MappingPathFor(productId), cancellationToken)
            .ConfigureAwait(false);
        var root = JsonNode.Parse(json) as JsonObject
            ?? throw new InvalidDataException($"Product {productId} mapping root is invalid.");
        var graph = root["defaultMappings"]?["appEngine"] as JsonObject
            ?? throw new InvalidDataException($"Product {productId} default mapping graph is missing.");
        BladeFunctionRowMapping.ApplyPrimary(graph, functionPrimary);
        return BladeMappingInputRuntime.FromGraph(graph);
    }

    private static string MappingPathFor(ushort productId) => Path.Combine(
        AppContext.BaseDirectory,
        "Native",
        "Razer",
        "Mappings",
        $"Product{productId}Mapping.json");

    private static void Try(Action action, ICollection<Exception> errors)
    {
        try
        {
            action();
        }
        catch (Exception exception)
        {
            errors.Add(exception);
        }
    }

    private static async ValueTask TryAsync(
        Func<ValueTask> action,
        ICollection<Exception> errors)
    {
        try
        {
            await action().ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            errors.Add(exception);
        }
    }
}
