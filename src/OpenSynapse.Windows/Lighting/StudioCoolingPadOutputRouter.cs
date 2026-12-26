using System.Collections.Concurrent;
using OpenSynapse.Core.Lighting;
using OpenSynapse.Windows.Devices;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.Windows.Lighting;

/// <summary>One cooling pad light strip that the studio can reach on its 0F channel.</summary>
public sealed record RazerCoolingPadStudioTarget(
    string InstanceId,
    RazerCoolingPadService Service,
    string DisplayName)
{
    public ushort ProductId => Service.ProductId;

    // Project selection is logical. A saved strip state belongs to one physical pad.
    internal string? PhysicalKey => Service.PhysicalDeviceKey is { } key &&
        (key.StartsWith("container:", StringComparison.OrdinalIgnoreCase) ||
         key.StartsWith("usb-parent:", StringComparison.OrdinalIgnoreCase))
        ? key : null;
    internal string OutputKey => PhysicalKey ?? InstanceId;

    internal bool Matches(RazerCoolingPadService service) => ReferenceEquals(Service, service) ||
        PhysicalKey is { } key && StringComparer.OrdinalIgnoreCase.Equals(key, service.PhysicalDeviceKey);
}

/// <summary>The effect and brightness the pad showed before Studio took over its strip.</summary>
public sealed record RazerCoolingPadStudioBaseline(
    int BrightnessPercent,
    byte EffectId,
    byte Flags,
    byte Rate,
    IReadOnlyList<byte> Colors);

/// <summary>
/// Renders the studio stack onto the cooling pad's single colour region. The pad
/// has no addressable LEDs; every frame becomes the static colour of its one
/// strip region. Each lighting write reads the effect back and shares the fan
/// feature endpoint, so the router only writes when the colour changes and
/// spaces writes out like the class-0x10 Chroma router.
/// </summary>
public sealed class StudioCoolingPadOutputRouter : IAsyncDisposable
{
    private const int MinWriteIntervalMilliseconds = 200;

    private readonly Func<IReadOnlyList<RazerCoolingPadStudioTarget>> _targets;
    private readonly Func<RazerCoolingPadStudioTarget, CancellationToken, Task<RazerCoolingPadStudioBaseline>>
        _captureBaseline;
    private readonly Func<RazerCoolingPadStudioTarget, RazerCoolingPadStudioBaseline, CancellationToken, Task>
        _restoreBaseline;
    private readonly Func<RazerCoolingPadStudioTarget, RazerCoolingPadStudioBaseline, RazerRgb, CancellationToken, Task>
        _writeColor;
    private readonly Func<int, int, StudioEffectInput>? _inputProvider;
    // Rediscovery can still be queued during disposal; let the managed semaphore outlive it.
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly ConcurrentDictionary<string, Output> _outputs =
        new(StringComparer.OrdinalIgnoreCase);
    private readonly object _updateGate = new();
    private Func<RazerCoolingPadStudioTarget, IReadOnlyList<StudioLayerRender>?>? _layersForTarget;
    private StudioWorldRenderer? _world;
    private long _layersVersion;
    private HashSet<string>? _targetIds;
    private int _invalidateOutputState;
    private int _stopped = 1;
    private int _disposed;

    public StudioCoolingPadOutputRouter(
        Func<IReadOnlyList<RazerCoolingPadStudioTarget>> targets,
        Func<RazerCoolingPadStudioTarget, CancellationToken, Task<RazerCoolingPadStudioBaseline>> captureBaseline,
        Func<RazerCoolingPadStudioTarget, RazerCoolingPadStudioBaseline, CancellationToken, Task> restoreBaseline,
        Func<RazerCoolingPadStudioTarget, RazerCoolingPadStudioBaseline, RazerRgb, CancellationToken, Task> writeColor,
        Func<int, int, StudioEffectInput>? inputProvider = null)
    {
        _targets = targets ?? throw new ArgumentNullException(nameof(targets));
        _captureBaseline = captureBaseline ?? throw new ArgumentNullException(nameof(captureBaseline));
        _restoreBaseline = restoreBaseline ?? throw new ArgumentNullException(nameof(restoreBaseline));
        _writeColor = writeColor ?? throw new ArgumentNullException(nameof(writeColor));
        _inputProvider = inputProvider;
    }

    /// <summary>Raised off the UI thread when the pad rejects a colour.</summary>
    public event Action<string, Exception>? WriteFailed;

    /// <summary>Raised off the UI thread when the pad cannot be returned to its own effect.</summary>
    public event Action<string, Exception>? RestoreFailed;

