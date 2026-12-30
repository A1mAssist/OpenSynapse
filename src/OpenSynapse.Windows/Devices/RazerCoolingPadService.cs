using System.ComponentModel;
using System.Diagnostics;
using OpenSynapse.Core.Devices;
using OpenSynapse.Core.Diagnostics;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.Windows.Devices;

public sealed record RazerCoolingPadConnection(
    string DevicePath,
    ushort ProductId,
    ushort FeatureReportByteLength)
{
    internal string? PhysicalDeviceKey { get; init; }
}

/// <summary>
/// Fan control for the Razer Laptop Cooling Pad (1532:0F43). The pad exposes one
/// thermal fan; speed is read and written through the existing rzDevice25 thermal
/// commands, and every write is verified by a read-back before it is reported.
/// </summary>
public sealed partial class RazerCoolingPadService
{
    public const string DeviceName = "Razer Laptop Cooling Pad";
    // 0F43 answers a feature query in roughly 1--25 ms. The old 500 ms
    // blanket wait serialized six-button-cycle commands into multi-second UI
    // latency; keep a 50 ms margin and let the transport retry slow replies.
    public static readonly TimeSpan DefaultDeviceWait = TimeSpan.FromMilliseconds(50);
    private const int ReadbackPollIntervalMs = 75;
    private const int SpeedReadbackAttempts = 14;
    private static readonly TimeSpan SpeedReadbackBudget = TimeSpan.FromSeconds(8);
    private const int ModeReadbackAttempts = 6;
    private static readonly TimeSpan ModeReadbackBudget = TimeSpan.FromMilliseconds(3600);

    private readonly IRazerFeatureTransport _transport;
    private readonly TimeSpan _deviceWait;
    private readonly Action<string>? _diagnostic;
    private int _fanSampleUnsupported;
    private CancellationTokenSource _userFanWrites = new();

    internal bool HyperBoostActive
    {
        get => _userFanWrites.IsCancellationRequested;
        set
        {
            if (value == HyperBoostActive) return;
            if (value) _userFanWrites.Cancel();
            else _userFanWrites = new();
        }
    }

    internal RazerCoolingPadService(
        IRazerFeatureTransport transport,
        string devicePath,
        TimeSpan deviceWait,
        Action<string>? diagnostic = null)
    {
        _transport = transport ?? throw new ArgumentNullException(nameof(transport));
        DevicePath = string.IsNullOrWhiteSpace(devicePath)
            ? throw new ArgumentException("A HID device path is required.", nameof(devicePath))
            : devicePath;
        _deviceWait = deviceWait;
        _diagnostic = diagnostic;
    }

    public string DevicePath { get; }
    internal string? PhysicalDeviceKey { get; init; }

    public ushort ProductId => RazerCoolingPadProtocol.ProductId;

    /// <summary>Compatibility entry point. 0D:81 reads the target, not fan rotation.</summary>
    public Task<int> ReadSpeedRpmAsync(CancellationToken cancellationToken = default) =>
        ReadTargetRpmAsync(cancellationToken);

    // Only the explicit page refresh requests this optional sample. Keep it out
    // of discovery, profile replay and the control loop until its scale is known.
    internal async Task LogFanSampleAsync(CancellationToken cancellationToken)
    {
        if (_diagnostic is null) return;
        if (Volatile.Read(ref _fanSampleUnsupported) != 0) return;
        try
        {
            var response = await QueryAsync(RazerCoolingPadProtocol.CreateGetCurrentSpeedRequest(),
                "read Fan1 sample", cancellationToken).ConfigureAwait(false);
            var raw = RazerCoolingPadProtocol.ParseCurrentSpeedRaw(response);
            _diagnostic($"cooling pad Fan1 0D:88 raw=0x{raw:X2} (scale unknown)");
        }
        catch (NotSupportedException exception)
        {
            // 0D:88 is optional and unsupported by at least one firmware. Remember
            // that answer for this connection instead of logging it on every refresh.
            Volatile.Write(ref _fanSampleUnsupported, 1);
            _diagnostic($"cooling pad Fan1 0D:88 unavailable: unsupported; skipping until reconnect: {exception.Message}");
        }
        catch (Exception exception) when (IsExpected(exception) || exception is TimeoutException)
        {
            _diagnostic($"cooling pad Fan1 0D:88 unavailable: {exception.Message}");
        }
    }

