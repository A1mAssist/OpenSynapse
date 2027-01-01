using System.Collections.Concurrent;
using System.Diagnostics;
using OpenSynapse.Windows.Devices;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.Windows.Lighting;

/// <summary>
/// A device-independent software-lighting frame. The producer creates one frame
/// per tick; the runtime projects that frame once for every compatible device.
/// </summary>
internal readonly record struct RazerHidSoftwareLightingFrame
{
    internal int Rows { get; }
    internal int Columns { get; }
    internal IReadOnlyList<RazerRgb> Pixels { get; }

    internal RazerHidSoftwareLightingFrame(int rows, int columns, IReadOnlyList<RazerRgb> pixels)
        : this()
    {
        if (rows < 1) throw new ArgumentOutOfRangeException(nameof(rows));
        if (columns < 1) throw new ArgumentOutOfRangeException(nameof(columns));
        ArgumentNullException.ThrowIfNull(pixels);
        if (pixels.Count != checked(rows * columns))
            throw new ArgumentException("The lighting frame pixel count does not match its dimensions.", nameof(pixels));

        Rows = rows;
        Columns = columns;
        Pixels = pixels.ToArray();
    }

    internal RazerRgb this[int row, int column] => Pixels[row * Columns + column];
}

/// <summary>
/// Drives software-generated frames to compatible RazerHid matrix devices.
/// Audio or other expensive sampling belongs in the frame provider and is
/// intentionally invoked once per tick, rather than once per device.
/// </summary>
internal sealed class RazerHidSoftwareLightingRuntime : IAsyncDisposable
{
    // Extended-matrix firmware can leave the custom-frame effect on its own
    // (idle, display power, re-enumeration) and then silently ignore row writes.
    // Re-arm the effect periodically so streaming recovers without a re-apply.
    private const long CustomEffectRefreshIntervalMs = 5_000;

    private readonly RazerHidDeviceService _service;
    private readonly Func<IReadOnlyList<RazerHidDeviceConnection>> _connections;
    private readonly Func<RazerHidDeviceConnection, bool> _isEnabled;
    private readonly Func<RazerHidDeviceConnection, bool> _isOverrideEnabled;
    private readonly Func<RazerHidDeviceConnection, bool> _targetFilter;
    private readonly string? _instanceId;
    private readonly Action<string>? _diagnostic;
    private readonly SemaphoreSlim _applyGate = new(1, 1);
    private readonly ConcurrentDictionary<string, AppliedFrame> _lastFrames = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, long> _customEffectPreparedAt = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, DeviceLightingFrameQueue> _frameQueues = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _lifecycleGate = new();
    private CancellationTokenSource? _runCancellation;
    private Task? _runTask;
    private int _disposed;
    private int _invalidateOutputState;

    internal RazerHidSoftwareLightingRuntime(
        RazerHidDeviceService service,
        Func<IReadOnlyList<RazerHidDeviceConnection>> connections,
        Func<RazerHidDeviceConnection, bool>? isEnabled = null,
        Func<RazerHidDeviceConnection, bool>? isOverrideEnabled = null,
        string? instanceId = null,
        Func<RazerHidDeviceConnection, bool>? targetFilter = null,
        Action<string>? diagnostic = null)
    {
        _service = service ?? throw new ArgumentNullException(nameof(service));
        _connections = connections ?? throw new ArgumentNullException(nameof(connections));
        _isEnabled = isEnabled ?? (static _ => true);
        _isOverrideEnabled = isOverrideEnabled ?? (static _ => true);
        _targetFilter = targetFilter ?? (static _ => true);
        _instanceId = instanceId;
        _diagnostic = diagnostic;
    }

    internal bool IsRunning => _runTask is { IsCompleted: false };

    /// <summary>
    /// A sleeping wireless device can keep its endpoint while dropping the armed
    /// custom effect. Forget the cached frame and retry backoff so the next tick
    /// selects the effect again and rewrites the current frame immediately.
    /// </summary>
    internal void InvalidateOutputState() => Volatile.Write(ref _invalidateOutputState, 1);

