using System.Collections.Concurrent;
using System.Diagnostics;
using OpenSynapse.Core.Lighting;
using OpenSynapse.Windows.Devices;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.Windows.Lighting;

/// <summary>
/// Renders the studio stack once per HID target and writes each frame through
/// RazerHid. Matrix devices use frame writes; devices without frame support use
/// one representative Static zone color. Per-device frame sources keep dimensions,
/// masks, and dedup state independent while every device shares the caller's timeline.
/// </summary>
public sealed partial class StudioHidOutputRouter : IAsyncDisposable
{
    private readonly RazerHidDeviceService _service;
    private readonly Func<IReadOnlyList<RazerHidDeviceConnection>> _connections;
    private readonly Func<RazerHidDeviceConnection, bool> _isEnabled;
    private readonly Func<RazerHidDeviceConnection, bool> _isOverrideEnabled;
    private readonly Func<int, int, StudioEffectInput>? _inputProvider;
    private readonly Func<RazerHidDeviceConnection, RazerHidLedZone, byte?>? _brightnessProvider;
    private readonly StudioHidInputBridge _inputBridge;
    private StudioWorldRenderer? _world;
    private readonly SemaphoreSlim _applyGate = new(1, 1);
    private readonly ConcurrentDictionary<string, DeviceOutput> _outputs =
        new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, StudioLedLayout> _layouts =
        new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, byte> _desiredBrightness =
        new(StringComparer.OrdinalIgnoreCase);
    private readonly object _updateGate = new();
    private readonly object _inputGate = new();
    private readonly Dictionary<string, HashSet<(int Row, int Column)>> _heldKeys =
        new(StringComparer.OrdinalIgnoreCase);
    private Func<RazerHidDeviceConnection, IReadOnlyList<StudioLayerRender>>? _layersForDevice;
    private long _layersVersion;
    private HashSet<string>? _targetIds;
    private int _invalidateOutputState;
    private double _inputSeconds;
    private long _inputTimestamp;
    private int _stopped;
    private int _disposed;

    /// <summary>
    /// A wireless keyboard drops a static custom frame after its idle timeout.
    /// Rewriting an unchanged frame keeps the custom effect armed.
    /// </summary>
    internal int KeepAliveIntervalMilliseconds { get; set; } = 2000;

    /// <summary>
    /// Firmware can leave the custom effect on its own (wireless idle sleep, display
    /// power, re-enumeration) and then silently ignore row writes. Re-arm it
    /// periodically so streaming recovers without the user re-applying the project.
    /// </summary>
    internal long CustomEffectRefreshIntervalMilliseconds { get; set; } = 5_000;

    // Keep input on the frame timeline, including time spent waiting for HID writes.
    internal double InputSeconds
    {
        get
        {
            lock (_updateGate)
                return _inputTimestamp == 0 ? 0 :
                    _inputSeconds + Stopwatch.GetElapsedTime(_inputTimestamp).TotalSeconds;
        }
    }

    public StudioHidOutputRouter(
        RazerHidDeviceService service,
        Func<IReadOnlyList<RazerHidDeviceConnection>> connections,
        Func<RazerHidDeviceConnection, bool>? isEnabled = null,
        Func<RazerHidDeviceConnection, bool>? isOverrideEnabled = null,
        Func<int, int, StudioEffectInput>? inputProvider = null,
        Func<RazerHidDeviceConnection, RazerHidLedZone, byte?>? brightnessProvider = null)
    {
        _service = service ?? throw new ArgumentNullException(nameof(service));
        _connections = connections ?? throw new ArgumentNullException(nameof(connections));
        _isEnabled = isEnabled ?? (static _ => true);
        _isOverrideEnabled = isOverrideEnabled ?? (static _ => true);
        _inputProvider = inputProvider;
        _brightnessProvider = brightnessProvider;
        _inputBridge = new StudioHidInputBridge(this);
        _inputBridge.Attach();
    }

    /// <summary>Raised off the UI thread when one device rejects a frame.</summary>
    public event Action<string, Exception>? WriteFailed;

    /// <summary>Raised off the UI thread when a stop cannot restore a device's own effect.</summary>
    public event Action<string, Exception>? RestoreFailed;

    public Func<string, Task>? BeforeTakeOverAsync { get; set; }
    public Func<string, bool>? IsOutputSuspended { get; set; }