    internal Action? OwnershipChanged { get; init; }
    internal bool IsDisposed => Volatile.Read(ref _disposed) != 0;
    internal bool Owns(RazerCoolingPadService service) =>
        _outputs.Any(pair => pair.Value.Touched && pair.Value.Target.Matches(service));

    internal bool NeedsRestore(string id) => Volatile.Read(ref _stopped) != 0 || !IsSelected(id);

    public IReadOnlyCollection<string> OwnedInstanceIds => _outputs.Values
        .Where(output => output.Touched).Select(output => output.Target.InstanceId)
        .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();

    /// <summary>Attaches the shared world canvas; without it the per-device renderer is used.</summary>
    public void AttachWorld(StudioWorldRenderer world) =>
        _world = world ?? throw new ArgumentNullException(nameof(world));

    /// <summary>The selected cooling pad targets available to the next apply.</summary>
    public IReadOnlyList<RazerCoolingPadStudioTarget> GetTargets() =>
        _targets().Where(target => IsSelected(target.InstanceId)).ToArray();

    /// <summary>
    /// Drops the last applied colour so sleep or a reconnect rewrites the current
    /// frame. Must not wait on the apply gate: resume runs on the UI thread.
    /// </summary>
    public void InvalidateOutputState() => Volatile.Write(ref _invalidateOutputState, 1);

    /// <summary>Null means All; empty selects nothing. IDs are cooling pad studio instance IDs.</summary>
    public async Task SetTargetsAsync(
        IReadOnlyCollection<string>? targetIds, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        var selected = targetIds?.ToHashSet(StringComparer.OrdinalIgnoreCase);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            Volatile.Write(ref _targetIds, selected);
            await RestorePendingAsync(_targets(), cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private bool IsSelected(string id) => Volatile.Read(ref _targetIds)?.Contains(id) ?? true;

    private bool IsCurrent(RazerCoolingPadStudioTarget target) => !target.Service.LightingRetired &&
        _targets().Any(live => ReferenceEquals(live.Service, target.Service) &&
            StringComparer.OrdinalIgnoreCase.Equals(live.InstanceId, target.InstanceId));

    /// <summary>Retry hand-back on rediscovery, including a Stop while the pad was offline.</summary>
    public async Task<bool> RefreshAsync(CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (IsDisposed) return false;
            var targets = _targets();
            await RestorePendingAsync(targets, cancellationToken).ConfigureAwait(false);
            return targets.Any(target => IsSelected(target.InstanceId));
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Replaces the per-device layer builder and re-arms a stopped router.</summary>
    public void Update(Func<RazerCoolingPadStudioTarget, IReadOnlyList<StudioLayerRender>?> layersForTarget)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        ArgumentNullException.ThrowIfNull(layersForTarget);
        lock (_updateGate)
        {
            _layersForTarget = layersForTarget;
            _layersVersion++;
        }
        Volatile.Write(ref _stopped, 0);
    }

    /// <summary>Renders and writes the current representative colour to the pad.</summary>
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
                    output.Color = null;
                    output.Attempted = false;
                    output.LastAttemptTimestamp = 0;
                }
            }

            var targets = GetTargets();
            if (targets.Count == 0) return false;

            Func<RazerCoolingPadStudioTarget, IReadOnlyList<StudioLayerRender>?>? layersForTarget;
            long layersVersion;
            lock (_updateGate)
            {
                layersForTarget = _layersForTarget;
                layersVersion = _layersVersion;
            }

