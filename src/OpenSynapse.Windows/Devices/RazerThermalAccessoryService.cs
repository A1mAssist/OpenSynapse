using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.Windows.Devices;

internal sealed class RazerThermalAccessoryService : IAsyncDisposable
{
    private readonly RazerAccessoryCommandClient? _client;
    private readonly Func<byte[], bool, CancellationToken, Task<byte[]>>? _elsa;
    private readonly Action<string>? _diagnostic;
    private readonly TimeSpan _pwmCommandSettleDelay;
    private readonly SemaphoreSlim _pwmGate = new(1, 1);

    internal RazerThermalAccessoryService(
        RazerAccessoryCommandClient client,
        Action<string>? diagnostic = null,
        TimeSpan? pwmCommandSettleDelay = null)
    {
        _client = client;
        _diagnostic = diagnostic;
        _pwmCommandSettleDelay = pwmCommandSettleDelay ?? TimeSpan.FromMilliseconds(200);
        if (_pwmCommandSettleDelay < TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(pwmCommandSettleDelay));
    }

    internal RazerThermalAccessoryService(Func<byte[], bool, CancellationToken, Task<byte[]>> elsa)
    {
        _elsa = elsa;
    }

    internal ushort ProductId => _client?.ProductId ?? RazerThermalAccessoryProtocol.HanboProductId;

    internal static async Task<RazerThermalAccessoryService?> ConnectAsync(
        ushort productId,
        Action<string>? diagnostic = null,
        CancellationToken cancellationToken = default) =>
        await ConnectAsync(productId, null, diagnostic, cancellationToken).ConfigureAwait(false);

    internal static async Task<RazerThermalAccessoryService?> ConnectAsync(
        ushort productId,
        string? instanceId,
        Action<string>? diagnostic = null,
        CancellationToken cancellationToken = default)
    {
        if (productId == RazerThermalAccessoryProtocol.HanboProductId)
        {
            var interfaces = await WindowsHidDiscovery.FindVendorInterfacesAsync(0x1532, cancellationToken).ConfigureAwait(false);
            var endpoint = interfaces.FirstOrDefault(item => item.ProductId == productId && IsElsaInterface(item) &&
                item.Access == OpenSynapse.Core.Devices.DeviceAccessState.Available);
            return endpoint is null ? null : new RazerThermalAccessoryService(
                new RazerElsaTransport(endpoint.DevicePath, endpoint.InputReportByteLength, endpoint.OutputReportByteLength).QueryAsync);
        }
        var connection = await RazerAccessoryDiscovery.FindAsync(
            productId,
            65,
            diagnostic,
            cancellationToken,
            instanceId).ConfigureAwait(false);
        if (connection is null)
        {
            connection = await RazerAccessoryDiscovery.FindAsync(
                productId,
                91,
                diagnostic,
                cancellationToken,
                instanceId).ConfigureAwait(false);
        }

        return connection is null
            ? null
            : new RazerThermalAccessoryService(
                new RazerAccessoryCommandClient(connection, diagnostic),
                diagnostic);
    }

    internal async Task<RazerThermalState> ReadStateAsync(CancellationToken cancellationToken = default)
    {
        return ProductId switch
        {
            RazerThermalAccessoryProtocol.HanboProductId => await ReadHanboAsync(cancellationToken)
                .ConfigureAwait(false),
            RazerThermalAccessoryProtocol.PwmProductId => await ReadPwmAsync(cancellationToken)
                .ConfigureAwait(false),
            _ => throw new NotSupportedException($"Thermal accessory {ProductId:X4} is not supported."),
        };
    }

    internal async Task SetHanboModeAsync(
        RazerThermalChannelKind kind,
        int mode,
        int speed,
        CancellationToken cancellationToken = default)
    {
        var isPump = kind == RazerThermalChannelKind.Pump;
        var request = isPump
            ? RazerThermalAccessoryProtocol.CreateHanboSetPump(mode, speed)
            : RazerThermalAccessoryProtocol.CreateHanboSetFan(mode, speed);
        var commandClass = request[1];
        var commandId = request[2];
        await QueryHanboAsync(
            request,
            commandClass,
            commandId,
            cancellationToken).ConfigureAwait(false);
        var read = await QueryHanboAsync(isPump
            ? RazerThermalAccessoryProtocol.CreateHanboGetPumpInfo()
            : RazerThermalAccessoryProtocol.CreateHanboGetFanInfo(),
            isPump ? (byte)0x12 : (byte)0x20, 1, cancellationToken).ConfigureAwait(false);
        var state = isPump ? RazerThermalAccessoryProtocol.ReadHanboPump(read) : RazerThermalAccessoryProtocol.ReadHanboFan(read);
        if (state.Mode != mode || state.TargetDuty != speed)
            throw new InvalidOperationException("Hanbo mode/duty readback did not match.");
    }