    /// <summary>Mapped physical input, also available to the preview before Apply.</summary>
    internal event Action<string, StudioTriggerInput>? InputObserved;

    internal void ObserveInput(string instanceId, StudioTriggerInput input) =>
        InputObserved?.Invoke(instanceId, input);

    /// <summary>Connections the next apply would write to.</summary>
    public IReadOnlyList<RazerHidDeviceConnection> GetTargets() =>
        _connections().Where(IsTarget).ToArray();

    /// <summary>Changes a device's hardware brightness without taking over its Studio effect.</summary>
    public async Task<bool> ApplyBrightnessAsync(
        string instanceId, RazerHidLedZone zone, byte brightness,
        CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        ArgumentException.ThrowIfNullOrWhiteSpace(instanceId);
        cancellationToken.ThrowIfCancellationRequested();
        await _applyGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (Volatile.Read(ref _stopped) != 0 || !IsSelected(instanceId)) return false;
            // Keep the desired value even while the endpoint is asleep or not yet
            // enumerated. A later output inherits it instead of reverting to 100%.
            _desiredBrightness[instanceId] = brightness;
            _outputs.TryGetValue(instanceId, out var output);
            // Virtual brightness is carried by the frames. Update an existing output
            // before the suspended fast path so resuming the same endpoint does not
            // keep rendering with its previous brightness.
            if (output is not null &&
                (UsesSoftwareBrightness(output.Connection) ||
                 output.Connection?.LightingZones.GetValueOrDefault(zone)?.CanWriteBrightness != true))
            {
                Volatile.Write(ref output.Brightness, brightness);
                output.Frame = null;
            }
            if (IsOutputSuspended?.Invoke(instanceId) == true) return true;
            var connections = _connections();
            var current = connections.FirstOrDefault(connection =>
                connection.IsReady && StringComparer.OrdinalIgnoreCase.Equals(connection.InstanceId, instanceId) &&
                (output?.Connection is null || connection.IsSameEndpoint(output.Connection)));
            if (current is null) return true;
            if (!IsTarget(current)) return false;
            if (UsesSoftwareBrightness(current))
            {
                if (output is not null)
                {
                    Volatile.Write(ref output.Brightness, brightness);
                    output.Frame = null;
                }
                return true;
            }
            if (current.LightingZones.GetValueOrDefault(zone)?.CanWriteBrightness != true)
            {
                if (output is not null)
                {
                    Volatile.Write(ref output.Brightness, brightness);
                    output.Frame = null;
                }
                return true;
            }

            // Serialize with both the frame pump lifecycle and the complete frame
            // writes of this device without re-selecting an effect or pausing Studio.
            if (output?.Queue is not null)
            {
                if (await output.Queue.RunExclusiveAsync(token => _service.SetBrightnessAsync(
                    current, brightness, current.Definition.DefaultStorage, zone, token), cancellationToken)
                    .ConfigureAwait(false))
                {
                    return true;
                }
            }
            await _service.SetBrightnessAsync(
                current, brightness, current.Definition.DefaultStorage, zone, cancellationToken)
                .ConfigureAwait(false);
            return true;
        }
        finally
        {
            _applyGate.Release();
        }
    }

    /// <summary>
    /// Asks the next apply to forget the last frame, the custom-effect latch and
    /// the take-over marker of every device. Sleep, a wireless idle timeout or a
    /// display power change lets the firmware drop the custom effect, and a router
    /// that still believes its frame is live keeps writing rows into an effect
    /// nothing selected. The flag is consumed under the apply gate: the caller
    /// runs on the UI thread, which the write path can be waiting on.
    /// </summary>
    public void InvalidateOutputState() => Volatile.Write(ref _invalidateOutputState, 1);

    /// <summary>Attaches the shared world canvas; null keeps the per-device renderer.</summary>
    public void AttachWorld(StudioWorldRenderer world) =>
        _world = world ?? throw new ArgumentNullException(nameof(world));

    /// <summary>
    /// The zone a single-color studio frame should drive: the default zone when
    /// it accepts Static, otherwise the first zone that does. A device with no
    /// Static-capable zone cannot represent a studio color.
    /// </summary>
    public static RazerHidLedZone? FindStaticZone(RazerHidDeviceConnection connection)
    {
        ArgumentNullException.ThrowIfNull(connection);
        if (!connection.Capabilities.Contains(RazerHidBackendCapability.LightingEffectWrite))
        {
            return null;
        }

        if (connection.LightingZones.TryGetValue(connection.Definition.DefaultLedZone, out var defaultZone) &&
            defaultZone.LightingEffects.Contains(RazerHidLightingEffect.Static))
        {
            return connection.Definition.DefaultLedZone;
        }

        foreach (var (zone, capabilities) in connection.LightingZones.OrderBy(pair => pair.Key))
        {
            if (capabilities.LightingEffects.Contains(RazerHidLightingEffect.Static)) return zone;
        }

        return null;
    }

    /// <summary>
    /// Binds the manifest matrix/device mapping to one HID instance. The next
    /// apply rebuilds that device's frame source when the layout changes.
    /// </summary>
    public void SetLayout(string instanceId, StudioLedLayout? layout)
    {
        if (Volatile.Read(ref _disposed) != 0 || string.IsNullOrWhiteSpace(instanceId)) return;
        if (layout is null || layout.Leds.Count == 0) _layouts.TryRemove(instanceId, out _);
        else _layouts[instanceId] = layout;
    }

    /// <summary>
    /// Replaces the layer builder and re-arms a stopped router. The builder runs
    /// once per device, so region masks can use that matrix's dimensions.
    /// </summary>
    public void Update(Func<RazerHidDeviceConnection, IReadOnlyList<StudioLayerRender>> layersForDevice)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        ArgumentNullException.ThrowIfNull(layersForDevice);
        lock (_updateGate)
        {
            _layersForDevice = layersForDevice;
            _layersVersion++;
        }
        Volatile.Write(ref _stopped, 0);
    }

    /// <summary>
    /// Applies one key transition to the frame source of a single device. The
    /// input uses that device's manifest matrix coordinates. Unknown instances
    /// and devices that have not been applied are ignored.
    /// </summary>
    public int HandleInput(string instanceId, StudioTriggerInput input, double nowSeconds)
    {
        if (Volatile.Read(ref _disposed) != 0 || string.IsNullOrWhiteSpace(instanceId))
        {
            return 0;
        }

        lock (_inputGate)
        {
            if (!_heldKeys.TryGetValue(instanceId, out var held))
                _heldKeys[instanceId] = held = [];
            if (input.IsDown) held.Add((input.Row, input.Column));
            else held.Remove((input.Row, input.Column));
            return Volatile.Read(ref _stopped) == 0 && IsSelected(instanceId) && _outputs.TryGetValue(instanceId, out var output)
                ? output.Source.HandleInput(input, nowSeconds)
                : 0;
        }
    }

    public int TriggerPlayback(string instanceId, StudioTriggerInput input, double nowSeconds) =>
        Volatile.Read(ref _disposed) == 0 && Volatile.Read(ref _stopped) == 0 &&
        IsSelected(instanceId) && _outputs.TryGetValue(instanceId, out var output)
            ? output.Source.TriggerPlayback(input, nowSeconds)
            : 0;

    /// <summary>
    /// Renders and writes one frame to every ready target. Returns false when no
    /// compatible device is connected or the router has been stopped.
    /// </summary>
    public async Task<bool> ApplyAsync(TimeSpan elapsed, CancellationToken cancellationToken = default,
        bool waitForWrites = true)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        cancellationToken.ThrowIfCancellationRequested();

        List<Task<bool>>? writes = waitForWrites ? [] : null;
        await _applyGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (Volatile.Read(ref _stopped) != 0) return false;
            if (Interlocked.Exchange(ref _invalidateOutputState, 0) != 0)
            {
                foreach (var output in _outputs.Values)
                {
                    if (output.Queue is { } queue)
                    {
                        await queue.StopAsync().ConfigureAwait(false);
                        output.Queue = null;
                    }
                    output.ResetFrameState();
                    output.LastWriteTimestamp = 0;
                }
            }
            await RestoreOutputsAsync(false, true, cancellationToken).ConfigureAwait(false);
            var targets = _connections().Where(IsTarget).ToArray();
            if (targets.Length == 0) return false;

            Func<RazerHidDeviceConnection, IReadOnlyList<StudioLayerRender>>? layersForDevice;
            long layersVersion;
            var worldGeneration = _world?.Generation ?? 0;
            lock (_updateGate)
            {
                _inputSeconds = Math.Max(0, elapsed.TotalSeconds);
                _inputTimestamp = Stopwatch.GetTimestamp();
                layersForDevice = _layersForDevice;
                layersVersion = _layersVersion;
            }

            foreach (var target in targets)
            {
                if (IsOutputSuspended?.Invoke(target.InstanceId) == true) continue;
                var isMatrix = IsMatrixTarget(target);
                // A device that cannot accept a frame gets one representative cell.
                var dimensions = isMatrix
                    ? target.Definition.MatrixDimensions!
                    : new RazerHidMatrixDimensions(1, 1);
                var layout = isMatrix ? GetLayout(target.InstanceId) : null;
                var matrixRows = layout is { MatrixRows: > 0, MatrixColumns: > 0 }
                    ? layout.MatrixRows
                    : dimensions.Rows;
                var matrixColumns = layout is { MatrixRows: > 0, MatrixColumns: > 0 }
                    ? layout.MatrixColumns
                    : dimensions.Columns;
                _outputs.TryGetValue(target.InstanceId, out var previousOutput);
                var output = previousOutput;

                if (output is not null && output.Source is not StudioWorldDeviceFrameSource &&
                    _world?.Canvas?.HasDevice(target.InstanceId) != true)
                    output.WorldGeneration = worldGeneration;

                // A reconnect is a new endpoint, and a manifest reload can replace the
                // layout object; either invalidates this device's frame source and dedup state.
                if (output is null || output.Queue is null ||
                    output.Connection is null ||
                    !output.Connection.IsSameEndpoint(target) ||
                    output.Rows != dimensions.Rows ||
                    output.Columns != dimensions.Columns ||
                    !ReferenceEquals(output.Layout, layout) ||
                    output.WorldGeneration != worldGeneration)
                {
                    if (previousOutput?.Queue is { } oldQueue)
                        await oldQueue.StopAsync().ConfigureAwait(false);
                    var source = _world?.CreateSource(
                            target.InstanceId,
                            matrixRows,
                            matrixColumns,
                            dimensions.Rows,
                            dimensions.Columns,
                            layout)
                        ?? new StudioDeviceFrameSource(
                            matrixRows,
                            matrixColumns,
                            dimensions.Rows,
                            dimensions.Columns,
                            layout,
                            _inputProvider);
                    output = new DeviceOutput(
                        source,
                        dimensions.Rows,
                        dimensions.Columns,
                        layout)
                    {
                        Connection = target,
                        WorldGeneration = worldGeneration,
                        Queue = new DeviceLightingFrameQueue(DeviceLightingFrameQueue.IntervalFor(target.Definition),
                            exception => WriteFailed?.Invoke(target.Definition.DisplayName, exception),
                            diagnostic: stats => _service.WriteDiagnostic(target.Definition.ProductId, $"Studio {stats}")),
                    };
                    var brightnessZone = target.Definition.DefaultLedZone;
                    var hardwareBrightness = !UsesSoftwareBrightness(target) &&
                        target.LightingZones.GetValueOrDefault(brightnessZone)
                            ?.CanWriteBrightness == true;
                    output.Brightness = hardwareBrightness
                        ? byte.MaxValue
                        : _desiredBrightness.TryGetValue(target.InstanceId, out var desired)
                            ? desired
                            : _brightnessProvider?.Invoke(target, brightnessZone) ?? byte.MaxValue;
                    if (previousOutput is not null)
                    {
                        // The physical instance owns the baseline even when the endpoint
                        // object changes after a reconnect.
                        output.Baseline = previousOutput.Baseline;
                        output.BaselineAttempted = previousOutput.BaselineAttempted;
                        output.Touched = previousOutput.Touched;
                        output.TakeOverPrepared = previousOutput.TakeOverPrepared &&
                            previousOutput.Connection?.IsSameEndpoint(target) == true;
                        output.CustomEffectPrepared = previousOutput.CustomEffectPrepared &&
                            previousOutput.Connection?.IsSameEndpoint(target) == true;
                        output.CustomEffectPreparedAt = previousOutput.CustomEffectPreparedAt;
                    }
                    lock (_inputGate)
                    {
                        if (_heldKeys.TryGetValue(target.InstanceId, out var held))
                            output.Source.RestoreHeldKeys(held);
                        _outputs[target.InstanceId] = output;
                    }
                }

                if (output.Connection is null)
                {
                    output.Connection = target;
                }

                if (output.LayersVersion != layersVersion)
                {
                    output.Source.Update(layersForDevice?.Invoke(target) ?? []);
                    output.LayersVersion = layersVersion;
                }

                if (!output.ClockStarted)
                {
                    if (output.Source is not StudioWorldDeviceFrameSource && elapsed > TimeSpan.Zero)
                        await output.Source.RenderAsync(TimeSpan.Zero, cancellationToken).ConfigureAwait(false);
                    output.ClockStarted = true;
                }
                var colors = await output.Source.RenderAsync(elapsed, cancellationToken).ConfigureAwait(false);
                var frameBuffer = output.FrameBuffer;
                if (frameBuffer is null || frameBuffer.Length != colors.Count)
                {
                    output.FrameBuffer = frameBuffer = new RazerHidColor[colors.Count];
                }
                var brightness = Math.Clamp(Volatile.Read(ref output.Brightness), 0, byte.MaxValue);
                for (var index = 0; index < frameBuffer.Length; index++)
                {
                    var color = colors[index];
                    frameBuffer[index] = brightness == byte.MaxValue
                        ? new RazerHidColor(color.Red, color.Green, color.Blue)
                        : new RazerHidColor(
                            (byte)(color.Red * brightness / byte.MaxValue),
                            (byte)(color.Green * brightness / byte.MaxValue),
                            (byte)(color.Blue * brightness / byte.MaxValue));
                }
                _service.CapsLockOverlay.Apply(target, frameBuffer, brightness);
                // A pending B can still replace A, even when the newest frame is A again.
                if (output.LastWrite is { IsCompleted: true } && output.Frame is { } previous &&
                    previous.AsSpan().SequenceEqual(frameBuffer) &&
                    Environment.TickCount64 - output.LastWriteTimestamp < KeepAliveIntervalMilliseconds &&
                    !NeedsEffectReArm(output, target, Environment.TickCount64))
                {
                    continue;
                }
                // The queue worker can run after this loop iterates again, so hand it an
                // owned frame while the render buffer is reused for the next tick.
                var frame = frameBuffer.ToArray();

                var currentOutput = output;
                output.LastWrite = output.Queue!.Publish(async token =>
                {
                    if (Volatile.Read(ref _stopped) != 0 || !IsTarget(target) || _service.IsFrameSuspended(target.InstanceId) ||
                        IsOutputSuspended?.Invoke(target.InstanceId) == true) return false;
                    if (!_connections().Any(current => current.IsReady && current.IsSameEndpoint(target))) return false;
                    var now = Environment.TickCount64;
                    var rearmEffect = NeedsEffectReArm(currentOutput, target, now);
                    var unchanged = currentOutput.Frame is { } previous && previous.AsSpan().SequenceEqual(frame);
                    if (!rearmEffect && unchanged && now - currentOutput.LastWriteTimestamp < KeepAliveIntervalMilliseconds)
                        return false;
                    if (!currentOutput.BaselineAttempted)
                    {
                        currentOutput.Baseline = await RazerHidLightingBaseline
                            .CaptureAsync(_service, target, token).ConfigureAwait(false);
                        currentOutput.BaselineAttempted = true;
                    }
                    try
                    {
                        currentOutput.Touched = true;
                        if (!currentOutput.TakeOverPrepared)
                        {
                            if (BeforeTakeOverAsync is { } prepare) await prepare(target.InstanceId).ConfigureAwait(false);
                            currentOutput.TakeOverPrepared = true;
                        }
                        if (isMatrix)
                        {
                            if (rearmEffect)
                            {
                                await _service.SetCustomFrameEffectAsync(target, token).ConfigureAwait(false);
                                currentOutput.CustomEffectPrepared = true;
                                currentOutput.CustomEffectPreparedAt = Environment.TickCount64;
                            }
                            await _service.SetCustomFrameAsync(target, frame, token, prepareEffect: false)
                                .ConfigureAwait(false);
                        }
                        else
                        {
                            await SetStaticZoneColorAsync(target, frame[0], token).ConfigureAwait(false);
                        }
                        if (_service.IsFrameSuspended(target.InstanceId) || IsOutputSuspended?.Invoke(target.InstanceId) == true)
                        {
                            currentOutput.ResetFrameState();
                            return false;
                        }
                        if (currentOutput.LastWriteTimestamp == 0)
                            _service.WriteDiagnostic(target.Definition.ProductId,
                                $"Studio first frame submitted: pixels={frame.Length}, scale={brightness}/255, black={frame.All(c => c == default)}");
                        currentOutput.Frame = frame;
                        currentOutput.LastWriteTimestamp = Environment.TickCount64;
                        return true;
                    }
                    catch
                    {
                        currentOutput.ResetFrameState();
                        throw;
                    }
                }, cancellationToken);
                writes?.Add(output.LastWrite);
            }
        }
        finally
        {
            _applyGate.Release();
        }
        if (writes is not null) await Task.WhenAll(writes).ConfigureAwait(false);
        return true;
    }

    /// <summary>
    /// A device that commits the custom-effect selector with every frame re-arms
    /// itself; the others must be re-armed once the firmware can have dropped it.
    /// </summary>
    private bool NeedsEffectReArm(DeviceOutput output, RazerHidDeviceConnection target, long now) =>
        IsMatrixTarget(target) &&
        !RazerHidLightingProtocol.RequiresCustomFrameLatch(target.Definition) &&
        (!output.CustomEffectPrepared ||
         target.Definition.ProductId != LeviathanV2XProtocol.ProductId &&
         now - output.CustomEffectPreparedAt >= CustomEffectRefreshIntervalMilliseconds);

    /// <summary>
    /// Stops accepting frames and waits for the in-flight write to finish.
    /// Call <see cref="Update"/> before the next apply to start a new session.
    /// </summary>
    /// <param name="applyFallback">
    /// When false, leave fallback to the caller unless its card explicitly requests the baseline.
    /// </param>
    public async Task StopAsync(CancellationToken cancellationToken = default, bool applyFallback = true)
    {
        Volatile.Write(ref _stopped, 1);
        await _applyGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var failures = await RestoreOutputsAsync(true, applyFallback, cancellationToken).ConfigureAwait(false);
            if (failures.Count > 0)
                throw new InvalidOperationException(
                    $"Could not restore the original lighting for {string.Join("; ", failures)}.");
        }
        finally
        {
            _applyGate.Release();
        }
    }

    private async Task<List<string>> RestoreOutputsAsync(
        bool all, bool applyFallback, CancellationToken cancellationToken)
    {
        var failures = new List<string>();
        foreach (var (key, output) in _outputs.ToArray())
        {
            if (!all && IsSelected(key)) continue;
            if (output.Queue is { } queue)
            {
                await queue.StopAsync().ConfigureAwait(false);
                output.Queue = null;
            }
            output.ResetFrameState();
            if (!output.Touched || output.Connection is null)
            {
                _outputs.TryRemove(key, out _);
                continue;
            }

            // Restore the endpoint that is live now, not a stale path from before a
            // reconnect. A device that is gone keeps its last state and is skipped.
            var connection = output.Connection;
            var current = _connections().FirstOrDefault(candidate =>
                candidate.IsReady &&
                candidate.Definition.ProductId == connection.Definition.ProductId &&
                string.Equals(candidate.InstanceId, connection.InstanceId,
                    StringComparison.OrdinalIgnoreCase));
            if (current is null)
            {
                // Keep the baseline so a later Stop can restore the reconnected instance.
                continue;
            }
            // A power-policy pause retains the original baseline. Restoring its
            // brightness here would undo the user's display/idle light-off setting.
            if (IsOutputSuspended?.Invoke(key) == true) continue;

            if (RestoreTargetsAsync is { } restore)
            {
                try
                {
                    if (UseBaselineAsync is not { } useBaseline || !await useBaseline(current).ConfigureAwait(false))
                    {
                        await restore([key]).ConfigureAwait(false);
                        _outputs.TryRemove(key, out _);
                        continue;
                    }
                }
                catch (Exception exception) when (RazerHidLightingBaseline.IsDeviceFailure(exception))
                {
                    ReportRestoreFailure(current, [exception], failures);
                    continue;
                }
            }

            if (output.Baseline is { } baseline)
            {
                var restoreFailures = await baseline.RestoreAsync(_service, current, cancellationToken)
                    .ConfigureAwait(false);
                if (restoreFailures.Count == 0)
                {
                    _outputs.TryRemove(key, out _);
                    continue;
                }

                ReportRestoreFailure(current, restoreFailures, failures);
                // Keep the entry so a later Stop retries the capture-based restore.
                continue;
            }

            if (!applyFallback && RestoreTargetsAsync is null) continue;

            // Without a card effect or baseline, leave custom mode using quickEffectOnExit.
            bool exitApplied;
            try
            {
                exitApplied = await RazerHidLightingBaseline
                    .ApplyExitEffectAsync(_service, current, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception exception) when (RazerHidLightingBaseline.IsDeviceFailure(exception))
            {
                ReportRestoreFailure(current, [exception], failures);
                // Keep the entry so a later Stop retries the exit effect.
                continue;
            }

            if (exitApplied)
            {
                _outputs.TryRemove(key, out _);
                if (RestoreTargetsAsync is null)
                    RestoreFailed?.Invoke(current.Definition.DisplayName, new NotSupportedException(
                        "The device exposes no readable original effect; the documented Studio exit effect (Spectrum) was applied."));
                continue;
            }

            var unsupported = new NotSupportedException(
                "The device exposes no readable original effect and does not admit the documented Studio exit effect.");
            RestoreFailed?.Invoke(current.Definition.DisplayName, unsupported);
            failures.Add($"{current.Definition.DisplayName}: {unsupported.Message}");
        }

        return failures;
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        try
        {
            await StopAsync().ConfigureAwait(false);
        }
        catch (Exception exception) when (RazerHidLightingBaseline.IsDeviceFailure(exception))
        {
            // Disposal has no caller to report to; RestoreFailed already recorded it.
        }
        finally
        {
            _inputBridge.Dispose();
            _applyGate.Dispose();
        }
    }

    private Task SetStaticZoneColorAsync(
        RazerHidDeviceConnection connection,
        RazerHidColor color,
        CancellationToken cancellationToken)
    {
        var zone = FindStaticZone(connection) ?? throw new NotSupportedException(
            $"RazerHid device 1532:{connection.Definition.ProductId:X4} has no static lighting zone.");
        return _service.SetLightingAsync(connection, new RazerHidLightingSettings(
            RazerHidLightingEffect.Static,
            Primary: color,
            Storage: connection.Definition.DefaultStorage,
            Zone: zone), cancellationToken);
    }

    internal StudioLedLayout? GetLayout(string? instanceId) =>
        instanceId is not null &&
        _layouts.TryGetValue(instanceId, out var layout) &&
        layout.Leds.Count > 0
            ? layout
            : null;

    private bool IsTarget(RazerHidDeviceConnection connection) =>
        IsSelected(connection.InstanceId) &&
        connection.IsReady &&
        _isEnabled(connection) &&
        _isOverrideEnabled(connection) &&
        (IsMatrixTarget(connection) || FindStaticZone(connection) is not null);

    private static bool UsesSoftwareBrightness(RazerHidDeviceConnection? connection) =>
        connection is not null &&
        RazerHidLightingProtocol.UsesSoftwareBrightness(connection.Definition.ProductId);

    private static bool IsMatrixTarget(RazerHidDeviceConnection connection) =>
        connection.Definition.MatrixDimensions is not null &&
        connection.Capabilities.Contains(RazerHidBackendCapability.MatrixFrameWrite);

    private sealed class DeviceOutput
    {
        internal DeviceOutput(
            StudioDeviceFrameSource source,
            int rows,
            int columns,
            StudioLedLayout? layout)
        {
            Source = source;
            Rows = rows;
            Columns = columns;
            Layout = layout;
        }

        internal StudioDeviceFrameSource Source { get; }
        internal int Rows { get; }
        internal int Columns { get; }
        internal StudioLedLayout? Layout { get; }
        internal RazerHidDeviceConnection? Connection { get; set; }
        internal RazerHidColor[]? Frame { get; set; }
        internal RazerHidColor[]? FrameBuffer { get; set; }
        internal Task<bool>? LastWrite { get; set; }
        internal long LastWriteTimestamp { get; set; }
        internal int Brightness = byte.MaxValue;
        internal long LayersVersion { get; set; } = -1;
        internal long WorldGeneration { get; set; } = -1;
        internal RazerHidLightingBaseline? Baseline { get; set; }
        internal bool BaselineAttempted { get; set; }
        internal bool Touched { get; set; }
        internal bool TakeOverPrepared { get; set; }
        internal bool CustomEffectPrepared { get; set; }
        internal long CustomEffectPreparedAt { get; set; }
        internal bool ClockStarted { get; set; }
        internal DeviceLightingFrameQueue? Queue { get; set; }

        // A failed or interrupted write needs both takeover and the custom selector again.
        internal void ResetFrameState()
        {
            Frame = null;
            TakeOverPrepared = CustomEffectPrepared = false;
            CustomEffectPreparedAt = 0;
        }
    }
}
