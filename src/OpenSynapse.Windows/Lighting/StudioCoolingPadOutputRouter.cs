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
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly ConcurrentDictionary<string, Output> _outputs =
        new(StringComparer.OrdinalIgnoreCase);
    private readonly object _updateGate = new();
    private Func<RazerCoolingPadStudioTarget, IReadOnlyList<StudioLayerRender>>? _layersForTarget;
    private StudioWorldRenderer? _world;
    private long _layersVersion;
    private HashSet<string>? _targetIds;
    private int _invalidateOutputState;
    private int _stopped;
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

    public IReadOnlyCollection<string> OwnedInstanceIds =>
        _outputs.Where(pair => pair.Value.Touched).Select(pair => pair.Key).ToArray();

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
            var targets = _targets();
            foreach (var key in _outputs.Keys.Where(key => !IsSelected(key)).ToArray())
            {
                await RestoreOutputAsync(key, FindTarget(targets, key), cancellationToken).ConfigureAwait(false);
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    private bool IsSelected(string id) => Volatile.Read(ref _targetIds)?.Contains(id) ?? true;

    private static RazerCoolingPadStudioTarget? FindTarget(
        IEnumerable<RazerCoolingPadStudioTarget> targets, string instanceId) =>
        targets.FirstOrDefault(target =>
            string.Equals(target.InstanceId, instanceId, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Reconciles the router with the live pad, restoring outputs that left the
    /// selection. A new service object means the endpoint was rediscovered, so
    /// its stale baseline is discarded and the next frame captures a fresh one.
    /// </summary>
    public async Task<bool> RefreshAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        cancellationToken.ThrowIfCancellationRequested();
        var targets = _targets();
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            foreach (var (key, output) in _outputs.ToArray())
            {
                var target = FindTarget(targets, key);
                if (target is null)
                {
                    if (!IsSelected(key))
                        await RestoreOutputAsync(key, null, cancellationToken).ConfigureAwait(false);
                    continue;
                }
                if (!ReferenceEquals(output.Service, target.Service))
                {
                    _outputs.TryRemove(key, out _);
                    continue;
                }
                if (!IsSelected(key))
                    await RestoreOutputAsync(key, target, cancellationToken).ConfigureAwait(false);
            }
            return targets.Any(target => IsSelected(target.InstanceId));
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Replaces the per-device layer builder and re-arms a stopped router.</summary>
    public void Update(Func<RazerCoolingPadStudioTarget, IReadOnlyList<StudioLayerRender>> layersForTarget)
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

            Func<RazerCoolingPadStudioTarget, IReadOnlyList<StudioLayerRender>>? layersForTarget;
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
                _outputs.TryGetValue(target.InstanceId, out var output);
                if (output is not null && !ReferenceEquals(output.Service, target.Service))
                {
                    _outputs.TryRemove(target.InstanceId, out _);
                    output = null;
                }
                if (output is not null && output.Source is not StudioWorldDeviceFrameSource &&
                    _world?.Canvas?.HasDevice(target.InstanceId) != true)
                    output.WorldGeneration = worldGeneration;
                if (output is null || output.WorldGeneration != worldGeneration)
                {
                    var previous = output;
                    var source = _world?.CreateSource(target.InstanceId, 1, 1, 1, 1, null)
                        ?? new StudioDeviceFrameSource(1, 1, _inputProvider);
                    output = new Output(source, target.Service)
                    {
                        WorldGeneration = worldGeneration,
                    };
                    if (previous is not null && ReferenceEquals(previous.Service, target.Service))
                    {
                        output.Baseline = previous.Baseline;
                        output.BaselineCaptured = previous.BaselineCaptured;
                        output.Touched = previous.Touched;
                    }
                    _outputs[target.InstanceId] = output;
                }

                if (output.LayersVersion != layersVersion)
                {
                    output.Source.Update(layersForTarget?.Invoke(target) ?? []);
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
                if (!output.BaselineCaptured)
                {
                    try
                    {
                        output.Baseline = await _captureBaseline(target, cancellationToken).ConfigureAwait(false);
                        output.BaselineCaptured = true;
                    }
                    catch (Exception exception) when (IsWriteFailure(exception))
                    {
                        WriteFailed?.Invoke(target.DisplayName, exception);
                        continue;
                    }
                }

                try
                {
                    output.Touched = true;
                    await _writeColor(target, output.Baseline!, color, cancellationToken).ConfigureAwait(false);
                    output.Color = color;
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
            var targets = _targets();
            foreach (var key in _outputs.Keys.ToArray())
            {
                await RestoreOutputAsync(key, FindTarget(targets, key), cancellationToken).ConfigureAwait(false);
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task RestoreOutputAsync(
        string instanceId, RazerCoolingPadStudioTarget? target, CancellationToken cancellationToken)
    {
        if (!_outputs.TryGetValue(instanceId, out var output)) return;
        output.Color = null;
        output.Attempted = false;
        output.LastAttemptTimestamp = 0;
        if (!output.Touched)
        {
            _outputs.TryRemove(instanceId, out _);
            return;
        }
        // The pad is offline for now. Keep the baseline so a reconnect or a later
        // Stop can hand the strip back without overwriting it with black.
        if (target is null) return;
        if (!ReferenceEquals(output.Service, target.Service))
        {
            _outputs.TryRemove(instanceId, out _);
            return;
        }

        try
        {
            if (!output.BaselineCaptured || output.Baseline is not { } baseline)
                throw new InvalidOperationException(
                    "The cooling pad lighting state before Studio could not be captured.");
            await _restoreBaseline(target, baseline, cancellationToken).ConfigureAwait(false);
            _outputs.TryRemove(instanceId, out _);
        }
        catch (Exception exception) when (IsWriteFailure(exception))
        {
            RestoreFailed?.Invoke(target.DisplayName, exception);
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
            _gate.Dispose();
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
        internal Output(StudioDeviceFrameSource source, RazerCoolingPadService service)
        {
            Source = source;
            Service = service;
        }

        internal StudioDeviceFrameSource Source { get; }
        internal RazerCoolingPadService Service { get; }
        internal RazerRgb? Color { get; set; }
        internal long LastAttemptTimestamp { get; set; }
        internal bool Attempted { get; set; }
        internal long LayersVersion { get; set; } = -1;
        internal long WorldGeneration { get; set; } = -1;
        internal RazerCoolingPadStudioBaseline? Baseline { get; set; }
        internal bool BaselineCaptured { get; set; }
        internal bool Touched { get; set; }
        internal bool ClockStarted { get; set; }
    }
}