    internal async Task<int> SetPwmSpeedAsync(
        byte channelNumber,
        int rpm,
        CancellationToken cancellationToken = default)
    {
        await _pwmGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var thermalId = RazerThermalAccessoryProtocol.PwmThermalId(channelNumber);
            var request = RazerThermalAccessoryProtocol.CreatePwmSetFanSpeed(0x01, thermalId, rpm);
            await _client!.QueryAsync(
                6,
                0x0D,
                0x01,
                request.AsMemory(RazerAccessoryProtocol.ArgumentsOffset, 3),
                response => RazerAccessoryProtocol.MatchesCommand(response, 0x0D, 0x01),
                cancellationToken).ConfigureAwait(false);
            var readback = await ReadPwmChannelCoreAsync(channelNumber, cancellationToken).ConfigureAwait(false);
            if (readback.TargetRpm != rpm)
            {
                throw new InvalidOperationException(
                    $"PWM fan {channelNumber} target readback was {readback.TargetRpm} RPM, expected {rpm}.");
            }

            return readback.TargetRpm.Value;
        }
        finally
        {
            _pwmGate.Release();
        }
    }

    internal async Task<byte> ReadPwmModeAsync(
        byte channelNumber,
        CancellationToken cancellationToken = default)
    {
        await _pwmGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return await ReadPwmModeCoreAsync(channelNumber, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _pwmGate.Release();
        }
    }

    internal async Task SetPwmModeAsync(
        byte channelNumber,
        byte mode,
        CancellationToken cancellationToken = default)
    {
        var thermalId = RazerThermalAccessoryProtocol.PwmThermalId(channelNumber);
        var request = RazerThermalAccessoryProtocol.CreatePwmSetMode(0x01, thermalId, mode);
        await _pwmGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await _client!.QueryAsync(
                4,
                0x0D,
                0x02,
                request.AsMemory(RazerAccessoryProtocol.ArgumentsOffset, 4),
                response => RazerAccessoryProtocol.MatchesCommand(response, 0x0D, 0x02),
                cancellationToken).ConfigureAwait(false);
            if (_pwmCommandSettleDelay > TimeSpan.Zero)
            {
                await Task.Delay(_pwmCommandSettleDelay, cancellationToken).ConfigureAwait(false);
            }
            var actual = await ReadPwmModeCoreAsync(channelNumber, cancellationToken).ConfigureAwait(false);
            if (actual != mode)
            {
                throw new InvalidOperationException(
                    $"PWM fan {channelNumber} mode readback was 0x{actual:X2}, expected 0x{mode:X2}.");
            }
        }
        finally
        {
            _pwmGate.Release();
        }
    }

    internal async Task<int> ReadPwmDutyCycleAsync(
        byte channelNumber,
        CancellationToken cancellationToken = default)
    {
        await _pwmGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return await ReadPwmDutyCycleCoreAsync(channelNumber, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _pwmGate.Release();
        }
    }

    internal async Task<int> SetPwmDutyCycleAsync(
        byte channelNumber,
        int dutyPercent,
        CancellationToken cancellationToken = default)
    {
        var thermalId = RazerThermalAccessoryProtocol.PwmThermalId(channelNumber);
        var request = RazerThermalAccessoryProtocol.CreatePwmSetDutyCycle(0x01, thermalId, dutyPercent);
        await _pwmGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await _client!.QueryAsync(
                3,
                0x0D,
                0x0D,
                request.AsMemory(RazerAccessoryProtocol.ArgumentsOffset, 3),
                response => RazerAccessoryProtocol.MatchesCommand(response, 0x0D, 0x0D),
                cancellationToken).ConfigureAwait(false);
            var actual = await ReadPwmDutyCycleCoreAsync(channelNumber, cancellationToken).ConfigureAwait(false);
            if (actual != dutyPercent)
            {
                throw new InvalidOperationException(
                    $"PWM fan {channelNumber} duty readback was {actual}%, expected {dutyPercent}%.");
            }
            return actual;
        }
        finally
        {
            _pwmGate.Release();
        }
    }

    internal async Task<IReadOnlyList<byte>> ReadHanboCurveAsync(
        RazerThermalChannelKind kind,
        CancellationToken cancellationToken = default)
    {
        var request = kind == RazerThermalChannelKind.Pump
            ? RazerThermalAccessoryProtocol.CreateHanboGetPumpCurve()
            : RazerThermalAccessoryProtocol.CreateHanboGetFanCurve();
        var response = await QueryHanboAsync(
            request,
            request[1],
            request[2],
            cancellationToken).ConfigureAwait(false);
        return RazerThermalAccessoryProtocol.ReadCurve(response);
    }

    internal async Task<int> ReadPwmTargetRpmAsync(
        byte channelNumber,
        CancellationToken cancellationToken = default)
    {
        await _pwmGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var channel = await ReadPwmChannelCoreAsync(channelNumber, cancellationToken).ConfigureAwait(false);
            return channel.TargetRpm ??
                throw new InvalidDataException($"PWM fan {channelNumber} did not report a target RPM.");
        }
        finally
        {
            _pwmGate.Release();
        }
    }

    internal async Task<(int Pump, int Fan)> ReadHanboLedBrightnessAsync(
        CancellationToken cancellationToken = default)
    {
        var response = await QueryHanboAsync(
            RazerThermalAccessoryProtocol.CreateHanboGetLedBrightness(),
            0x72,
            1,
            cancellationToken).ConfigureAwait(false);
        return RazerThermalAccessoryProtocol.ReadHanboLedBrightness(response);
    }

    internal async Task SetHanboLedBrightnessAsync(
        RazerThermalChannelKind kind,
        int brightness,
        CancellationToken cancellationToken = default)
    {
        if (brightness is < 0 or > 100)
        {
            throw new ArgumentOutOfRangeException(nameof(brightness), brightness, "Brightness is 0..100.");
        }

        var device = kind == RazerThermalChannelKind.Pump ? 0 : 1;
        await QueryHanboAsync(
            RazerThermalAccessoryProtocol.CreateHanboSetLedBrightness(device, brightness),
            0x70,
            1,
            cancellationToken).ConfigureAwait(false);
        var (pump, fan) = await ReadHanboLedBrightnessAsync(cancellationToken).ConfigureAwait(false);
        var actual = kind == RazerThermalChannelKind.Pump ? pump : fan;
        if (actual != brightness)
        {
            throw new InvalidOperationException(
                $"Hanbo {kind} brightness readback was {actual}, expected {brightness}.");
        }
    }

    internal async Task SetHanboCpuGpuTemperatureAsync(
        double cpuCelsius,
        double gpuCelsius,
        CancellationToken cancellationToken = default)
    {
        if (!double.IsFinite(cpuCelsius) || !double.IsFinite(gpuCelsius))
        {
            throw new ArgumentOutOfRangeException(nameof(cpuCelsius), "Temperatures must be finite.");
        }

        // rzDeviceElsa writes the integer part and a decimal byte that Uint8Array
        // truncates, so the official wire value is the truncated whole degree.
        var cpu = Math.Clamp((int)cpuCelsius, 0, 255);
        var gpu = Math.Clamp((int)gpuCelsius, 0, 255);
        await QueryHanboAsync(
            RazerThermalAccessoryProtocol.CreateHanboSetCpuGpuTemperature(cpu, gpu),
            0xC0,
            0x01,
            cancellationToken).ConfigureAwait(false);
    }

    internal async Task SetHanboCurveAsync(
        RazerThermalChannelKind kind,
        IReadOnlyList<byte> points,
        CancellationToken cancellationToken = default)
    {
        var request = kind == RazerThermalChannelKind.Pump
            ? RazerThermalAccessoryProtocol.CreateHanboSetPumpCurve(points)
            : RazerThermalAccessoryProtocol.CreateHanboSetFanCurve(points);
        await QueryHanboAsync(
            request,
            request[1],
            request[2],
            cancellationToken).ConfigureAwait(false);
        var actual = await ReadHanboCurveAsync(kind, cancellationToken).ConfigureAwait(false);
        if (!actual.SequenceEqual(points)) throw new InvalidOperationException("Hanbo curve readback did not match.");
    }

    private async Task<RazerThermalState> ReadHanboAsync(CancellationToken cancellationToken)
    {
        var errors = new List<string>();
        var edition = 0;
        try
        {
            var info = await QueryHanboAsync(
                RazerThermalAccessoryProtocol.CreateHanboGetDeviceInfo(),
                0x01,
                0x01,
                cancellationToken).ConfigureAwait(false);
            edition = RazerThermalAccessoryProtocol.ReadHanboEdition(info);
        }
        catch (Exception exception) when (IsExpected(exception))
        {
            errors.Add($"device info: {exception.Message}");
        }

        var channels = new List<RazerThermalChannel>();
        try
        {
            var fan = await QueryHanboAsync(
                RazerThermalAccessoryProtocol.CreateHanboGetFanInfo(),
                0x20,
                0x01,
                cancellationToken).ConfigureAwait(false);
            channels.Add(RazerThermalAccessoryProtocol.ReadHanboFan(fan));
        }
        catch (Exception exception) when (IsExpected(exception))
        {
            errors.Add($"fan: {exception.Message}");
            channels.Add(RazerThermalChannel.Unavailable(1, "Fans", RazerThermalChannelKind.Fan, exception.Message));
        }

        try
        {
            var pump = await QueryHanboAsync(
                RazerThermalAccessoryProtocol.CreateHanboGetPumpInfo(),
                0x12,
                0x01,
                cancellationToken).ConfigureAwait(false);
            channels.Add(RazerThermalAccessoryProtocol.ReadHanboPump(pump));
        }
        catch (Exception exception) when (IsExpected(exception))
        {
            errors.Add($"pump: {exception.Message}");
            channels.Add(RazerThermalChannel.Unavailable(2, "Pump", RazerThermalChannelKind.Pump, exception.Message));
        }

        double? cpu = null;
        double? gpu = null;

        var name = edition == 128
            ? "Razer Hanbo AIO 360MM"
            : edition == 0
                ? "Razer Hanbo AIO 240MM"
                : $"Razer Hanbo AIO ({edition})";
        return new RazerThermalState(
            name,
            edition,
            channels,
            cpu,
            gpu,
            errors.Count == 0 ? null : string.Join("; ", errors));
    }

    private async Task<RazerThermalState> ReadPwmAsync(CancellationToken cancellationToken)
    {
        var channels = new List<RazerThermalChannel>();
        var errors = new List<string>();
        for (byte channel = 1; channel <= RazerThermalAccessoryProtocol.PwmChannelCount; channel++)
        {
            try
            {
                channels.Add(await ReadPwmChannelAsync(channel, true, cancellationToken)
                    .ConfigureAwait(false));
            }
            catch (Exception exception) when (IsExpected(exception))
            {
                errors.Add($"fan {channel}: {exception.Message}");
                channels.Add(RazerThermalChannel.Unavailable(
                    channel, $"Fan {channel}", RazerThermalChannelKind.Fan, exception.Message));
            }
        }

        return new RazerThermalState(
            "Razer PWM PC Fan Controller",
            0,
            channels,
            null,
            null,
            errors.Count == 0 ? null : string.Join("; ", errors));
    }

    private async Task<RazerThermalChannel> ReadPwmChannelAsync(
        byte channelNumber,
        bool includeState,
        CancellationToken cancellationToken)
    {
        await _pwmGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return await ReadPwmChannelCoreAsync(channelNumber, cancellationToken, includeState)
                .ConfigureAwait(false);
        }
        finally
        {
            _pwmGate.Release();
        }
    }

    private async Task<RazerThermalChannel> ReadPwmChannelCoreAsync(
        byte channelNumber,
        CancellationToken cancellationToken,
        bool includeState = false)
    {
        var thermalId = RazerThermalAccessoryProtocol.PwmThermalId(channelNumber);
        var request = RazerThermalAccessoryProtocol.CreatePwmGetFanSpeed(0x01, thermalId);
        var response = await _client!.QueryAsync(
            6,
            0x0D,
            0x81,
            request.AsMemory(RazerAccessoryProtocol.ArgumentsOffset, 2),
            candidate => RazerAccessoryProtocol.MatchesCommand(candidate, 0x0D, 0x81),
            cancellationToken).ConfigureAwait(false);
        var (current, target) = RazerThermalAccessoryProtocol.ReadPwmSpeed(response, 0x01, thermalId);
        int? mode = null;
        int? duty = null;
        if (includeState)
        {
            try
            {
                mode = await ReadPwmModeCoreAsync(channelNumber, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception exception) when (IsExpected(exception))
            {
                _diagnostic?.Invoke($"PWM fan {channelNumber} mode read failed: {exception.Message}");
            }
            try
            {
                duty = await ReadPwmDutyCycleCoreAsync(channelNumber, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception exception) when (IsExpected(exception))
            {
                _diagnostic?.Invoke($"PWM fan {channelNumber} duty read failed: {exception.Message}");
            }
        }
        return new RazerThermalChannel(
            channelNumber,
            $"Fan {channelNumber}",
            RazerThermalChannelKind.Fan,
            current,
            null,
            duty,
            mode,
            true) { TargetRpm = target };
    }

    private async Task<byte> ReadPwmModeCoreAsync(
        byte channelNumber,
        CancellationToken cancellationToken)
    {
        var thermalId = RazerThermalAccessoryProtocol.PwmThermalId(channelNumber);
        var request = RazerThermalAccessoryProtocol.CreatePwmGetMode(0x01, thermalId);
        var response = await _client!.QueryAsync(
            4,
            0x0D,
            0x82,
            request.AsMemory(RazerAccessoryProtocol.ArgumentsOffset, 2),
            candidate => RazerAccessoryProtocol.MatchesCommand(candidate, 0x0D, 0x82),
            cancellationToken).ConfigureAwait(false);
        return RazerThermalAccessoryProtocol.ReadPwmMode(response, 0x01, thermalId);
    }

    private async Task<int> ReadPwmDutyCycleCoreAsync(
        byte channelNumber,
        CancellationToken cancellationToken)
    {
        var thermalId = RazerThermalAccessoryProtocol.PwmThermalId(channelNumber);
        var request = RazerThermalAccessoryProtocol.CreatePwmGetDutyCycle(0x01, thermalId);
        var response = await _client!.QueryAsync(
            3,
            0x0D,
            0x8D,
            request.AsMemory(RazerAccessoryProtocol.ArgumentsOffset, 2),
            candidate => RazerAccessoryProtocol.MatchesCommand(candidate, 0x0D, 0x8D),
            cancellationToken).ConfigureAwait(false);
        return RazerThermalAccessoryProtocol.ReadPwmDutyCycle(response, 0x01, thermalId);
    }

    private async Task<byte[]> QueryHanboAsync(
        byte[] request,
        byte commandClass,
        byte commandId,
        CancellationToken cancellationToken)
    {
        if (_elsa is null) throw new NotSupportedException("This is not an Elsa session.");
        var ack = commandClass is 0x14 or 0x18 or 0x22 or 0x26 or 0xC0;
        var response = await _elsa(request, ack, cancellationToken).ConfigureAwait(false);
        if (!RazerThermalAccessoryProtocol.MatchesHanbo(response, commandClass, commandId))
            throw new InvalidDataException("Elsa returned a different command.");
        if (ack) RazerThermalAccessoryProtocol.ValidateHanboAck(response);
        return response;
    }

    internal static bool IsElsaInterface(WindowsHidDiscovery.HidInterfaceDescriptor item) =>
        item.ProductId == RazerThermalAccessoryProtocol.HanboProductId &&
        item.OutputReportByteLength >= 65 && item.InputReportByteLength is 64 or 65;

    public ValueTask DisposeAsync() => _client?.DisposeAsync() ?? ValueTask.CompletedTask;

    private static bool IsExpected(Exception exception) =>
        exception is IOException or InvalidDataException or InvalidOperationException or
            NotSupportedException or TimeoutException or UnauthorizedAccessException or
            System.ComponentModel.Win32Exception or ArgumentException;
}
