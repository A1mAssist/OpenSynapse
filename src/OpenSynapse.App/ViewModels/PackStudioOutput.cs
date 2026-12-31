using OpenSynapse.Core.Lighting;
using OpenSynapse.Windows.DevicePacks;
using OpenSynapse.Windows.Lighting;

namespace OpenSynapse.App.ViewModels;

// The UI thread owns the leases; workers only publish frames and report failures.
internal sealed class PackStudioOutputRouter(
    IReadOnlyList<StudioDeviceOption> devices, StudioWorldRenderer world, StudioInputSampler? sampler,
    Func<StudioDeviceOption, StudioLayerRender[]> layers,
    Func<PackStudioOutput, TimeSpan, CancellationToken, Task> run,
    Action<StudioDeviceOption, PackStudioOutput, Exception> failed)
{
    private readonly Dictionary<PackLightPort, PackStudioOutput> _leases = [];
    internal int Count => _leases.Count;

    internal bool Remove(PackLightPort port, PackStudioOutput lease) =>
        _leases.GetValueOrDefault(port) == lease && _leases.Remove(port);

    internal void Release(StudioOutputScope? keep = null)
    {
        foreach (var (port, output) in _leases.ToArray())
        {
            if (keep?.Includes(port.Id) == true && !output.Stopped &&
                devices.Any(d => d.PackPort == port && d.IsOutputAvailable)) continue;
            _leases.Remove(port);
            output.Stop();
        }
    }

    internal void Refresh(StudioOutputScope scope, List<string>? applied)
    {
        Release(scope);
        foreach (var device in devices)
        {
            if (device.PackPort is not { } port || !device.IsOutputAvailable || !scope.Includes(port.Id)) continue;
            var retained = _leases.TryGetValue(port, out var output);
            if (!retained && applied is null) continue;
            output ??= new PackStudioOutput(port, (lease, error) => failed(device, lease, error));
            output.Update(world, layers(device), sampler);
            if (!retained)
            {
                var interval = TimeSpan.FromSeconds(1d / port.Definition.Fps);
                if (!output.Start(ct => run(output, interval, ct))) continue;
                _leases.Add(port, output);
            }
            applied?.Add(device.Name);
        }
    }
}

// One lease per selected session. The shared Studio clock advances even when this port skips ticks.
internal sealed class PackStudioOutput(PackLightPort port, Action<PackStudioOutput, Exception> failed)
{
    private readonly CancellationTokenSource _stop = new();
    private readonly Lock _gate = new();
    private StudioDeviceFrameSource? _source;
    private long _generation = -1;
    private long _revision;
    private int _stopped;
    internal bool Stopped => Volatile.Read(ref _stopped) != 0;

    internal void Update(StudioWorldRenderer world, StudioLayerRender[] layers, StudioInputSampler? sampler)
    {
        var layout = port.Definition.Layout;
        lock (_gate)
        {
            if (_source is null || _generation != world.Generation)
            {
                _generation = world.Generation;
                _source = world.CreateSource(port.Id, layout.MatrixRows, layout.MatrixColumns,
                    1, layout.Leds.Count, layout) ?? new StudioDeviceFrameSource(layout.MatrixRows,
                    layout.MatrixColumns, 1, layout.Leds.Count, layout, (r, c) => sampler?.Sample(r, c) ?? default);
            }
            _source.Update(layers);
            _revision++;
        }
    }

    internal bool Start(Func<CancellationToken, Task> run)
    {
        if (!port.Acquire(this))
        {
            _stop.Dispose();
            return false;
        }
        var token = _stop.Token;
        _ = Task.Run(async () =>
        {
            try { await run(token).ConfigureAwait(false); }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            catch (Exception error) { Stop(); failed(this, error); }
            finally
            {
                Stop();
                lock (_stop) _stop.Dispose();
            }
        });
        return true;
    }

    internal async Task<bool> PresentAsync(TimeSpan elapsed, CancellationToken token)
    {
        if (!port.Due(this, elapsed))
        {
            if (!port.Owned) Stop();
            return false;
        }
        StudioDeviceFrameSource source;
        long revision;
        lock (_gate) (source, revision) = (_source!, _revision);
        try
        {
            var started = System.Diagnostics.Stopwatch.GetTimestamp();
#if OPENSYNAPSE_PRIVATE_QA
            if (port.BeforeFrame is { } delay)
                await delay().WaitAsync(TimeSpan.FromMilliseconds(500), token).ConfigureAwait(false);
#endif
            var pending = source.RenderAsync(elapsed, token);
            var colors = pending.IsCompletedSuccessfully ? pending.Result :
                await pending.AsTask().WaitAsync(TimeSpan.FromMilliseconds(500), token).ConfigureAwait(false);
            if (System.Diagnostics.Stopwatch.GetElapsedTime(started) >= TimeSpan.FromSeconds(1d / port.Definition.Fps)) return false;
            lock (_gate)
                return revision == _revision && !Stopped && port.Present(this, elapsed, colors, static c => new(c.Red, c.Green, c.Blue));
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { return false; }
        catch (Exception exception)
        {
            Stop();
            failed(this, exception);
            return false;
        }
    }

    internal void Stop()
    {
        lock (_stop)
        {
            if (Interlocked.Exchange(ref _stopped, 1) != 0) return;
            port.Release(this);
            _stop.Cancel();
        }
    }
}
