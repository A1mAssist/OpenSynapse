using OpenSynapse.Core.Devices;
using OpenSynapse.Core.Sensors;

namespace OpenSynapse.Windows.Devices;

public sealed class BladeFanCurveRuntime : IAsyncDisposable
{
    private static readonly TimeSpan DefaultInterval = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan DefaultFixedKeepAliveInterval = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan DefaultSampleTimeout = TimeSpan.FromSeconds(10);
    private const int MaximumConsecutiveMissingSamples = 3;
    private readonly Func<IReadOnlyList<DeviceDescriptor>, CancellationToken, ValueTask<BladeFanControlSnapshot>> _read;
    private readonly Func<IReadOnlyList<DeviceDescriptor>, BladeFanMode, int, int, CancellationToken, ValueTask<BladeFanControlSnapshot>> _set;
    private readonly Func<IReadOnlyList<DeviceDescriptor>, BladeFanMode, int, int, CancellationToken, ValueTask<BladeFanControlSnapshot>> _setPrimed;
    private readonly Func<IReadOnlyList<DeviceDescriptor>, BladeFanMode, int?, int?, CancellationToken, ValueTask> _setFixed;
    private readonly Func<bool, bool, CancellationToken, ValueTask<(double? CpuTemperatureCelsius, double? GpuTemperatureCelsius)>> _sample;
    private readonly TimeSpan _interval;
    private readonly TimeSpan _fixedKeepAliveInterval;
    private readonly TimeSpan _sampleTimeout;
    private Task<(double? CpuTemperatureCelsius, double? GpuTemperatureCelsius)>? _temperatureSample;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly object _disposeSync = new();
    private CancellationTokenSource? _stop;
    private Task? _worker;
    private Task? _disposeTask;
    private bool _restoreAutomaticOnStop;
    private IReadOnlyList<DeviceDescriptor> _devices = [];
    private BladeFanTargets? _lastTargets;
    private BladeFanMode? _fixedMode;
    private int _fixedCpuTarget;
    private int _fixedGpuTarget;
    private int _disposed;

    public BladeFanCurveRuntime(
        IRazerDeviceTelemetryReader reader,
        IPerformanceMonitor monitor)
        : this(
            RequireReader(reader).ReadBladeFanControlStateAsync,
            (devices, mode, cpu, gpu, cancellationToken) =>
                RequireReader(reader).SetBladeFanTargetsAsync(devices, mode, cpu, gpu, cancellationToken),
            async (devices, mode, cpu, gpu, cancellationToken) =>
                await RequireReader(reader).SetBladeFanAsync(
                    devices, mode, cpu, gpu, cancellationToken),
            RequireMonitor(monitor).SampleTemperaturesAsync,
            DefaultInterval,
            setPrimed: (devices, mode, cpu, gpu, cancellationToken) =>
                RequireReader(reader).SetBladeFanCurveTargetsAsync(
                    devices, mode, cpu, gpu, cancellationToken))
    {
    }

