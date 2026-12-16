using OpenSynapse.Core.Lighting;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.Windows.Lighting;

/// <summary>One Razer IoT device region that can receive Studio frames.</summary>
public sealed record RazerIotStudioTarget(
    string InstanceId,
    RazerIotDevice Device,
    byte RegionId,
    int Rows,
    int Columns)
{
    public string DisplayName => Device.DisplayName;
    public ushort ProductId => Device.ProductId;
}

/// <summary>Hardware state captured before Studio takes over an IoT region.</summary>
public sealed record RazerIotStudioBaseline(
    byte BrightnessProfileId,
    byte BrightnessRegionId,
    int BrightnessPercent,
    RazerIotEffectState Effect);

/// <summary>
/// Renders Studio layers for connected Razer IoT regions and sends each frame
/// through the IoT transport. RazerIotService chooses the verified legacy
/// SetChromaFrame command for 030C and SetChromaFrameV2 for the other products.
/// </summary>
public sealed class StudioIotOutputRouter : IAsyncDisposable
{
    private readonly Func<IReadOnlyList<RazerIotStudioTarget>> _targets;
    private readonly Func<RazerIotStudioTarget, CancellationToken, Task<RazerIotStudioBaseline>> _captureBaseline;
    private readonly Func<RazerIotStudioTarget, RazerIotStudioBaseline, CancellationToken, Task> _restoreBaseline;
    private readonly Func<RazerIotStudioTarget, RazerIotFrame, CancellationToken, Task> _writeFrame;
    private readonly Func<int, int, StudioEffectInput>? _inputProvider;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly Dictionary<string, Output> _outputs = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _updateGate = new();
    private Func<RazerIotStudioPort, IReadOnlyList<StudioLayerRender>>? _layersForPort;
    private StudioWorldRenderer? _world;
    private long _layersVersion;
    private IReadOnlyList<RazerIotStudioTarget> _activeTargets = [];
    private RazerIotStudioPort[] _ports = [];
    private HashSet<string>? _targetIds;
    private int _invalidateOutputState;
    private int _stopped;
    private int _disposed;

    public StudioIotOutputRouter(
        Func<IReadOnlyList<RazerIotStudioTarget>> targets,
        Func<RazerIotStudioTarget, CancellationToken, Task<RazerIotStudioBaseline>> captureBaseline,
        Func<RazerIotStudioTarget, RazerIotStudioBaseline, CancellationToken, Task> restoreBaseline,
        Func<RazerIotStudioTarget, RazerIotFrame, CancellationToken, Task> writeFrame,
        Func<int, int, StudioEffectInput>? inputProvider = null)
    {
        _targets = targets ?? throw new ArgumentNullException(nameof(targets));
        _captureBaseline = captureBaseline ?? throw new ArgumentNullException(nameof(captureBaseline));
        _restoreBaseline = restoreBaseline ?? throw new ArgumentNullException(nameof(restoreBaseline));
        _writeFrame = writeFrame ?? throw new ArgumentNullException(nameof(writeFrame));
        _inputProvider = inputProvider;
    }

    public event Action<string, Exception>? WriteFailed;

    public event Action<string, Exception>? RestoreFailed;

    public IReadOnlyCollection<string> OwnedInstanceIds =>
        _outputs.Where(pair => pair.Value.Touched).Select(pair => pair.Key).ToArray();

    public void AttachWorld(StudioWorldRenderer world) =>
        _world = world ?? throw new ArgumentNullException(nameof(world));

    public IReadOnlyList<RazerIotStudioPort> GetTargets() =>
        Volatile.Read(ref _ports).Where(port => IsSelected(port.InstanceId)).ToArray();