    /// <summary>
    /// Starts a single frame loop. The provider is called once per interval;
    /// an existing loop is cancelled and replaced.
    /// </summary>
    internal async Task StartOrReplaceAsync(
        Func<CancellationToken, ValueTask<IReadOnlyList<RazerRgb>>> frameProvider,
        int sourceRows,
        int sourceColumns,
        TimeSpan frameInterval,
        CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        ArgumentNullException.ThrowIfNull(frameProvider);
        if (sourceRows < 1) throw new ArgumentOutOfRangeException(nameof(sourceRows));
        if (sourceColumns < 1) throw new ArgumentOutOfRangeException(nameof(sourceColumns));
        if (frameInterval <= TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(frameInterval));

        Task? previous;
        lock (_lifecycleGate)
        {
            previous = _runTask;
            _runCancellation?.Cancel();
        }

        if (previous is not null)
        {
            try { await previous.ConfigureAwait(false); }
            catch (OperationCanceledException) { }
        }
        await ClearStateAsync(cancellationToken).ConfigureAwait(false);

        lock (_lifecycleGate)
        {
            _runCancellation?.Dispose();
            _runCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            _runTask = RunAsync(frameProvider, sourceRows, sourceColumns, frameInterval, _runCancellation.Token);
        }
    }

    internal Task StartAsync(
        Func<CancellationToken, ValueTask<RazerHidSoftwareLightingFrame?>> frameProvider,
        TimeSpan frameInterval,
        CancellationToken cancellationToken = default) =>
        StartFrameLoopAsync(frameProvider, frameInterval, cancellationToken);

    private Task StartFrameLoopAsync(
        Func<CancellationToken, ValueTask<RazerHidSoftwareLightingFrame?>> frameProvider,
        TimeSpan frameInterval,
        CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        ArgumentNullException.ThrowIfNull(frameProvider);
        if (frameInterval <= TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(frameInterval));

        lock (_lifecycleGate)
        {
            if (IsRunning)
                return Task.CompletedTask;
            _runCancellation?.Dispose();
            _runCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            _runTask = RunFrameAsync(frameProvider, frameInterval, _runCancellation.Token);
            return Task.CompletedTask;
        }
    }

    internal async Task StopAsync(CancellationToken cancellationToken = default)
    {
        Task? runTask;
        CancellationTokenSource? runCancellation;
        lock (_lifecycleGate)
        {
            runCancellation = _runCancellation;
            runCancellation?.Cancel();
            runTask = _runTask;
        }

        if (runTask is not null)
        {
            try { await runTask.ConfigureAwait(false); }
            catch (OperationCanceledException) when (runCancellation?.IsCancellationRequested == true) { }
        }

        lock (_lifecycleGate)
        {
            if (ReferenceEquals(_runTask, runTask))
            {
                _runTask = null;
                if (ReferenceEquals(_runCancellation, runCancellation))
                {
                    runCancellation?.Dispose();
                    _runCancellation = null;
                }
            }
        }

        // Stopping the frame queues is part of reaching the stopped state, not
        // optional work cancelled by the caller's timeout. Skipping it left
        // failed frames retrying in the background after a display/lock pause.
        await ClearStateAsync(CancellationToken.None).ConfigureAwait(false);
    }

    internal Task StopAllAsync(CancellationToken cancellationToken = default) => StopAsync(cancellationToken);

    internal Task StopAsync(string instanceId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(instanceId);
        return StopAsync(cancellationToken);
    }

