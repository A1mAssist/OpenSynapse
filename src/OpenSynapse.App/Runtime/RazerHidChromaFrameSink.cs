using System.Collections.Concurrent;
using OpenSynapse.Core.Devices;
using OpenSynapse.Windows.Devices;
using OpenSynapse.Windows.Lighting;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.App.Runtime;

internal sealed class RazerHidChromaFrameSink
{
    private const int SourceRows = 6;
    private const int SourceColumns = 22;
    private readonly RazerHidDeviceService _service;
    private readonly Func<IReadOnlyList<RazerHidDeviceConnection>> _connections;
    private readonly Func<RazerHidDeviceConnection, bool> _lightingEnabled;
    private readonly Func<RazerHidDeviceConnection, bool> _chromaOverrideEnabled;
    private readonly Func<RazerHidDeviceConnection, int?>? _frameRateLimit;
    private readonly Action<string>? _diagnostic;
    private readonly ConcurrentDictionary<string, string> _outputErrors = new(StringComparer.OrdinalIgnoreCase);
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly ConcurrentDictionary<string, FrameState> _lastFrames = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, RazerHidDeviceConnection> _customEffectPrepared =
        new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, RazerHidLightingBaseline?> _baselines =
        new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, byte> _baselineAttempted = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, RazerHidDeviceConnection> _baselineConnections = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, DeviceLightingFrameQueue> _frameQueues = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, RazerHidColor[]> _frameBuffers = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<RazerHidDeviceConnection> _targets = [];
    private readonly HashSet<string> _targetIds = new(StringComparer.OrdinalIgnoreCase);
    private long _sessionVersion;
    private volatile bool _restoring;

    internal RazerHidChromaFrameSink(
        RazerHidDeviceService service,
        Func<IReadOnlyList<RazerHidDeviceConnection>> connections,
        Func<RazerHidDeviceConnection, bool> lightingEnabled,
        Func<RazerHidDeviceConnection, bool> chromaOverrideEnabled,
        Func<RazerHidDeviceConnection, int?>? frameRateLimit = null,
        Action<string>? diagnostic = null)
    {
        _service = service ?? throw new ArgumentNullException(nameof(service));
        _connections = connections ?? throw new ArgumentNullException(nameof(connections));
        _lightingEnabled = lightingEnabled ?? throw new ArgumentNullException(nameof(lightingEnabled));
        _chromaOverrideEnabled = chromaOverrideEnabled ?? throw new ArgumentNullException(nameof(chromaOverrideEnabled));
        _frameRateLimit = frameRateLimit;
        _diagnostic = diagnostic;
    }

    internal event Action<string, string?>? OutputErrorChanged;

    private void SetOutputError(string id, string? error)
    {
        if (error is null)
        {
            if (_outputErrors.TryRemove(id, out _)) OutputErrorChanged?.Invoke(id, null);
        }
        else if (!_outputErrors.TryGetValue(id, out var previous) || previous != error)
        {
            _outputErrors[id] = error;
            OutputErrorChanged?.Invoke(id, error);
        }
    }