            var now = Environment.TickCount64;
            var worldGeneration = _world?.Generation ?? 0;
            foreach (var target in targets)
            {
                _outputs.TryGetValue(target.OutputKey, out var output);
                if (output is not null && output.Source is not StudioWorldDeviceFrameSource &&
                    _world?.Canvas?.HasDevice(target.InstanceId) != true)
                    output.WorldGeneration = worldGeneration;
                if (output is null || !ReferenceEquals(output.Target.Service, target.Service) ||
                    output.WorldGeneration != worldGeneration)
                {
                    var previous = output;
                    var source = _world?.CreateSource(target.InstanceId, 1, 1, 1, 1, null)
                        ?? new StudioDeviceFrameSource(1, 1, _inputProvider);
                    output = new Output(source, target)
                    {
                        WorldGeneration = worldGeneration,
                    };
                    if (previous is { Touched: true } && previous.Target.Matches(target.Service))
                    {
                        output.Baseline = previous.Baseline;
                        output.Touched = true;
                    }
                    _outputs[target.OutputKey] = output;
                }

                if (output.LayersVersion != layersVersion)
                {
                    // Other routes can start the pump before this pad has a snapshot.
                    if (layersForTarget?.Invoke(target) is not { } layers) continue;
                    output.Source.Update(layers);
                    output.LayersVersion = layersVersion;
                }

                if (!output.ClockStarted)
                {
                    if (output.Source is not StudioWorldDeviceFrameSource && elapsed > TimeSpan.Zero)
                        await output.Source.RenderAsync(TimeSpan.Zero, cancellationToken).ConfigureAwait(false);
                    output.ClockStarted = true;
                }
                var colors = await output.Source.RenderAsync(elapsed, cancellationToken).ConfigureAwait(false);
                var color = colors.Count > 0 ? colors[0] : default;
                if (output.Color == color) continue;
                if (output.Attempted && now - output.LastAttemptTimestamp < MinWriteIntervalMilliseconds) continue;

                output.Attempted = true;
                output.LastAttemptTimestamp = now;
                try
                {
                    if (!IsCurrent(target)) continue;
                    output.Baseline ??= await _captureBaseline(target, cancellationToken).ConfigureAwait(false);
                    if (!IsCurrent(target) || Volatile.Read(ref _stopped) != 0) continue;
                    if (!output.Touched)
                    {
                        output.Touched = true;
                        OwnershipChanged?.Invoke();
                    }
                    await _writeColor(target, output.Baseline, color, cancellationToken).ConfigureAwait(false);
                    output.Color = color;
                }
                catch (OperationCanceledException) when (target.Service.LightingRetired && !cancellationToken.IsCancellationRequested)
                {
                    // A replacement connection will re-arm the frame using the original baseline.
                }
                catch (Exception exception) when (IsWriteFailure(exception))
                {
                    // A partial write must be repeated, and one pad failing must not
                    // stop other Studio output routes.
                    output.Color = null;
                    WriteFailed?.Invoke(target.DisplayName, exception);
                }
            }
            return true;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Stops driving the strip and restores the effect captured before Studio.</summary>
    public async Task StopAsync(CancellationToken cancellationToken = default)
    {
        Volatile.Write(ref _stopped, 1);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await RestorePendingAsync(_targets(), cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task RestorePendingAsync(
        IReadOnlyList<RazerCoolingPadStudioTarget> targets, CancellationToken cancellationToken)
    {
        foreach (var (key, output) in _outputs.ToArray())
        {
            if (!NeedsRestore(output.Target.InstanceId)) continue;
            var target = targets.FirstOrDefault(live => output.Target.Matches(live.Service));
            if (!output.Touched || (target is null && output.Target.PhysicalKey is null))
            {
                _outputs.TryRemove(key, out _);
                continue;
            }
            if (target is null || !IsCurrent(target)) continue;

            output.Color = null;
            output.Attempted = false;
            try
            {
                await _restoreBaseline(target, output.Baseline!, cancellationToken).ConfigureAwait(false);
                _outputs.TryRemove(key, out _);
                OwnershipChanged?.Invoke();
            }
            catch (OperationCanceledException) when (target.Service.LightingRetired && !cancellationToken.IsCancellationRequested)
            {
                // Leave the pending restoration attached to this physical pad.
            }
            catch (Exception exception) when (IsWriteFailure(exception))
            {
                RestoreFailed?.Invoke(target.DisplayName, exception);
            }
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        try
        {
            await StopAsync().ConfigureAwait(false);
        }
        catch (Exception exception) when (IsWriteFailure(exception))
        {
        }
        finally
        {
            _outputs.Clear();
            OwnershipChanged?.Invoke();
        }
    }

    private static bool IsWriteFailure(Exception exception) =>
        exception switch
        {
            ObjectDisposedException or OperationCanceledException => false,
            IOException or UnauthorizedAccessException or TimeoutException or
                InvalidOperationException or InvalidDataException or NotSupportedException or
                System.ComponentModel.Win32Exception or
                System.Runtime.InteropServices.COMException => true,
            _ => false,
        };

    private sealed class Output
    {
        internal Output(StudioDeviceFrameSource source, RazerCoolingPadStudioTarget target)
        {
            Source = source;
            Target = target;
        }

        internal StudioDeviceFrameSource Source { get; }
        internal RazerCoolingPadStudioTarget Target { get; }
        internal RazerRgb? Color { get; set; }
        internal long LastAttemptTimestamp { get; set; }
        internal bool Attempted { get; set; }
        internal long LayersVersion { get; set; } = -1;
        internal long WorldGeneration { get; set; } = -1;
        internal RazerCoolingPadStudioBaseline? Baseline { get; set; }
        internal volatile bool Touched;
        internal bool ClockStarted { get; set; }
    }
}