    public async Task<int> ReadTargetRpmAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            var response = await QueryAsync(
                RazerCoolingPadProtocol.CreateGetSpeedRequest(),
                "read target",
                cancellationToken).ConfigureAwait(false);
            return RazerCoolingPadProtocol.ParseTargetRpm(response);
        }
        catch (Exception exception) when (IsExpected(exception))
        {
            throw new InvalidOperationException($"Cooling pad target read failed: {exception.Message}", exception);
        }
    }

    public async Task<int> SetSpeedRpmAsync(int rpm, CancellationToken cancellationToken = default)
    {
        // Validate the target before reading the device so an invalid value touches nothing.
        var request = RazerCoolingPadProtocol.CreateSetSpeedRequest(rpm);
        int? original = null;
        RazerCoolingPadCoolingMode? originalPreset = null;
        try
        {
            var target = await ReadTargetRpmAsync(cancellationToken).ConfigureAwait(false);
            if (target == 0)
            {
                var firmware = await ReadCoolingModeAsync(RazerCoolingPadProtocol.CoolingModeOwnerFirmware, cancellationToken).ConfigureAwait(false);
                if (firmware.ModeId == (byte)RazerCoolingPadFixedMode.Off && CanRestore(firmware))
                    originalPreset = firmware;
            }
            else if (target > RazerCoolingPadProtocol.MaximumRpm)
            {
                // Above the manual limit only a matching High preset can restore the target.
                var preset = await ReadCoolingModeAsync(cancellationToken).ConfigureAwait(false);
                if (preset.ModeId != (byte)RazerCoolingPadFixedMode.High || preset.Rpm != target)
                    preset = await ReadCoolingModeAsync(RazerCoolingPadProtocol.CoolingModeOwnerFirmware, cancellationToken).ConfigureAwait(false);
                if (preset.ModeId != (byte)RazerCoolingPadFixedMode.High || preset.Rpm != target)
                    throw new InvalidOperationException($"No matching High preset to restore {target} RPM.");
                originalPreset = preset;
            }

            original = target;
            return await WriteAndVerifyTargetAsync(
                    request, rpm, "set speed",
                    SpeedReadbackAttempts, SpeedReadbackBudget, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (Exception exception) when (IsExpected(exception) || exception is OperationCanceledException)
        {
            if (!HyperBoostActive && original is int restore && restore != rpm && (restore != 0 || originalPreset is not null))
            {
                try
                {
                    if (originalPreset is { } preset)
                    {
                        await RestoreFanAsync(preset, restore, CancellationToken.None).ConfigureAwait(false);
                    }
                    else
                    {
                        await WriteAndVerifyTargetAsync(RazerCoolingPadProtocol.CreateSetSpeedRequest(restore),
                            restore, "restore speed", SpeedReadbackAttempts,
                            SpeedReadbackBudget, CancellationToken.None).ConfigureAwait(false);
                    }
                }
                catch (Exception restoreException) when (IsExpected(restoreException))
                {
                    _diagnostic?.Invoke($"cooling pad speed restore failed: {restoreException.Message}");
                }
            }

            if (exception is OperationCanceledException) throw;
            throw new InvalidOperationException($"Cooling pad speed update failed: {exception.Message}", exception);
        }
    }

    private async Task<int> WriteAndVerifyTargetAsync(
        byte[] request,
        int targetRpm,
        string label,
        int attempts,
        TimeSpan budget,
        CancellationToken cancellationToken)
    {
        await QueryAsync(request, label, cancellationToken).ConfigureAwait(false);
        return await WaitForTargetRpmAsync(targetRpm, label, attempts, budget, cancellationToken)
            .ConfigureAwait(false);
    }

    /// <summary>
    /// Firmware can acknowledge a target write before 0D:81 reflects it. Re-read a
    /// valid but lagging value within a bounded budget; never repeat the write here.
    /// </summary>
    private async Task<int> WaitForTargetRpmAsync(
        int targetRpm,
        string label,
        int attempts,
        TimeSpan budget,
        CancellationToken cancellationToken)
    {
        var started = Stopwatch.GetTimestamp();
        var samples = 0;
        var readback = -1;
        while (samples < attempts)
        {
            cancellationToken.ThrowIfCancellationRequested();
            readback = await ReadTargetRpmAsync(cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            samples++;
            if (readback == targetRpm)
            {
                _diagnostic?.Invoke($"cooling pad {label}: verified target {readback} RPM");
                return readback;
            }

            if (samples >= attempts || Stopwatch.GetElapsedTime(started) >= budget) break;
            await Task.Delay(ReadbackPollIntervalMs, cancellationToken).ConfigureAwait(false);
        }

        _diagnostic?.Invoke(
            $"cooling pad {label} unconfirmed after {samples} samples: wanted={targetRpm} last={readback}");
        throw new InvalidOperationException(
            $"Cooling pad target readback mismatch: wrote {targetRpm}, read {readback} RPM after {samples} samples.");
    }

    /// <summary>
    /// One custom-curve or HyperBoost tick: optionally write the target, then take one readback.
    /// The view model owns confirmation timing so a slow downward transition does not
    /// repeat writes or block a timely increase to a higher temperature step.
    /// </summary>
    internal async Task<int> ExchangeCurveTargetAsync(
        int rpm,
        bool writeTarget,
        CancellationToken cancellationToken = default,
        bool hyperBoost = false)
    {
        var target = RazerCoolingPadProtocol.QuantizeTargetRpm(rpm);
        if (writeTarget)
        {
            await QueryAsync(
                RazerCoolingPadProtocol.CreateSetSpeedRequest(target),
                hyperBoost ? "set HyperBoost speed" : "set custom curve speed",
                cancellationToken, hyperBoost).ConfigureAwait(false);
        }

        return await ReadTargetRpmAsync(cancellationToken).ConfigureAwait(false);
    }

    public static async Task<RazerCoolingPadConnection?> FindAsync(
        Action<string>? diagnostic = null,
        CancellationToken cancellationToken = default)
    {
        var interfaces = await WindowsHidDiscovery.FindVendorFeatureInterfacesAsync(
            RazerCoolingPadProtocol.VendorId,
            RazerFeatureReport.Length,
            cancellationToken).ConfigureAwait(false);
        var chosen = interfaces
            .Where(item => item.ProductId == RazerCoolingPadProtocol.ProductId)
            .OrderByDescending(item => item.Access == DeviceAccessState.Available)
            .ThenBy(item => item.DevicePath, StringComparer.OrdinalIgnoreCase)
            .FirstOrDefault();
        if (chosen is null)
        {
            diagnostic?.Invoke(
                "cooling pad found no admitted 91-byte interface; " +
                $"enumerated={string.Join(",", interfaces.Select(item => $"{item.ProductId:X4}"))}");
            return null;
        }

        diagnostic?.Invoke(
            $"cooling pad selected pid={chosen.ProductId:X4} path={RazerFeatureTransport.DescribeDevicePath(chosen.DevicePath)} " +
            $"usage=0x{chosen.UsagePage:X4}:0x{chosen.Usage:X4} access={chosen.Access}");
        return new RazerCoolingPadConnection(
            chosen.DevicePath,
            chosen.ProductId,
            chosen.FeatureReportByteLength) { PhysicalDeviceKey = chosen.PhysicalDeviceKey };
    }

    public static async Task<RazerCoolingPadService?> ConnectAsync(
        Action<string>? diagnostic = null,
        CancellationToken cancellationToken = default)
    {
        var connection = await FindAsync(diagnostic, cancellationToken).ConfigureAwait(false);
        return connection is null
            ? null
            : new RazerCoolingPadService(
                new RazerFeatureTransport(),
                connection.DevicePath,
                DefaultDeviceWait,
                diagnostic) { PhysicalDeviceKey = connection.PhysicalDeviceKey };
    }

    private async Task<byte[]> QueryAsync(
        byte[] request,
        string label,
        CancellationToken cancellationToken,
        bool hyperBoost = false)
    {
        // Also revoke writes waiting for the shared HID endpoint, including rollback.
        var fanWrite = RazerThermalAccessoryWire.Pad.IsFanWrite(request);
        var userWrites = _userFanWrites.Token;
        var lighting = request[RazerFeatureReport.CommandClassOffset] == RazerCoolingPadProtocol.ChromaClass;
        using var linked = lighting || (fanWrite && !hyperBoost)
            ? CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, lighting ? _lightingLifetime.Token : userWrites)
            : null;
        if (fanWrite && hyperBoost != userWrites.IsCancellationRequested)
            throw new InvalidOperationException("Cooling pad fan ownership changed.");
        if (!lighting || LocalDiagnosticLog.TraceSuccessfulHidRequests)
            _diagnostic?.Invoke(
                $"cooling pad {label}: size={request[6]}, class=0x{request[7]:X2}, command=0x{request[8]:X2}");
        try
        {
            var token = linked?.Token ?? cancellationToken;
            token.ThrowIfCancellationRequested();
            var reply = await _transport.QueryPreparedAsync(DevicePath, request, _deviceWait, token).ConfigureAwait(false);
            if (lighting) _lightingLifetime.Token.ThrowIfCancellationRequested();
            return reply;
        }
        catch (OperationCanceledException) when (fanWrite && !hyperBoost && userWrites.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
        {
            throw new InvalidOperationException("HyperBoost took control of the cooling pad fan.");
        }
        catch (Exception error) when (lighting && !LightingRetired && IsExpected(error))
        {
            _diagnostic?.Invoke($"cooling pad {label} failed: class=0x{request[7]:X2}, command=0x{request[8]:X2}: {error.Message}");
            throw;
        }
    }

    private static bool IsExpected(Exception exception) =>
        exception is IOException or InvalidDataException or InvalidOperationException or
            NotSupportedException or Win32Exception or UnauthorizedAccessException or ArgumentException or TimeoutException;
}
