using OpenSynapse.Core.Lighting;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.Windows.Lighting;

public sealed record RazerASRockStudioPort(
    RazerASRockChannel Channel,
    string InstanceId,
    string DisplayName,
    int LedCount);

/// <summary>
/// Streams Studio frames to the verified ASRock Chroma channels. The service
/// enforces the vendor's 20 FPS frame gate and each channel's LED ceiling; the
/// router schedules one dirty channel per 50 ms slot and rotates channels so a
/// multi-channel board is never starved by the first channel in the list.
/// </summary>
public sealed class StudioASRockOutputRouter : IAsyncDisposable
{
    public const ushort ProductId = RazerASRockBoardCatalog.ProductId;
    private static readonly TimeSpan FrameInterval = TimeSpan.FromMilliseconds(50);

    private readonly RazerASRockService _service;
    private readonly Func<int, int, StudioEffectInput>? _inputProvider;
    private readonly TimeProvider _timeProvider;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly Dictionary<RazerASRockChannel, Output> _outputs = new();
    private readonly object _updateGate = new();
    private Func<RazerASRockStudioPort, IReadOnlyList<StudioLayerRender>>? _layersForPort;
    private StudioWorldRenderer? _world;
    private long _layersVersion;
    private HashSet<string>? _targetIds;
    private RazerASRockStudioPort[] _ports = [];
    private int _nextChannel;
    private DateTimeOffset _nextWriteAllowedAt;
    private int _invalidateOutputState;
    private int _stopped;
    private int _disposed;