    internal async Task RetryTargetAsync(string instanceId, CancellationToken token = default)
    {
        Task<bool>? retry = null;
        await _gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            if (_frameQueues.TryGetValue(instanceId, out var queue))
                retry = queue.RetryAsync(token, () =>
                {
                    _lastFrames.TryRemove(instanceId, out _);
                    _customEffectPrepared.TryRemove(instanceId, out _);
                });
        }
        finally { _gate.Release(); }
        if (retry is not null) await retry.ConfigureAwait(false);
    }

    internal Task<bool> ApplyAsync(
        IReadOnlyList<RazerRgb> sourceFrame,
        CancellationToken cancellationToken = default,
        bool waitForWrites = true) =>
        ApplyAsync(sourceFrame, SourceRows, SourceColumns, category: null, cancellationToken, waitForWrites);

    internal async Task<bool> ApplyAsync(
        IReadOnlyList<RazerRgb> sourceFrame,
        int sourceRows,
        int sourceColumns,
        DeviceCategory? category,
        CancellationToken cancellationToken = default,
        bool waitForWrites = true)
    {
        ArgumentNullException.ThrowIfNull(sourceFrame);
        if (sourceRows <= 0 || sourceColumns <= 0 ||
            sourceFrame.Count != sourceRows * sourceColumns)
        {
            throw new ArgumentException("The Chroma source frame does not match its dimensions.", nameof(sourceFrame));
        }

        if (_restoring) return false;
        var version = Volatile.Read(ref _sessionVersion);
        var writes = new List<Task<bool>>();
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_restoring || version != Volatile.Read(ref _sessionVersion))
            {
                return false;
            }
            _targets.Clear();
            foreach (var connection in _connections())
            {
                if (connection.IsReady &&
                    !RazerPeripheralFirmwareMaintenance.IsMaintained(connection.Definition.ProductId, connection.InstanceId) &&
                    connection.Definition.MatrixDimensions is not null &&
                    connection.Capabilities.Contains(RazerHidBackendCapability.MatrixFrameWrite) &&
                    _lightingEnabled(connection) &&
                    _chromaOverrideEnabled(connection))
                {
                    _targets.Add(connection);
                }
            }
            _targetIds.Clear();
            foreach (var target in _targets) _targetIds.Add(target.InstanceId);
            foreach (var staleId in _frameQueues.Keys
                         .Where(id => !_targetIds.Contains(id))
                         .ToArray())
            {
                await _frameQueues[staleId].StopAsync().ConfigureAwait(false);
                _frameQueues.Remove(staleId);
                _frameBuffers.Remove(staleId);
                _lastFrames.TryRemove(staleId, out _);
                _customEffectPrepared.TryRemove(staleId, out _);
                SetOutputError(staleId, null);
            }
            foreach (var target in _targets.Where(connection => category is null || connection.Definition.Category == category))
            {
                var dimensions = target.Definition.MatrixDimensions!;
                var frameLength = dimensions.Rows * dimensions.Columns;
                if (!_frameBuffers.TryGetValue(target.InstanceId, out var buffer) || buffer is null ||
                    buffer.Length != frameLength)
                {
                    _frameBuffers[target.InstanceId] = buffer = new RazerHidColor[frameLength];
                }
                ResizeInto(sourceFrame, sourceRows, sourceColumns,
                    dimensions.Rows, dimensions.Columns, buffer);
                _service.CapsLockOverlay.Apply(target, buffer);
                if (_lastFrames.TryGetValue(target.InstanceId, out var previous) &&
                    previous.Connection.IsSameEndpoint(target) &&
                    previous.Frame.AsSpan().SequenceEqual(buffer) &&
                    Environment.TickCount64 - previous.Timestamp < 1500)
                {
                    continue;
                }
                // The queue worker can run after the next tick replaces the render
                // buffer, so the queued frame stays an owned snapshot.
                var frame = buffer.ToArray();

                if (!_frameQueues.TryGetValue(target.InstanceId, out var queue))
                {
                    _frameQueues[target.InstanceId] = queue = new DeviceLightingFrameQueue(
                        DeviceLightingFrameQueue.IntervalFor(target.Definition),
                        exception =>
                        {
                            SetOutputError(target.InstanceId, exception.Message);
                            _diagnostic?.Invoke($"Chroma {target.Definition.DisplayName}: {exception.Message}");
                        },
                        () => SetOutputError(target.InstanceId, null),
                        message => _diagnostic?.Invoke($"Chroma {target.Definition.DisplayName}: {message}"));
                }
                writes.Add(queue.Publish(async token =>
                {
                    using var maintenance = RazerPeripheralFirmwareMaintenance.TryEnterOperation(
                        target.Definition.ProductId, target.InstanceId);
                    bool CanWrite() => !_restoring && version == Volatile.Read(ref _sessionVersion) &&
                        !_service.CapsLockOverlay.FnHeld(target.InstanceId) &&
                        _lightingEnabled(target) && _chromaOverrideEnabled(target) &&
                        _connections().Any(current => current.IsReady && current.IsSameEndpoint(target));
                    if (maintenance is null || !CanWrite()) return false;
                    if (_lastFrames.TryGetValue(target.InstanceId, out var previous) &&
                        previous.Connection.IsSameEndpoint(target) &&
                        previous.Frame.AsSpan().SequenceEqual(frame) &&
                        Environment.TickCount64 - previous.Timestamp < 2000) return false;
                    try
                    {
                        if (!_customEffectPrepared.TryGetValue(target.InstanceId, out var prepared) ||
                            !prepared.IsSameEndpoint(target))
                        {
                            if (_baselineConnections.TryGetValue(target.InstanceId, out var original) &&
                                (original.IsDisconnected || !original.IsSameEndpoint(target)))
                                ForgetBaseline(target.InstanceId);
                            if (_baselineAttempted.TryAdd(target.InstanceId, 0))
                            {
                                _baselineConnections[target.InstanceId] = target;
                                _baselines[target.InstanceId] = null;
                                _baselines[target.InstanceId] = await RazerHidLightingBaseline
                                    .CaptureAsync(_service, target, token).ConfigureAwait(false);
                            }
                            if (!CanWrite()) return false;
                            await _service.SetCustomFrameEffectAsync(target, token).ConfigureAwait(false);
                            _customEffectPrepared[target.InstanceId] = target;
                        }
                        if (!CanWrite()) return false;
                        await _service.SetCustomFrameAsync(target, frame, token, prepareEffect: false).ConfigureAwait(false);
                        if (_service.CapsLockOverlay.FnHeld(target.InstanceId))
                        {
                            _customEffectPrepared.TryRemove(target.InstanceId, out _);
                            _lastFrames.TryRemove(target.InstanceId, out _);
                            return false;
                        }
                        _lastFrames[target.InstanceId] = new FrameState(target, frame, Environment.TickCount64);
                        return true;
                    }
                    catch
                    {
                        _lastFrames.TryRemove(target.InstanceId, out _);
                        _customEffectPrepared.TryRemove(target.InstanceId, out _);
                        throw;
                    }
                }, cancellationToken, DeviceLightingFrameQueue.IntervalFor(target.Definition, _frameRateLimit?.Invoke(target))));
            }
        }
        finally
        {
            _gate.Release();
        }
        return writes.Count > 0 && (!waitForWrites || (await Task.WhenAll(writes).ConfigureAwait(false)).Any(wrote => wrote));
    }

    /// <summary>Hands every device that received a frame back to its own effect.</summary>
    internal async Task RestoreAsync(CancellationToken cancellationToken = default, bool restoreLighting = true)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            _restoring = true;
            Interlocked.Increment(ref _sessionVersion);
            await Task.WhenAll(_frameQueues.Values.Select(queue => queue.StopAsync())).ConfigureAwait(false);
            _frameQueues.Clear();
            if (!restoreLighting) return;
            foreach (var (instanceId, baseline) in _baselines.ToArray())
            {
                var connection = _connections().FirstOrDefault(candidate =>
                    candidate.IsReady &&
                    StringComparer.OrdinalIgnoreCase.Equals(candidate.InstanceId, instanceId));
                if (connection is null || !_baselineConnections.TryGetValue(instanceId, out var original) ||
                    original.IsDisconnected || !original.IsSameEndpoint(connection))
                {
                    ForgetBaseline(instanceId);
                    continue;
                }
                using var maintenance = RazerPeripheralFirmwareMaintenance.TryEnterOperation(
                    connection.Definition.ProductId, connection.InstanceId);
                if (maintenance is null) continue;
                try
                {
                    if (baseline is null)
                    {
                        if (!await RazerHidLightingBaseline.ApplyExitEffectAsync(
                                _service, connection, cancellationToken).ConfigureAwait(false))
                            throw new NotSupportedException("No Chroma exit effect is available.");
                        SetOutputError(instanceId, null);
                        ForgetBaseline(instanceId);
                        continue;
                    }
                    var failures = await baseline.RestoreAsync(_service, connection, cancellationToken)
                        .ConfigureAwait(false);
                    if (failures.Count != 0)
                        throw new InvalidOperationException("Chroma lighting restore failed.", new AggregateException(failures));
                    SetOutputError(instanceId, null);
                    ForgetBaseline(instanceId);
                }
                catch (Exception exception) when (RazerHidLightingBaseline.IsDeviceFailure(exception))
                {
                    SetOutputError(instanceId, exception.Message);
                    _diagnostic?.Invoke($"Chroma restore for {instanceId} failed: {exception.Message}");
                }
            }

        }
        finally
        {
            _lastFrames.Clear();
            _customEffectPrepared.Clear();
            _frameBuffers.Clear();
            if (!restoreLighting)
                foreach (var id in _baselineConnections.Keys) ForgetBaseline(id);
            _restoring = false;
            _gate.Release();
        }
    }

    private void ForgetBaseline(string id)
    {
        _baselines.TryRemove(id, out _);
        _baselineAttempted.TryRemove(id, out _);
        _baselineConnections.TryRemove(id, out _);
    }

    private sealed record FrameState(
        RazerHidDeviceConnection Connection,
        RazerHidColor[] Frame, long Timestamp);

    private static void ResizeInto(
        IReadOnlyList<RazerRgb> source,
        int sourceRows,
        int sourceColumns,
        int rows,
        int columns,
        RazerHidColor[] destination)
    {
        for (var row = 0; row < rows; row++)
        {
            var sourceRow = rows > sourceRows
                ? (row < sourceRows ? row : -1)
                : (rows == 1 ? 0 : (int)Math.Round(row * (sourceRows - 1d) / (rows - 1d)));
            if (sourceRow < 0) continue;
            for (var column = 0; column < columns; column++)
            {
                var sourceColumn = columns > sourceColumns
                    ? (column < sourceColumns ? column : -1)
                    : (columns == 1 ? 0 : (int)Math.Round(column * (sourceColumns - 1d) / (columns - 1d)));
                if (sourceColumn < 0) continue;
                var color = source[sourceRow * sourceColumns + sourceColumn];
                destination[row * columns + column] = new RazerHidColor(color.Red, color.Green, color.Blue);
            }
        }
    }
}