    /// <summary>
    /// Marks every region's last frame stale without taking the apply gate. The
    /// resume callback runs on the UI thread while the pump may hold the gate,
    /// so the flag is consumed at the start of the next ApplyAsync instead.
    /// </summary>
    public void InvalidateOutputState()
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        Volatile.Write(ref _invalidateOutputState, 1);
    }

    public async Task SetTargetsAsync(
        IReadOnlyCollection<string>? targetIds,
        CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        var selected = targetIds?.ToHashSet(StringComparer.OrdinalIgnoreCase);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            Volatile.Write(ref _targetIds, selected);
            await RestoreDepartedAsync(false, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private bool IsSelected(string id) => Volatile.Read(ref _targetIds)?.Contains(id) ?? true;

    public async Task<bool> RefreshAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        cancellationToken.ThrowIfCancellationRequested();
        var targets = _targets();
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            _activeTargets = targets.ToArray();
            var ports = new RazerIotStudioPort[_activeTargets.Count];
            for (var index = 0; index < ports.Length; index++)
            {
                var target = _activeTargets[index];
                ports[index] = new RazerIotStudioPort(
                    target.InstanceId,
                    target,
                    target.Rows,
                    target.Columns);
            }

            Volatile.Write(ref _ports, ports);
            foreach (var key in _outputs.Keys.Where(key =>
                         ports.All(port => !string.Equals(port.InstanceId, key, StringComparison.OrdinalIgnoreCase)))
                     .ToArray())
            {
                await RestoreOutputAsync(key, cancellationToken).ConfigureAwait(false);
            }

            return ports.Length > 0;
        }
        finally
        {
            _gate.Release();
        }
    }

    public void Update(Func<RazerIotStudioPort, IReadOnlyList<StudioLayerRender>> layersForPort)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        ArgumentNullException.ThrowIfNull(layersForPort);
        lock (_updateGate)
        {
            _layersForPort = layersForPort;
            _layersVersion++;
        }
        Volatile.Write(ref _stopped, 0);
    }

    public async Task<bool> ApplyAsync(TimeSpan elapsed, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        cancellationToken.ThrowIfCancellationRequested();
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (Volatile.Read(ref _stopped) != 0) return false;
            if (Interlocked.Exchange(ref _invalidateOutputState, 0) != 0)
            {
                foreach (var output in _outputs.Values)
                {
                    output.Frame = null;
                }
            }

            await RestoreDepartedAsync(false, cancellationToken).ConfigureAwait(false);
            var targets = GetTargets();
            if (targets.Count == 0) return false;

            Func<RazerIotStudioPort, IReadOnlyList<StudioLayerRender>>? layersForPort;
            long layersVersion;
            var worldGeneration = _world?.Generation ?? 0;
            lock (_updateGate)
            {
                layersForPort = _layersForPort;
                layersVersion = _layersVersion;
            }

            foreach (var port in targets)
            {
                var target = _activeTargets.FirstOrDefault(item =>
                    string.Equals(item.InstanceId, port.InstanceId, StringComparison.OrdinalIgnoreCase));
                if (target is null) continue;

                _outputs.TryGetValue(port.InstanceId, out var output);
                if (output is not null && output.Source is not StudioWorldDeviceFrameSource &&
                    _world?.Canvas?.HasDevice(port.InstanceId) != true)
                    output.WorldGeneration = worldGeneration;
                if (output is null ||
                    output.Rows != port.Rows ||
                    output.Columns != port.Columns ||
                    output.WorldGeneration != worldGeneration)
                {
                    var old = output;
                    var source = _world?.CreateSource(
                                     port.InstanceId,
                                     port.Rows,
                                     port.Columns,
                                     port.Rows,
                                     port.Columns,
                                     null,
                                     0)
                                 ?? new StudioDeviceFrameSource(port.Rows, port.Columns, _inputProvider);
                    output = new Output(source, port.Rows, port.Columns)
                    {
                        WorldGeneration = worldGeneration,
                    };
                    if (old is not null)
                    {
                        output.Frame = old.Frame;
                        output.Baseline = old.Baseline;
                        output.BaselineCaptured = old.BaselineCaptured;
                        output.Touched = old.Touched;
                    }
                    _outputs[port.InstanceId] = output;
                }

                if (output.LayersVersion != layersVersion)
                {
                    output.Source.Update(layersForPort?.Invoke(port) ?? []);
                    output.LayersVersion = layersVersion;
                }

                if (!output.ClockStarted)
                {
                    if (output.Source is not StudioWorldDeviceFrameSource && elapsed > TimeSpan.Zero)
                        await output.Source.RenderAsync(TimeSpan.Zero, cancellationToken).ConfigureAwait(false);
                    output.ClockStarted = true;
                }
                var colors = await output.Source.RenderAsync(elapsed, cancellationToken).ConfigureAwait(false);
                var bytes = new byte[colors.Count * 3];
                for (var index = 0; index < colors.Count; index++)
                {
                    var color = colors[index];
                    bytes[index * 3] = color.Red;
                    bytes[index * 3 + 1] = color.Green;
                    bytes[index * 3 + 2] = color.Blue;
                }

                if (output.Frame is { } previous && previous.AsSpan().SequenceEqual(bytes)) continue;
                if (!output.BaselineCaptured)
                {
                    try
                    {
                        output.Baseline = await _captureBaseline(target, cancellationToken).ConfigureAwait(false);
                        output.BaselineCaptured = true;
                    }
                    catch (Exception exception) when (IsWriteFailure(exception))
                    {
                        WriteFailed?.Invoke(port.DisplayName, exception);
                        continue;
                    }
                }

                var frame = new RazerIotFrame(
                    port.RegionId,
                    0,
                    port.Rows - 1,
                    0,
                    port.Columns - 1,
                    bytes);
                try
                {
                    output.Touched = true;
                    await _writeFrame(target, frame, cancellationToken).ConfigureAwait(false);
                    output.Frame = bytes;
                }
                catch (Exception exception) when (IsWriteFailure(exception))
                {
                    output.Frame = null;
                    WriteFailed?.Invoke(port.DisplayName, exception);
                }
            }

            return true;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task StopAsync(
        bool throwOnFailure = true,
        CancellationToken cancellationToken = default)
    {
        Volatile.Write(ref _stopped, 1);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            Exception? failure = null;
            foreach (var key in _outputs.Keys.ToArray())
            {
                try
                {
                    await RestoreOutputAsync(key, cancellationToken).ConfigureAwait(false);
                }
                catch (Exception exception) when (IsWriteFailure(exception))
                {
                    failure ??= exception;
                }
            }

            if (failure is not null && throwOnFailure) throw failure;
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task RestoreDepartedAsync(bool all, CancellationToken cancellationToken)
    {
        foreach (var key in _outputs.Keys.ToArray())
        {
            if (all || !IsSelected(key))
            {
                await RestoreOutputAsync(key, cancellationToken).ConfigureAwait(false);
            }
        }
    }

    private async Task RestoreOutputAsync(string instanceId, CancellationToken cancellationToken)
    {
        if (!_outputs.TryGetValue(instanceId, out var output)) return;
        output.Frame = null;
        if (!output.Touched)
        {
            _outputs.Remove(instanceId);
            return;
        }

        var target = _activeTargets.FirstOrDefault(item =>
            string.Equals(item.InstanceId, instanceId, StringComparison.OrdinalIgnoreCase));
        if (target is null)
        {
            _outputs.Remove(instanceId);
            return;
        }

        try
        {
            if (!output.BaselineCaptured || output.Baseline is not { } baseline)
                throw new InvalidOperationException("The IoT lighting state before Studio could not be captured.");
            await _restoreBaseline(target, baseline, cancellationToken).ConfigureAwait(false);
            _outputs.Remove(instanceId);
        }
        catch (Exception exception) when (IsWriteFailure(exception))
        {
            RestoreFailed?.Invoke(target.DisplayName, exception);
            throw;
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        try
        {
            await StopAsync(throwOnFailure: false).ConfigureAwait(false);
        }
        catch (Exception exception) when (IsWriteFailure(exception))
        {
        }
        finally
        {
            _gate.Dispose();
        }
    }

    private static bool IsWriteFailure(Exception exception) =>
        exception switch
        {
            ObjectDisposedException or OperationCanceledException => false,
            IOException or UnauthorizedAccessException or TimeoutException or
                InvalidOperationException or InvalidDataException or NotSupportedException or
                RazerIotException or System.ComponentModel.Win32Exception or
                System.Runtime.InteropServices.COMException => true,
            _ => false,
        };

    private sealed class Output
    {
        internal Output(StudioDeviceFrameSource source, int rows, int columns)
        {
            Source = source;
            Rows = rows;
            Columns = columns;
        }

        internal StudioDeviceFrameSource Source { get; }
        internal int Rows { get; }
        internal int Columns { get; }
        internal byte[]? Frame { get; set; }
        internal RazerIotStudioBaseline? Baseline { get; set; }
        internal bool BaselineCaptured { get; set; }
        internal bool Touched { get; set; }
        internal bool ClockStarted { get; set; }
        internal long LayersVersion { get; set; } = -1;
        internal long WorldGeneration { get; set; } = -1;
    }
}

public sealed record RazerIotStudioPort(
    string InstanceId,
    RazerIotStudioTarget Target,
    int Rows,
    int Columns)
{
    public string DisplayName => Target.DisplayName;
    public ushort ProductId => Target.ProductId;
    public byte RegionId => Target.RegionId;
}
