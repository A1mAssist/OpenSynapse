using System.Globalization;
using OpenSynapse.Core.Profiles;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.Windows.Devices;

/// <summary>
/// Host-side executor for the PWM PC Fan Controller (0F3C). The vendor
/// application samples CPU temperature, evaluates each port's nine-point curve
/// and writes percentage duty through 0D:0D. The controller does not execute the
/// curve itself, so this runtime keeps the loop alive independently of the UI.
/// Hardware modes, indicator disable and curve duty all follow the vendor's
/// per-port thermal objects.
/// </summary>
internal sealed class RazerPwmThermalRuntime : IAsyncDisposable
{
    private sealed record PortSnapshot(byte Mode, int DutyPercent, int TargetRpm);

    private sealed record Checkpoint(
        ThermalProfileSettings Settings,
        int ManualTakeoverMask,
        Dictionary<int, PortSnapshot> Hardware,
        Dictionary<int, int> LastDuties,
        bool HasAppliedSettings,
        bool TemperatureFallbackActive,
        string LastError);

    private readonly RazerThermalAccessoryService _service;
    private readonly Func<CancellationToken, ValueTask<double?>>? _sampleCpuTemperature;
    private readonly TimeSpan _pollInterval;
    private readonly Action<string>? _diagnostic;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly CancellationTokenSource _lifetime = new();
    private readonly Dictionary<int, int> _lastDuties = [];
    private readonly Task? _pollTask;
    private int _manualTakeoverMask;
    private volatile bool _hasAppliedSettings;
    private int _disposeState;
    private ThermalProfileSettings _settings = RazerPwmThermalDefaults.Create();
    private bool _disposed;
    private volatile bool _temperatureFallbackActive;
    private volatile string _lastError = string.Empty;

    internal RazerPwmThermalRuntime(
        RazerThermalAccessoryService service,
        Func<CancellationToken, ValueTask<double?>>? sampleCpuTemperature = null,
        TimeSpan? pollInterval = null,
        Action<string>? diagnostic = null,
        bool startBackgroundLoop = true)
    {
        _service = service ?? throw new ArgumentNullException(nameof(service));
        _sampleCpuTemperature = sampleCpuTemperature;
        _pollInterval = pollInterval ?? TimeSpan.FromMilliseconds(2500);
        if (_pollInterval <= TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(pollInterval));
        _diagnostic = diagnostic;
        if (startBackgroundLoop && sampleCpuTemperature is not null)
            _pollTask = Task.Run(() => RunPollingAsync(_lifetime.Token));
    }

    internal TimeSpan PollInterval => _pollInterval;
    internal bool TemperatureFallbackActive => _temperatureFallbackActive;
    internal string LastError => _lastError;
    internal bool HasAppliedSettings => _hasAppliedSettings;