    public StudioASRockOutputRouter(
        RazerASRockService service,
        Func<int, int, StudioEffectInput>? inputProvider = null,
        TimeProvider? timeProvider = null)
    {
        _service = service ?? throw new ArgumentNullException(nameof(service));
        _inputProvider = inputProvider;
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    public event Action<string, Exception>? WriteFailed;

    public event Action<string, Exception>? RestoreFailed;

    public IReadOnlyCollection<string> OwnedInstanceIds =>
        _outputs.Where(pair => pair.Value.Touched)
            .Select(pair => PortInstanceId(pair.Key))
            .ToArray();

    /// <summary>Optional card/profile restore, called under the gate for owned channels.</summary>
    public Func<IReadOnlyCollection<string>, Task>? RestoreTargetsAsync { get; set; }

    public void AttachWorld(StudioWorldRenderer world) =>
        _world = world ?? throw new ArgumentNullException(nameof(world));

    public IReadOnlyList<RazerASRockStudioPort> GetTargets() =>
        Volatile.Read(ref _ports).Where(port => IsSelected(port.InstanceId)).ToArray();

    /// <summary>
    /// Marks every channel's last frame stale without taking the apply gate. The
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
            await RestoreDepartedAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private bool IsSelected(string instanceId) =>
        Volatile.Read(ref _targetIds)?.Contains(instanceId) ?? true;

    public async Task<bool> RefreshAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        cancellationToken.ThrowIfCancellationRequested();
        if (!_service.Initialize().IsReady)
        {
            Volatile.Write(ref _ports, []);
            return false;
        }

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var board = _service.Availability.BoardProduct ?? "ASRock Taichi Razer Edition";
            var ports = Enum.GetValues<RazerASRockChannel>().Select(channel =>
            {
                var name = ChannelName(channel);
                return new RazerASRockStudioPort(
                    channel,
                    PortInstanceId(channel),
                    $"{board} · {name}",
                    RazerASRockProtocol.MaxLedCount(channel));
            }).ToArray();
            Volatile.Write(ref _ports, ports);
            return ports.Length > 0;
        }
        finally
        {
            _gate.Release();
        }
    }

    public void Update(Func<RazerASRockStudioPort, IReadOnlyList<StudioLayerRender>> layersForPort)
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
                _nextWriteAllowedAt = default;
                foreach (var output in _outputs.Values)
                {
                    output.LastFrame = null;
                    output.Pending = null;
                }
            }

            await RestoreDepartedAsync(cancellationToken).ConfigureAwait(false);
            var targets = GetTargets();
            if (targets.Count == 0) return false;

            Func<RazerASRockStudioPort, IReadOnlyList<StudioLayerRender>>? layersForPort;
            long layersVersion;
            var worldGeneration = _world?.Generation ?? 0;
            lock (_updateGate)
            {
                layersForPort = _layersForPort;
                layersVersion = _layersVersion;
            }

            var dirty = new HashSet<RazerASRockChannel>();
            foreach (var port in targets)
            {
                _outputs.TryGetValue(port.Channel, out var output);
                if (output is not null && output.Source is not StudioWorldDeviceFrameSource &&
                    _world?.Canvas?.HasDevice(port.InstanceId) != true)
                    output.WorldGeneration = worldGeneration;
                if (output is null ||
                    output.LedCount != port.LedCount ||
                    output.WorldGeneration != worldGeneration)
                {
                    var old = output;
                    var source = _world?.CreateSource(
                                     port.InstanceId,
                                     1,
                                     port.LedCount,
                                     1,
                                     port.LedCount,
                                     null)
                                 ?? new StudioDeviceFrameSource(1, port.LedCount, _inputProvider);
                    output = new Output(source, port.LedCount)
                    {
                        WorldGeneration = worldGeneration,
                    };
                    if (old is not null)
                    {
                        output.LayersVersion = old.LayersVersion;
                        output.LastFrame = old.LastFrame;
                        output.Touched = old.Touched;
                        output.ClockStarted = old.ClockStarted;
                    }
                    _outputs[port.Channel] = output;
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
                    bytes[index * 3] = colors[index].Red;
                    bytes[index * 3 + 1] = colors[index].Green;
                    bytes[index * 3 + 2] = colors[index].Blue;
                }

                if (output.LastFrame is { } previous && previous.AsSpan().SequenceEqual(bytes)) continue;
                output.Pending = bytes;
                dirty.Add(port.Channel);
            }

            if (dirty.Count == 0) return true;
            var now = _timeProvider.GetUtcNow();
            if (now < _nextWriteAllowedAt) return true;

            // One call per 50 ms keeps the verified service ceiling. Rotate the
            // starting channel so every selected channel eventually gets a slot.
            var channelCount = Enum.GetValues<RazerASRockChannel>().Length;
            for (var attempt = 0; attempt < channelCount; attempt++)
            {
                var channel = (RazerASRockChannel)((_nextChannel + attempt) % channelCount);
                if (!dirty.Contains(channel)) continue;
                _outputs.TryGetValue(channel, out var output);
                if (output?.Pending is not { } pending) continue;
                try
                {
                    output.Touched = true;
                    if (!_service.ApplyCustomizedFrame(channel, output.LedCount, pending))
                    {
                        continue;
                    }

                    output.LastFrame = pending;
                    output.Pending = null;
                    _nextChannel = ((int)channel + 1) % channelCount;
                    _nextWriteAllowedAt = now + FrameInterval;
                    break;
                }
                catch (Exception exception) when (IsWriteFailure(exception))
                {
                    output.Pending = null;
                    output.LastFrame = null;
                    WriteFailed?.Invoke(PortDisplayName(channel), exception);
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
            var owned = _outputs.Where(pair => pair.Value.Touched).Select(pair => pair.Key).ToArray();
            if (owned.Length == 0)
            {
                _outputs.Clear();
                return;
            }

            try
            {
                if (RestoreTargetsAsync is { } restore)
                {
                    await restore(owned.Select(PortInstanceId).ToArray()).ConfigureAwait(false);
                }
                else
                {
                    // No per-channel readback exists in the verified RzASRock client.
                    _service.ApplyDefaultEffect();
                }

                foreach (var channel in owned) _outputs.Remove(channel);
                _outputs.Clear();
            }
            catch (Exception exception) when (IsWriteFailure(exception))
            {
                RestoreFailed?.Invoke("ASRock Chroma", exception);
                if (throwOnFailure) throw;
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task RestoreDepartedAsync(CancellationToken cancellationToken)
    {
        foreach (var (channel, output) in _outputs.ToArray())
        {
            if (IsSelected(PortInstanceId(channel)) || !output.Touched) continue;
            try
            {
                if (RestoreTargetsAsync is { } restore)
                    await restore([PortInstanceId(channel)]).ConfigureAwait(false);
                else
                    _service.ApplyDefaultEffect();
                output.Touched = false;
                output.Pending = null;
                output.LastFrame = null;
            }
            catch (Exception exception) when (IsWriteFailure(exception))
            {
                RestoreFailed?.Invoke(PortDisplayName(channel), exception);
                throw;
            }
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

    private static string PortInstanceId(RazerASRockChannel channel) =>
        $"asrock:{RazerASRockBoardCatalog.ProductId:X4}:{(int)channel}";

    private static string PortDisplayName(RazerASRockChannel channel) =>
        $"ASRock Chroma · {ChannelName(channel)}";

    private static string ChannelName(RazerASRockChannel channel) => channel switch
    {
        RazerASRockChannel.Channel12V1 => "12V RGB 1",
        RazerASRockChannel.Channel12V2 => "12V RGB 2",
        RazerASRockChannel.Channel5V1 => "5V ARGB 1",
        RazerASRockChannel.Channel5V2 => "5V ARGB 2",
        RazerASRockChannel.Pch => "PCH",
        RazerASRockChannel.IoCover => "I/O Cover",
        RazerASRockChannel.Side => "Side",
        _ => channel.ToString(),
    };

    private static bool IsWriteFailure(Exception exception) =>
        exception switch
        {
            ObjectDisposedException or OperationCanceledException => false,
            IOException or UnauthorizedAccessException or TimeoutException or
                InvalidOperationException or InvalidDataException or NotSupportedException or
                RazerASRockException or System.ComponentModel.Win32Exception => true,
            _ => false,
        };

    private sealed class Output
    {
        internal Output(StudioDeviceFrameSource source, int ledCount)
        {
            Source = source;
            LedCount = ledCount;
        }

        internal StudioDeviceFrameSource Source { get; }
        internal int LedCount { get; }
        internal byte[]? LastFrame { get; set; }
        internal byte[]? Pending { get; set; }
        internal bool Touched { get; set; }
        internal bool ClockStarted { get; set; }
        internal long LayersVersion { get; set; } = -1;
        internal long WorldGeneration { get; set; } = -1;
    }
}