    /// <summary>
    /// Applies one frame immediately. Returns false when no compatible device
    /// is currently available; disabled or non-Chroma devices are ignored.
    /// </summary>
    internal async Task<bool> ApplyFrameAsync(
        RazerHidSoftwareLightingFrame source,
        CancellationToken cancellationToken = default,
        bool waitForWrites = true)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);

        var targets = _connections()
            .Where(connection => connection.IsReady &&
                connection.Definition.MatrixDimensions is not null &&
                connection.Capabilities.Contains(RazerHidBackendCapability.MatrixFrameWrite) &&
                _isEnabled(connection) &&
                _isOverrideEnabled(connection) &&
                _targetFilter(connection) &&
                (_instanceId is null || StringComparer.OrdinalIgnoreCase.Equals(connection.InstanceId, _instanceId)))
            .ToArray();

        var writes = new List<Task<bool>>();
        await _applyGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (Interlocked.Exchange(ref _invalidateOutputState, 0) != 0)
            {
                foreach (var queue in _frameQueues.Values)
                    await queue.StopAsync().ConfigureAwait(false);
                _frameQueues.Clear();
                _lastFrames.Clear();
                _customEffectPreparedAt.Clear();
            }
            var targetIds = targets.Select(target => target.InstanceId)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var staleId in _frameQueues.Keys.Where(id => !targetIds.Contains(id)).ToArray())
            {
                await _frameQueues[staleId].StopAsync().ConfigureAwait(false);
                _frameQueues.Remove(staleId);
                _lastFrames.TryRemove(staleId, out _);
            }

            if (targets.Length == 0)
                return false;

            foreach (var target in targets)
            {
                var dimensions = target.Definition.MatrixDimensions!;
                var frame = Resize(source, dimensions.Rows, dimensions.Columns);
                _service.CapsLockOverlay.Apply(target, frame);
                if (!_frameQueues.TryGetValue(target.InstanceId, out var queue))
                {
                    Action<string>? log = _diagnostic is null ? null :
                        message => _diagnostic($"software lighting pid={target.Definition.ProductId:X4}: {message}");
                    _frameQueues[target.InstanceId] = queue = new DeviceLightingFrameQueue(
                        DeviceLightingFrameQueue.IntervalFor(target.Definition),
                        exception =>
                        {
                            Debug.WriteLine($"Software lighting {target.Definition.DisplayName}: {exception.Message}");
                            log?.Invoke($"failed: {exception.Message}");
                        }, diagnostic: log);
                }
                writes.Add(queue.Publish(async token =>
                {
                    bool Current() => !token.IsCancellationRequested && !target.IsDisconnected &&
                        _isEnabled(target) && _isOverrideEnabled(target) && _targetFilter(target) &&
                        !_service.CapsLockOverlay.FnHeld(target.InstanceId) &&
                        _connections().Any(current => current.IsReady && !current.IsDisconnected &&
                            current.Definition.ProductId == target.Definition.ProductId && current.IsSameEndpoint(target));
                    if (!Current()) return false;
                    _lastFrames.TryGetValue(target.InstanceId, out var previous);
                    var now = Environment.TickCount64;
                    // Extended-frame devices need an explicit effect switch before
                    // their rows are visible; a firmware-side drop is invisible to
                    // the write path, so refresh the latch instead of trusting it.
                    var rearmEffect =
                        !RazerHidLightingProtocol.RequiresCustomFrameLatch(target.Definition) &&
                        (previous is null ||
                         !previous.Connection.IsSameEndpoint(target) ||
                         now - _customEffectPreparedAt.GetValueOrDefault(target.InstanceId, long.MinValue) >=
                             CustomEffectRefreshIntervalMs);
                    if (!rearmEffect &&
                        previous is not null &&
                        previous.Connection.IsSameEndpoint(target) &&
                        previous.Frame.AsSpan().SequenceEqual(frame) &&
                        now - previous.Timestamp < 2000) return false;
                    try
                    {
                        if (rearmEffect)
                        {
                            await _service.SetCustomFrameEffectAsync(target, token).ConfigureAwait(false);
                            if (!Current()) return false;
                            _customEffectPreparedAt[target.InstanceId] = now;
                        }
                        if (!Current()) return false;
                        await _service.SetCustomFrameAsync(target, frame, token, prepareEffect: false).ConfigureAwait(false);
                        if (_service.CapsLockOverlay.FnHeld(target.InstanceId))
                        {
                            _lastFrames.TryRemove(target.InstanceId, out _);
                            return false;
                        }
                        _lastFrames[target.InstanceId] = new AppliedFrame(target, frame, Environment.TickCount64);
                        return true;
                    }
                    catch
                    {
                        _lastFrames.TryRemove(target.InstanceId, out _);
                        _customEffectPreparedAt.TryRemove(target.InstanceId, out _);
                        throw;
                    }
                }, cancellationToken));
            }
        }
        finally
        {
            _applyGate.Release();
        }
        return !waitForWrites || (await Task.WhenAll(writes).ConfigureAwait(false)).Any(wrote => wrote);
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;

        try { await StopAsync().ConfigureAwait(false); }
        finally { _applyGate.Dispose(); }
    }

    private async Task RunAsync(
        Func<CancellationToken, ValueTask<IReadOnlyList<RazerRgb>>> frameProvider,
        int sourceRows,
        int sourceColumns,
        TimeSpan frameInterval,
        CancellationToken cancellationToken)
    {
        try
        {
            using var timer = new PeriodicTimer(frameInterval);
            do
            {
                var pixels = await frameProvider(cancellationToken).ConfigureAwait(false);
                await ApplyFrameAsync(
                    new RazerHidSoftwareLightingFrame(sourceRows, sourceColumns, pixels),
                    cancellationToken, waitForWrites: false).ConfigureAwait(false);
            }
            while (await timer.WaitForNextTickAsync(cancellationToken).ConfigureAwait(false));
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
    }

    private async Task RunFrameAsync(
        Func<CancellationToken, ValueTask<RazerHidSoftwareLightingFrame?>> frameProvider,
        TimeSpan frameInterval,
        CancellationToken cancellationToken)
    {
        try
        {
            using var timer = new PeriodicTimer(frameInterval);
            do
            {
                if (await frameProvider(cancellationToken).ConfigureAwait(false) is { } frame)
                    await ApplyFrameAsync(frame, cancellationToken, waitForWrites: false).ConfigureAwait(false);
            }
            while (await timer.WaitForNextTickAsync(cancellationToken).ConfigureAwait(false));
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
    }

    private async Task ClearStateAsync(CancellationToken cancellationToken)
    {
        await _applyGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await Task.WhenAll(_frameQueues.Values.Select(queue => queue.StopAsync())).ConfigureAwait(false);
            _frameQueues.Clear();
            _lastFrames.Clear();
            _customEffectPreparedAt.Clear();
        }
        finally { _applyGate.Release(); }
    }

    private static RazerHidColor[] Resize(
        RazerHidSoftwareLightingFrame source,
        int rows,
        int columns)
    {
        var result = new RazerHidColor[checked(rows * columns)];
        for (var row = 0; row < rows; row++)
        {
            var sourceRow = ResolveSourceIndex(row, source.Rows, rows);
            if (sourceRow < 0) continue;
            for (var column = 0; column < columns; column++)
            {
                var sourceColumn = ResolveSourceIndex(column, source.Columns, columns);
                if (sourceColumn < 0) continue;
                var color = source[sourceRow, sourceColumn];
                result[row * columns + column] = new RazerHidColor(color.Red, color.Green, color.Blue);
            }
        }
        return result;
    }

    /// <summary>
    /// A sparse device matrix keeps the source rows/columns 1:1 instead of
    /// stretching the picture into media or underglow rows it never had.
    /// </summary>
    private static int ResolveSourceIndex(int index, int sourceCount, int targetCount)
    {
        if (targetCount > sourceCount)
        {
            return index < sourceCount ? index : -1;
        }

        return sourceCount == 1 || targetCount == 1
            ? 0
            : (int)Math.Round(index * (sourceCount - 1d) / (targetCount - 1d));
    }

    private sealed record AppliedFrame(RazerHidDeviceConnection Connection, RazerHidColor[] Frame, long Timestamp);
}