    internal BladeFanCurveRuntime(
        Func<IReadOnlyList<DeviceDescriptor>, CancellationToken, ValueTask<BladeFanControlSnapshot>> read,
        Func<IReadOnlyList<DeviceDescriptor>, BladeFanMode, int, int, CancellationToken, ValueTask<BladeFanControlSnapshot>> set,
        Func<IReadOnlyList<DeviceDescriptor>, BladeFanMode, int?, int?, CancellationToken, ValueTask> setFixed,
        Func<bool, bool, CancellationToken, ValueTask<(double? CpuTemperatureCelsius, double? GpuTemperatureCelsius)>> sample,
        TimeSpan interval,
        TimeSpan? fixedKeepAliveInterval = null,
        Func<IReadOnlyList<DeviceDescriptor>, BladeFanMode, int, int, CancellationToken, ValueTask<BladeFanControlSnapshot>>? setPrimed = null,
        TimeSpan? sampleTimeout = null)
    {
        _read = read ?? throw new ArgumentNullException(nameof(read));
        _set = set ?? throw new ArgumentNullException(nameof(set));
        _setPrimed = setPrimed ?? set;
        _setFixed = setFixed ?? throw new ArgumentNullException(nameof(setFixed));
        _sample = sample ?? throw new ArgumentNullException(nameof(sample));
        if (interval <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(interval));
        }
        if (fixedKeepAliveInterval <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(fixedKeepAliveInterval));
        }
        if (sampleTimeout <= TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(sampleTimeout));
        _interval = interval;
        _fixedKeepAliveInterval = fixedKeepAliveInterval ?? DefaultFixedKeepAliveInterval;
        _sampleTimeout = sampleTimeout ?? DefaultSampleTimeout;
    }

    public Task Completion => _worker ?? Task.CompletedTask;

    public bool IsRunning => Volatile.Read(ref _worker) is not null;

    public async Task StartFixedAsync(
        IReadOnlyList<DeviceDescriptor> devices,
        BladeFanMode mode,
        int? targetRpm,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(devices);
        if (!Enum.IsDefined(mode))
        {
            throw new ArgumentOutOfRangeException(nameof(mode));
        }
        if (mode == BladeFanMode.Manual)
        {
            if (targetRpm is null)
            {
                throw new ArgumentNullException(nameof(targetRpm));
            }
            // The per-model ceiling is enforced where the write happens, because only
            // the reader knows which Blade answered.
            var blade = devices.FirstOrDefault(device => DeviceProtocolFamilies.IsBlade(device.ProtocolFamily));
            BladeFanLimits.ValidateTargetRpm(targetRpm.Value,
                BladeModelCapabilities.MaximumWritableFanTargetRpmFor(blade?.ProductId ?? 0));
        }
        else if (targetRpm is not null)
        {
            throw new ArgumentException("Automatic fan mode cannot specify a fixed speed.", nameof(targetRpm));
        }
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
            EnsureStopped();
            _restoreAutomaticOnStop = false;

            var deviceSnapshot = devices.ToArray();
            var original = await _read(deviceSnapshot, cancellationToken).ConfigureAwait(false);
            var cpuTarget = targetRpm ?? original.CpuTargetRpm;
            var gpuTarget = targetRpm ?? original.GpuTargetRpm;
            try
            {
                // Fixed writes use the fixed-fan gate; SetBladeFanTargetsAsync is
                // curve-only and rejects models such as the 0245.
                await _setFixed(
                    deviceSnapshot,
                    mode,
                    mode == BladeFanMode.Manual ? cpuTarget : null,
                    mode == BladeFanMode.Manual ? gpuTarget : null,
                    cancellationToken).ConfigureAwait(false);
            }
            catch (Exception exception)
            {
                try
                {
                    await RestoreFixedAsync(deviceSnapshot, original).ConfigureAwait(false);
                }
                catch (Exception restoreException)
                {
                    throw new AggregateException(
                        "Fixed fan write failed and the previous state could not be restored.",
                        exception,
                        restoreException);
                }

                throw;
            }

            _stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            _devices = deviceSnapshot;
            _lastTargets = null;
            _fixedMode = mode;
            _fixedCpuTarget = cpuTarget;
            _fixedGpuTarget = gpuTarget;
            _worker = HoldFixedAsync(
                deviceSnapshot, original, mode, cpuTarget, gpuTarget, _stop.Token);
        }
        finally
        {
            _gate.Release();
        }
    }

    public Task StartAsync(
        IReadOnlyList<DeviceDescriptor> devices,
        BladeFanCurve curve,
        CancellationToken cancellationToken = default) =>
        StartCoreAsync(devices, curve, null, cancellationToken);

    internal Task StartAndWaitForFirstWriteAsync(
        IReadOnlyList<DeviceDescriptor> devices,
        BladeFanCurve curve,
        CancellationToken cancellationToken = default) =>
        StartCoreAsync(devices, curve, new(TaskCreationOptions.RunContinuationsAsynchronously), cancellationToken);

    private async Task StartCoreAsync(
        IReadOnlyList<DeviceDescriptor> devices,
        BladeFanCurve curve,
        TaskCompletionSource? ready,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(devices);
        ArgumentNullException.ThrowIfNull(curve);
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);

        Task worker;
        CancellationToken workerToken;
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
            EnsureStopped();
            _restoreAutomaticOnStop = false;

            var deviceSnapshot = devices.ToArray();
            var original = await _read(deviceSnapshot, cancellationToken).ConfigureAwait(false);
            _devices = deviceSnapshot;
            _lastTargets = null;
            _stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            workerToken = _stop.Token;
            _worker = worker = RunAsync(deviceSnapshot, curve, original, ready, workerToken);
        }
        finally
        {
            _gate.Release();
        }

        if (ready is null) return;

        // The worker needs the gate for both its first verified write and recovery.
        // If it stops first, propagate the actual failure after recovery completes.
        await Task.WhenAny(ready.Task, worker).ConfigureAwait(false);
        if (!worker.IsCompleted && !workerToken.IsCancellationRequested) return;

        await FinishWorkerAsync(worker).ConfigureAwait(false);
        workerToken.ThrowIfCancellationRequested();
        throw new InvalidOperationException("The fan curve stopped during startup.");
    }

    /// <summary>
    /// Re-send the current curve target after another owner (the performance-mode
    /// write) changed the EC state. This does not restart the curve or restore the
    /// original state.
    /// </summary>
    internal async Task ReapplyAsync(CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_worker is not { IsCompleted: false } || _devices.Count == 0)
            {
                return;
            }

            var current = await _read(_devices, cancellationToken).ConfigureAwait(false);
            var blade = _devices.FirstOrDefault(device =>
                DeviceProtocolFamilies.IsBlade(device.ProtocolFamily));
            if (blade is not null &&
                BladeModelCapabilities.RequiresAutomaticFanControl(
                    blade.ProductId, current.PerformanceMode))
            {
                // HyperBoost owns the fans; never reassert a manual target over its preset.
                return;
            }

            if (_lastTargets is { } targets)
            {
                await _setPrimed(
                    _devices,
                    BladeFanMode.Manual,
                    targets.CpuRpm,
                    targets.GpuRpm,
                    cancellationToken).ConfigureAwait(false);
            }
            else if (_fixedMode is { } mode)
            {
                await _setFixed(
                    _devices,
                    mode,
                    mode == BladeFanMode.Manual ? _fixedCpuTarget : null,
                    mode == BladeFanMode.Manual ? _fixedGpuTarget : null,
                    cancellationToken).ConfigureAwait(false);
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task StopAsync(bool restoreAutomatic = false)
    {
        Task? worker;
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            worker = _worker;
            if (worker is not null && restoreAutomatic)
            {
                _restoreAutomaticOnStop = true;
            }
            _stop?.Cancel();
        }
        finally
        {
            _gate.Release();
        }

        if (worker is not null) await FinishWorkerAsync(worker).ConfigureAwait(false);
    }

    private async Task FinishWorkerAsync(Task worker)
    {
        try
        {
            await worker.ConfigureAwait(false);
        }
        finally
        {
            await _gate.WaitAsync().ConfigureAwait(false);
            try
            {
                if (ReferenceEquals(_worker, worker))
                {
                    _worker = null;
                    _stop?.Dispose();
                    _stop = null;
                    _devices = [];
                    _lastTargets = null;
                    _fixedMode = null;
                    _restoreAutomaticOnStop = false;
                }
            }
            finally
            {
                _gate.Release();
            }
        }
    }

    public ValueTask DisposeAsync()
    {
        lock (_disposeSync)
        {
            _disposeTask ??= DisposeCoreAsync();
            return new ValueTask(_disposeTask);
        }
    }

    private async Task DisposeCoreAsync()
    {
        Interlocked.Exchange(ref _disposed, 1);
        await StopAsync().ConfigureAwait(false);
    }

    private async Task RunAsync(
        IReadOnlyList<DeviceDescriptor> devices,
        BladeFanCurve curve,
        BladeFanControlSnapshot original,
        TaskCompletionSource? ready,
        CancellationToken cancellationToken)
    {
        Exception? failure = null;
        var takeoverAttempted = false;
        var missingSamples = 0;
        var lastWriteAt = DateTimeOffset.MinValue;
        var firstWrite = true;
        try
        {
            using var timer = new PeriodicTimer(_interval);
            do
            {
                var sample = await SampleTemperaturesAsync(
                    curve.TemperatureMode != BladeFanCurveTemperatureMode.Gpu,
                    curve.TemperatureMode != BladeFanCurveTemperatureMode.Cpu,
                    cancellationToken).ConfigureAwait(false);
                BladeFanTargets targets;
                try
                {
                    targets = curve.Evaluate(
                        sample.CpuTemperatureCelsius,
                        sample.GpuTemperatureCelsius);
                    missingSamples = 0;
                }
                catch (InvalidOperationException exception)
                {
                    missingSamples++;
                    if (missingSamples >= MaximumConsecutiveMissingSamples)
                    {
                        throw new InvalidOperationException(
                            $"Temperature required by the fan curve could not be read for {missingSamples} consecutive samples; the fans were returned to automatic control.",
                            exception);
                    }
                    continue;
                }

                var now = DateTimeOffset.UtcNow;
                // The EC may reset a manual target after a mode transition. Reassert
                // the same curve target on a slow heartbeat as well as on a change.
                if (targets != _lastTargets || now - lastWriteAt >= _fixedKeepAliveInterval)
                {
                    takeoverAttempted = true;
                    // Keep the target before awaiting the device write so a partial HID write
                    // still enters the restore path when the transport throws.
                    await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
                    try
                    {
                        _lastTargets = targets;
                        lastWriteAt = now;
                        var write = firstWrite ? _setPrimed : _set;
                        await write(
                            devices,
                            BladeFanMode.Manual,
                            targets.CpuRpm,
                            targets.GpuRpm,
                            cancellationToken).ConfigureAwait(false);
                        if (firstWrite)
                        {
                            firstWrite = false;
                            ready?.TrySetResult();
                        }
                    }
                    finally
                    {
                        _gate.Release();
                    }
                }
            }
            while (await timer.WaitForNextTickAsync(cancellationToken).ConfigureAwait(false));
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (Exception exception)
        {
            failure = exception;
        }

        // A failure before the first write still has to release a stored manual target:
        // the user asked for the curve, not for the fixed speed that was there before.
        if (takeoverAttempted || failure is not null)
        {
            try
            {
                await _gate.WaitAsync().ConfigureAwait(false);
                try
                {
                    // A failed curve must hand the fans back to firmware control. Restoring
                    // the previous manual target would leave them pinned at the last fixed
                    // speed with no curve actually running.
                    if (failure is not null || original.Mode == BladeFanMode.Automatic ||
                        _restoreAutomaticOnStop || ShouldRestoreAutomatic(devices, original))
                    {
                        await _setFixed(devices, BladeFanMode.Automatic, null, null, CancellationToken.None).ConfigureAwait(false);
                    }
                    else
                    {
                        try
                        {
                            await _set(devices, original.Mode, original.CpuTargetRpm, original.GpuTargetRpm,
                                CancellationToken.None).ConfigureAwait(false);
                        }
                        catch (Exception)
                        {
                            // HyperBoost (or another EC preset) may reject the old manual
                            // state during a mode transition. Hand the fans back to firmware.
                            await _setFixed(devices, BladeFanMode.Automatic, null, null, CancellationToken.None).ConfigureAwait(false);
                        }
                    }
                }
                finally
                {
                    _gate.Release();
                }
            }
            catch (Exception restoreException)
            {
                failure = failure is null
                    ? new InvalidOperationException("The previous state could not be restored after stopping the fan curve.", restoreException)
                    : new AggregateException("Fan curve execution failed and the previous state could not be restored.", failure, restoreException);
            }
        }

        if (failure is not null)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
        }
    }

    private async Task<(double? CpuTemperatureCelsius, double? GpuTemperatureCelsius)> SampleTemperaturesAsync(
        bool includeCpu, bool includeGpu, CancellationToken cancellationToken)
    {
        if (_temperatureSample is { IsCompleted: false })
            throw new InvalidOperationException(
                "The previous temperature query is still unresponsive; the fans remain under automatic control.");

        var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        // Sensor drivers may block synchronously before returning a ValueTask. Keep that
        // work off the control loop so a stalled query cannot pin the last manual target.
        var sampling = Task.Run(async () =>
            await _sample(includeCpu, includeGpu, stop.Token).ConfigureAwait(false), CancellationToken.None);
        _temperatureSample = sampling;
        try
        {
            return await sampling.WaitAsync(_sampleTimeout, cancellationToken).ConfigureAwait(false);
        }
        catch (TimeoutException exception)
        {
            throw new TimeoutException(
                "The fan curve temperature query timed out; the fans were returned to automatic control.", exception);
        }
        finally
        {
            stop.Cancel();
            // A native sensor may ignore cancellation. Never start more queries behind it;
            // observe its eventual completion and keep its cancellation source alive.
            _ = FinishTemperatureSampleAsync(sampling, stop);
        }
    }

    private static async Task FinishTemperatureSampleAsync(Task sampling, CancellationTokenSource stop)
    {
        try { await sampling.ConfigureAwait(false); }
        catch (Exception) { /* The waiting control loop already reported this failure. */ }
        finally { stop.Dispose(); }
    }

    private async Task HoldFixedAsync(
        IReadOnlyList<DeviceDescriptor> devices,
        BladeFanControlSnapshot original,
        BladeFanMode mode,
        int cpuTarget,
        int gpuTarget,
        CancellationToken cancellationToken)
    {
        try
        {
            if (mode == BladeFanMode.Manual)
            {
                // The Blade EC drops a manual target back to its own curve after a while.
                // Reassert the explicit target while fixed control owns the fans.
                using var timer = new PeriodicTimer(_fixedKeepAliveInterval);
                while (await timer.WaitForNextTickAsync(cancellationToken).ConfigureAwait(false))
                {
                    try
                    {
                        await _setFixed(
                            devices, mode, cpuTarget, gpuTarget, cancellationToken).ConfigureAwait(false);
                    }
                    catch (Exception) when (!cancellationToken.IsCancellationRequested)
                    {
                        // A transient HID failure must not drop the explicit setting.
                    }
                }
            }
            else
            {
                await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }

        try
        {
            try
            {
                await RestoreFixedAsync(devices, original, _restoreAutomaticOnStop).ConfigureAwait(false);
            }
            catch (Exception)
            {
                // A rejected manual restore (for example after entering HyperBoost) must
                // still release the fans instead of leaving them unowned or pinned.
                await _setFixed(devices, BladeFanMode.Automatic, null, null, CancellationToken.None).ConfigureAwait(false);
            }
        }
        catch (Exception exception)
        {
            throw new InvalidOperationException("The previous state could not be restored after stopping fixed fan control.", exception);
        }
    }

    private ValueTask RestoreFixedAsync(
        IReadOnlyList<DeviceDescriptor> devices,
        BladeFanControlSnapshot original,
        bool restoreAutomatic = false)
    {
        if (restoreAutomatic || ShouldRestoreAutomatic(devices, original))
        {
            return _setFixed(devices, BladeFanMode.Automatic, null, null, CancellationToken.None);
        }

        return _setFixed(
            devices,
            original.Mode,
            original.Mode == BladeFanMode.Manual ? original.CpuTargetRpm : null,
            original.Mode == BladeFanMode.Manual ? original.GpuTargetRpm : null,
            CancellationToken.None);
    }

    private static bool ShouldRestoreAutomatic(
        IReadOnlyList<DeviceDescriptor> devices,
        BladeFanControlSnapshot original)
    {
        if (original.Mode != BladeFanMode.Manual)
        {
            return false;
        }

        var blade = devices.FirstOrDefault(device =>
            DeviceProtocolFamilies.IsBlade(device.ProtocolFamily));
        if (blade is null)
        {
            return false;
        }

        if (BladeModelCapabilities.RequiresAutomaticFanControl(
                blade.ProductId, original.PerformanceMode))
        {
            return true;
        }

        var range = BladeModelCapabilities.FanTargetRangeFor(
            blade.ProductId, original.PerformanceMode);
        bool Valid(int rpm) =>
            rpm >= range.MinimumRpm && rpm <= range.MaximumRpm &&
            rpm % BladeFanLimits.StepRpm == 0;
        return !Valid(original.CpuTargetRpm) || !Valid(original.GpuTargetRpm);
    }

    private void EnsureStopped()
    {
        if (_worker is not null)
        {
            throw new InvalidOperationException("Fan control is already running.");
        }
    }

    private static IRazerDeviceTelemetryReader RequireReader(IRazerDeviceTelemetryReader? reader) =>
        reader ?? throw new ArgumentNullException(nameof(reader));

    private static IPerformanceMonitor RequireMonitor(IPerformanceMonitor? monitor) =>
        monitor ?? throw new ArgumentNullException(nameof(monitor));
}