    internal async Task<ThermalProfileSettings> GetSettingsAsync(CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            return Clone(_settings);
        }
        finally
        {
            _gate.Release();
        }
    }

    internal Task<RazerThermalState> ReadStateAsync(CancellationToken cancellationToken = default) =>
        _service.ReadStateAsync(cancellationToken);

    internal async Task ApplySettingsAsync(
        ThermalProfileSettings requested,
        CancellationToken cancellationToken = default)
    {
        _ = await ApplySettingsCoreAsync(requested, persistAsync: null, cancellationToken)
            .ConfigureAwait(false);
    }

    /// <summary>
    /// Applies the hardware configuration and persists the profile under the
    /// same runtime gate. If the profile store rejects the save, both the
    /// hardware snapshot and in-memory runtime state are restored.
    /// </summary>
    internal Task<bool> ApplySettingsAndPersistAsync(
        ThermalProfileSettings requested,
        Func<CancellationToken, Task<bool>> persistAsync,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(persistAsync);
        return ApplySettingsCoreAsync(requested, persistAsync, cancellationToken);
    }

    private async Task<bool> ApplySettingsCoreAsync(
        ThermalProfileSettings requested,
        Func<CancellationToken, Task<bool>>? persistAsync,
        CancellationToken cancellationToken)
    {
        var target = Normalize(requested);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            var hardwareEquivalent = _hasAppliedSettings && HardwareEquivalent(_settings, target);
            var checkpoint = new Checkpoint(
                Clone(_settings),
                _manualTakeoverMask,
                await CaptureSnapshotCoreAsync(cancellationToken).ConfigureAwait(false),
                new Dictionary<int, int>(_lastDuties),
                _hasAppliedSettings,
                _temperatureFallbackActive,
                _lastError);
            try
            {
                if (!hardwareEquivalent)
                {
                    await ApplyHardwareCoreAsync(target, cancellationToken).ConfigureAwait(false);
                }
                _settings = target;
                _manualTakeoverMask = 0;
                _lastError = string.Empty;
                _temperatureFallbackActive = false;
                _hasAppliedSettings = true;
                await PollIfAdvancedCoreAsync(target, cancellationToken, throwOnFailure: true)
                    .ConfigureAwait(false);

                if (persistAsync is not null &&
                    !await persistAsync(cancellationToken).ConfigureAwait(false))
                {
                    var restoreError = await RestoreCheckpointCoreAsync(checkpoint).ConfigureAwait(false);
                    _lastError = restoreError is null
                        ? "Profile save failed; previous PWM fan settings restored."
                        : $"Profile save failed; restore failed: {restoreError}";
                    _diagnostic?.Invoke($"PWM fan profile save failed: {_lastError}");
                    if (restoreError is not null)
                    {
                        throw new InvalidOperationException(_lastError, restoreError);
                    }
                    return false;
                }
                return true;
            }
            catch (Exception exception) when (IsExpected(exception))
            {
                var restoreError = await RestoreCheckpointCoreAsync(checkpoint).ConfigureAwait(false);
                _lastError = restoreError is null
                    ? exception.Message
                    : $"{exception.Message}; restore failed: {restoreError}";
                _diagnostic?.Invoke($"PWM fan setting apply failed: {_lastError}");
                if (restoreError is not null)
                {
                    throw new InvalidOperationException(_lastError,
                        new AggregateException(exception, restoreError));
                }
                throw;
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// Evaluates and writes the active curves once. Missing temperature holds
    /// the last known positive duty (or the configured manual duty) instead of
    /// writing zero or ramping to 100%.
    /// </summary>
    internal async Task PollCurveAsync(
        double? cpuTemperatureCelsius,
        CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            await PollAdvancedCoreAsync(cpuTemperatureCelsius, cancellationToken, throwOnFailure: true)
                .ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// An explicit fixed-RPM write takes that channel out of host curve writes,
    /// so the next polling tick cannot overwrite the user's temporary target.
    /// </summary>
    internal async Task<int> SetManualRpmAsync(
        byte channel,
        int rpm,
        CancellationToken cancellationToken = default)
    {
        _ = RazerThermalAccessoryProtocol.PwmThermalId(channel);
        _ = RazerThermalAccessoryProtocol.ToPwmUnits(rpm);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            var originalMode = await _service.ReadPwmModeAsync(channel, cancellationToken).ConfigureAwait(false);
            var originalDuty = await _service.ReadPwmDutyCycleAsync(channel, cancellationToken).ConfigureAwait(false);
            var originalTarget = await _service.ReadPwmTargetRpmAsync(channel, cancellationToken)
                .ConfigureAwait(false);
            var wasFixedTakeover = IsManualPort(channel);
            try
            {
                await _service.SetPwmModeAsync(
                    channel, RazerThermalAccessoryProtocol.PwmModeManual, cancellationToken)
                    .ConfigureAwait(false);
                var actual = await _service.SetPwmSpeedAsync(channel, rpm, cancellationToken)
                    .ConfigureAwait(false);
                SetManualPort(channel);
                _lastDuties.Remove(channel);
                var updated = Clone(_settings);
                var port = RazerPwmThermalDefaults.PortSettings(updated, channel);
                port.Mode = "MANUAL";
                port.IndicatorEnabled = true;
                _settings = updated;
                _hasAppliedSettings = true;
                _lastError = string.Empty;
                return actual;
            }
            catch (Exception exception) when (IsExpected(exception))
            {
                var restoreError = await RestoreSinglePortCoreAsync(
                    channel, originalMode, originalDuty, wasFixedTakeover ? originalTarget : null)
                    .ConfigureAwait(false);
                _lastError = restoreError is null
                    ? exception.Message
                    : $"{exception.Message}; restore failed: {restoreError}";
                if (restoreError is not null)
                {
                    throw new InvalidOperationException(_lastError,
                        new AggregateException(exception, restoreError));
                }
                throw;
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    internal async Task<int> SetManualDutyAsync(
        byte channel,
        int dutyPercent,
        CancellationToken cancellationToken = default)
    {
        _ = RazerThermalAccessoryProtocol.PwmThermalId(channel);
        if (dutyPercent is < 0 or > 100)
            throw new ArgumentOutOfRangeException(nameof(dutyPercent), dutyPercent, "PWM duty is 0..100%.");
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            var originalMode = await _service.ReadPwmModeAsync(channel, cancellationToken).ConfigureAwait(false);
            var originalDuty = await _service.ReadPwmDutyCycleAsync(channel, cancellationToken).ConfigureAwait(false);
            var originalTarget = await _service.ReadPwmTargetRpmAsync(channel, cancellationToken).ConfigureAwait(false);
            var wasFixedTakeover = IsManualPort(channel);
            try
            {
                await _service.SetPwmModeAsync(
                    channel, RazerThermalAccessoryProtocol.PwmModeManual, cancellationToken)
                    .ConfigureAwait(false);
                var actual = await _service.SetPwmDutyCycleAsync(channel, dutyPercent, cancellationToken)
                    .ConfigureAwait(false);
                SetManualPort(channel);
                _lastDuties[channel] = actual;
                var updated = Clone(_settings);
                var port = RazerPwmThermalDefaults.PortSettings(updated, channel);
                port.Mode = "MANUAL";
                port.IndicatorEnabled = true;
                port.ManualDutyPercent = actual;
                _settings = updated;
                _hasAppliedSettings = true;
                _lastError = string.Empty;
                return actual;
            }
            catch (Exception exception) when (IsExpected(exception))
            {
                var restoreError = await RestoreSinglePortCoreAsync(
                    channel, originalMode, originalDuty, wasFixedTakeover ? originalTarget : null)
                    .ConfigureAwait(false);
                _lastError = restoreError is null
                    ? exception.Message
                    : $"{exception.Message}; restore failed: {restoreError}";
                if (restoreError is not null)
                {
                    throw new InvalidOperationException(_lastError,
                        new AggregateException(exception, restoreError));
                }
                throw;
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    internal bool IsManualTakeover(byte channel) => IsManualPort(channel);

    private async Task RunPollingAsync(CancellationToken cancellationToken)
    {
        using var timer = new PeriodicTimer(_pollInterval);
        try
        {
            while (await timer.WaitForNextTickAsync(cancellationToken).ConfigureAwait(false))
            {
                double? cpu = null;
                try
                {
                    cpu = await _sampleCpuTemperature!(cancellationToken).ConfigureAwait(false);
                }
                catch (Exception exception) when (IsExpected(exception))
                {
                    _diagnostic?.Invoke($"PWM fan temperature sample failed: {exception.Message}");
                }

                try
                {
                    await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
                    try
                    {
                        if (_disposed) return;
                        await PollAdvancedCoreAsync(cpu, cancellationToken, throwOnFailure: false)
                            .ConfigureAwait(false);
                    }
                    finally
                    {
                        _gate.Release();
                    }
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    return;
                }
                catch (Exception exception) when (IsExpected(exception))
                {
                    _lastError = exception.Message;
                    _diagnostic?.Invoke($"PWM fan curve poll failed: {exception.Message}");
                }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
    }

    private async Task ApplyHardwareCoreAsync(
        ThermalProfileSettings target,
        CancellationToken cancellationToken)
    {
        for (var port = 1; port <= RazerPwmThermalDefaults.PortCount; port++)
        {
            var channel = checked((byte)port);
            var settings = RazerPwmThermalDefaults.PortSettings(target, port);
            if (settings.IndicatorEnabled == false)
            {
                // Vendor disable branch: MANUAL mode must succeed, then duty 0%.
                await SetModeCoreAsync(channel, RazerThermalAccessoryProtocol.PwmModeManual, cancellationToken)
                    .ConfigureAwait(false);
                var off = await _service.SetPwmDutyCycleAsync(channel, 0, cancellationToken)
                    .ConfigureAwait(false);
                _lastDuties[port] = off;
                continue;
            }

            switch (settings.Mode ?? RazerPwmThermalDefaults.DefaultMode)
            {
                case "QUIET":
                    await SetModeCoreAsync(channel, RazerThermalAccessoryProtocol.PwmModeQuiet, cancellationToken)
                        .ConfigureAwait(false);
                    _lastDuties.Remove(port);
                    break;
                case "NORMAL":
                    await SetModeCoreAsync(channel, RazerThermalAccessoryProtocol.PwmModeNormal, cancellationToken)
                        .ConfigureAwait(false);
                    _lastDuties.Remove(port);
                    break;
                case "PERFORMANCE":
                    await SetModeCoreAsync(
                        channel, RazerThermalAccessoryProtocol.PwmModePerformance, cancellationToken)
                        .ConfigureAwait(false);
                    _lastDuties.Remove(port);
                    break;
                case "MANUAL":
                {
                    var duty = settings.ManualDutyPercent ??
                        RazerPwmThermalDefaults.DefaultManualDutyPercent;
                    await SetModeCoreAsync(channel, RazerThermalAccessoryProtocol.PwmModeManual, cancellationToken)
                        .ConfigureAwait(false);
                    var actual = await _service.SetPwmDutyCycleAsync(channel, duty, cancellationToken)
                        .ConfigureAwait(false);
                    _lastDuties[port] = actual;
                    break;
                }
                case "ADVANCED":
                    // QUIET/NORMAL/PERFORMANCE map to 5/6/7; both MANUAL and
                    // ADVANCED use firmware mode 4. Write a safe positive duty
                    // immediately so the fan never sits at 0 while the first
                    // temperature sample or curve write is pending/failing.
                    await SetModeCoreAsync(channel, RazerThermalAccessoryProtocol.PwmModeManual, cancellationToken)
                        .ConfigureAwait(false);
                    var configured = settings.ManualDutyPercent ?? RazerPwmThermalDefaults.DefaultManualDutyPercent;
                    var safeDuty = Math.Clamp(
                        configured > 0 ? configured : RazerPwmThermalDefaults.DefaultManualDutyPercent,
                        1,
                        100);
                    var safeActual = await _service.SetPwmDutyCycleAsync(
                        channel, safeDuty, cancellationToken).ConfigureAwait(false);
                    _lastDuties[port] = safeActual;
                    break;
                default:
                    throw new InvalidOperationException(
                        $"Unsupported PWM fan mode '{settings.Mode}'.");
            }
        }
    }

    private Task SetModeCoreAsync(byte channel, byte mode, CancellationToken cancellationToken) =>
        _service.SetPwmModeAsync(channel, mode, cancellationToken);

    private async Task PollIfAdvancedCoreAsync(
        ThermalProfileSettings target,
        CancellationToken cancellationToken,
        bool throwOnFailure)
    {
        if (!HasAdvancedPort(target))
        {
            _temperatureFallbackActive = false;
            return;
        }

        double? cpu = null;
        if (_sampleCpuTemperature is not null)
        {
            try
            {
                cpu = await _sampleCpuTemperature(cancellationToken).ConfigureAwait(false);
            }
            catch (Exception exception) when (IsExpected(exception))
            {
                _diagnostic?.Invoke($"PWM fan temperature sample failed: {exception.Message}");
            }
        }
        await PollAdvancedCoreAsync(cpu, cancellationToken, throwOnFailure).ConfigureAwait(false);
    }

    private async Task PollAdvancedCoreAsync(
        double? cpuTemperatureCelsius,
        CancellationToken cancellationToken,
        bool throwOnFailure)
    {
        var activePorts = Enumerable.Range(1, RazerPwmThermalDefaults.PortCount)
            .Where(port => IsAdvancedActivePort(port))
            .ToArray();
        if (activePorts.Length == 0)
        {
            _temperatureFallbackActive = false;
            return;
        }

        var validTemperature = cpuTemperatureCelsius is { } value &&
            double.IsFinite(value) && value is >= 0 and <= 150;
        if (!validTemperature)
        {
            await EnterTemperatureFallbackCoreAsync(activePorts, cancellationToken, throwOnFailure)
                .ConfigureAwait(false);
            return;
        }

        _temperatureFallbackActive = false;
        List<Exception>? errors = null;
        foreach (var port in activePorts)
        {
            if (IsManualPort(port)) continue;
            var portSettings = RazerPwmThermalDefaults.PortSettings(_settings, port);
            var targetDuty = RazerPwmThermalDefaults.EvaluateCurve(
                portSettings.Curve!, cpuTemperatureCelsius!.Value);
            if (_lastDuties.TryGetValue(port, out var last) && last == targetDuty)
            {
                continue;
            }

            try
            {
                var actual = await _service.SetPwmDutyCycleAsync(
                    checked((byte)port), targetDuty, cancellationToken).ConfigureAwait(false);
                _lastDuties[port] = actual;
            }
            catch (Exception exception) when (IsExpected(exception))
            {
                (errors ??= []).Add(exception);
                _diagnostic?.Invoke(
                    $"PWM fan curve write failed for fan {port}: {exception.Message}");
                // Hold the last positive duty. If there is no usable last value,
                // actively restore a controlled duty instead of risking a fan
                // stopping at zero after the switch into firmware manual mode.
                if (!_lastDuties.TryGetValue(port, out var held) || held <= 0)
                {
                    var configured = portSettings.ManualDutyPercent ??
                        RazerPwmThermalDefaults.DefaultManualDutyPercent;
                    var fallback = Math.Clamp(
                        configured > 0 ? configured : RazerPwmThermalDefaults.DefaultManualDutyPercent,
                        1,
                        100);
                    try
                    {
                        var actual = await _service.SetPwmDutyCycleAsync(
                            checked((byte)port), fallback, cancellationToken).ConfigureAwait(false);
                        _lastDuties[port] = actual;
                    }
                    catch (Exception fallbackException) when (IsExpected(fallbackException))
                    {
                        errors.Add(fallbackException);
                        _diagnostic?.Invoke(
                            $"PWM fan fallback write failed for fan {port}: {fallbackException.Message}");
                    }
                }
            }
        }

        if (errors is null)
        {
            _lastError = string.Empty;
            return;
        }

        _lastError = string.Join("; ", errors.Select(error => error.Message));
        if (throwOnFailure)
        {
            throw errors.Count == 1 ? errors[0] : new AggregateException(errors);
        }
    }

    private async Task EnterTemperatureFallbackCoreAsync(
        IReadOnlyList<int> activePorts,
        CancellationToken cancellationToken,
        bool throwOnFailure)
    {
        _temperatureFallbackActive = true;
        var changed = !string.Equals(
            _lastError, "CPU temperature unavailable; controlled manual cooling active.",
            StringComparison.Ordinal);
        _lastError = "CPU temperature unavailable; controlled manual cooling active.";
        if (changed)
            _diagnostic?.Invoke("PWM fan temperature unavailable; holding a controlled manual duty.");

        List<Exception>? errors = null;
        foreach (var port in activePorts)
        {
            if (IsManualPort(port)) continue;
            var portSettings = RazerPwmThermalDefaults.PortSettings(_settings, port);
            var configured = portSettings.ManualDutyPercent ?? 0;
            var fallback = _lastDuties.TryGetValue(port, out var last) && last > 0
                ? last
                : configured > 0
                    ? configured
                    : RazerPwmThermalDefaults.DefaultManualDutyPercent;
            fallback = Math.Clamp(fallback, 1, 100);
            if (_lastDuties.TryGetValue(port, out last) && last == fallback) continue;
            try
            {
                var actual = await _service.SetPwmDutyCycleAsync(
                    checked((byte)port), fallback, cancellationToken).ConfigureAwait(false);
                _lastDuties[port] = actual;
            }
            catch (Exception exception) when (IsExpected(exception))
            {
                (errors ??= []).Add(exception);
                _diagnostic?.Invoke(
                    $"PWM fan fallback write failed for fan {port}: {exception.Message}");
            }
        }

        if (errors is null) return;
        var message = string.Join("; ", errors.Select(error => error.Message));
        _lastError = $"{_lastError} {message}";
        if (throwOnFailure)
            throw errors.Count == 1 ? errors[0] : new AggregateException(errors);
    }

    private async Task<Dictionary<int, PortSnapshot>> CaptureSnapshotCoreAsync(
        CancellationToken cancellationToken)
    {
        var snapshot = new Dictionary<int, PortSnapshot>();
        for (var port = 1; port <= RazerPwmThermalDefaults.PortCount; port++)
        {
            var channel = checked((byte)port);
            var mode = await _service.ReadPwmModeAsync(channel, cancellationToken).ConfigureAwait(false);
            var duty = await _service.ReadPwmDutyCycleAsync(channel, cancellationToken).ConfigureAwait(false);
            var target = await _service.ReadPwmTargetRpmAsync(channel, cancellationToken).ConfigureAwait(false);
            snapshot[port] = new PortSnapshot(mode, duty, target);
        }
        return snapshot;
    }

    private async Task<Exception?> RestoreCheckpointCoreAsync(Checkpoint checkpoint)
    {
        var error = await RestoreSnapshotCoreAsync(checkpoint.Hardware, checkpoint.ManualTakeoverMask)
            .ConfigureAwait(false);
        _settings = Clone(checkpoint.Settings);
        _manualTakeoverMask = checkpoint.ManualTakeoverMask;
        _lastDuties.Clear();
        foreach (var (port, duty) in checkpoint.LastDuties)
        {
            _lastDuties[port] = duty;
        }
        _hasAppliedSettings = checkpoint.HasAppliedSettings;
        _temperatureFallbackActive = checkpoint.TemperatureFallbackActive;
        _lastError = checkpoint.LastError;
        return error;
    }

    private async Task<Exception?> RestoreSnapshotCoreAsync(
        IReadOnlyDictionary<int, PortSnapshot> snapshot,
        int previousTakeoverMask)
    {
        using var recovery = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        Exception? first = null;
        foreach (var (port, state) in snapshot)
        {
            try
            {
                var channel = checked((byte)port);
                await _service.SetPwmModeAsync(channel, state.Mode, recovery.Token).ConfigureAwait(false);
                if (state.Mode == RazerThermalAccessoryProtocol.PwmModeManual &&
                    (previousTakeoverMask & (1 << port)) != 0)
                {
                    await _service.SetPwmSpeedAsync(
                        channel, state.TargetRpm, recovery.Token).ConfigureAwait(false);
                }
                else
                {
                    await _service.SetPwmDutyCycleAsync(
                        channel, state.DutyPercent, recovery.Token).ConfigureAwait(false);
                }
            }
            catch (Exception exception) when (IsExpected(exception) || exception is OperationCanceledException)
            {
                first ??= exception;
                _diagnostic?.Invoke(
                    $"PWM fan restore failed for fan {port}: {exception.Message}");
            }
        }
        foreach (var (port, state) in snapshot)
        {
            if (state.Mode == RazerThermalAccessoryProtocol.PwmModeManual &&
                (previousTakeoverMask & (1 << port)) == 0)
            {
                _lastDuties[port] = state.DutyPercent;
            }
            else
            {
                _lastDuties.Remove(port);
            }
        }
        return first;
    }

    private async Task<Exception?> RestoreSinglePortCoreAsync(
        byte channel,
        byte originalMode,
        int originalDuty,
        int? originalFixedRpm)
    {
        using var recovery = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        try
        {
            await _service.SetPwmModeAsync(channel, originalMode, recovery.Token).ConfigureAwait(false);
            if (originalMode == RazerThermalAccessoryProtocol.PwmModeManual &&
                originalFixedRpm is { } fixedRpm)
            {
                await _service.SetPwmSpeedAsync(channel, fixedRpm, recovery.Token).ConfigureAwait(false);
                _lastDuties.Remove(channel);
            }
            else
            {
                var actual = await _service.SetPwmDutyCycleAsync(channel, originalDuty, recovery.Token)
                    .ConfigureAwait(false);
                _lastDuties[channel] = actual;
            }
            return null;
        }
        catch (Exception exception) when (IsExpected(exception) || exception is OperationCanceledException)
        {
            _diagnostic?.Invoke(
                $"PWM fan restore failed for fan {channel}: {exception.Message}");
            return exception;
        }
    }

    private static ThermalProfileSettings Normalize(ThermalProfileSettings? source) =>
        RazerPwmThermalDefaults.Normalize(source);

    private static ThermalProfileSettings Clone(ThermalProfileSettings source) =>
        Normalize(source);

    private static bool HardwareEquivalent(ThermalProfileSettings left, ThermalProfileSettings right)
    {
        for (var port = 1; port <= RazerPwmThermalDefaults.PortCount; port++)
        {
            var a = RazerPwmThermalDefaults.PortSettings(left, port);
            var b = RazerPwmThermalDefaults.PortSettings(right, port);
            if (!string.Equals(a.Mode, b.Mode, StringComparison.Ordinal) ||
                a.IndicatorEnabled != b.IndicatorEnabled ||
                a.ManualDutyPercent != b.ManualDutyPercent ||
                a.Curve!.Count != b.Curve!.Count)
            {
                return false;
            }
            for (var index = 0; index < a.Curve.Count; index++)
            {
                if (a.Curve[index].TemperatureCelsius != b.Curve[index].TemperatureCelsius ||
                    a.Curve[index].DutyPercent != b.Curve[index].DutyPercent)
                {
                    return false;
                }
            }
        }
        return true;
    }

    private bool HasAdvancedPort(ThermalProfileSettings settings) =>
        Enumerable.Range(1, RazerPwmThermalDefaults.PortCount).Any(port => IsAdvancedActivePort(port, settings));

    private bool IsAdvancedActivePort(int port, ThermalProfileSettings? settings = null)
    {
        settings ??= _settings;
        var portSettings = RazerPwmThermalDefaults.PortSettings(settings, port);
        return portSettings.IndicatorEnabled == true &&
            string.Equals(portSettings.Mode, "ADVANCED", StringComparison.Ordinal) &&
            !IsManualPort(port);
    }

    private bool IsManualPort(int port) =>
        (_manualTakeoverMask & (1 << port)) != 0;

    private void SetManualPort(int port) =>
        _manualTakeoverMask |= 1 << port;

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposeState, 1) != 0) return;
        _disposed = true;
        _lifetime.Cancel();
        if (_pollTask is not null)
        {
            try
            {
                await _pollTask.WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is TimeoutException or OperationCanceledException)
            {
            }
        }
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            await _service.DisposeAsync().ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
        _lifetime.Dispose();
    }

    private static bool IsExpected(Exception exception) =>
        exception is IOException or InvalidDataException or InvalidOperationException or
            NotSupportedException or TimeoutException or UnauthorizedAccessException or
            System.ComponentModel.Win32Exception or ArgumentException or OperationCanceledException;
}
