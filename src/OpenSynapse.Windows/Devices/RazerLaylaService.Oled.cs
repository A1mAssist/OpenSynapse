using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.Windows.Devices;

public sealed record RazerLaylaOledState(
    int? Brightness,
    int? RollerDirection,
    int? LowBatteryPercent,
    int? Language,
    int? TimeToHome,
    int? ScreensaverMode,
    int? ScreensaverItem,
    IReadOnlyList<string> Errors,
    IReadOnlySet<byte> UnsupportedCommands);

public sealed partial class RazerLaylaService
{
    public async Task<RazerLaylaOledState> ReadOledStateAsync(
        CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(_disposed != 0, this);
            var errors = new List<string>();
            var unsupported = new HashSet<byte>();

            async Task<byte?> ReadByteAsync(byte command)
            {
                try
                {
                    var response = await SendRawAsync(
                        RazerLaylaOledProtocol.CommandClass, command, [], 0, cancellationToken)
                        .ConfigureAwait(false);
                    if (response.IsUnsupported)
                    {
                        unsupported.Add(command);
                        return null;
                    }
                    if (!response.IsSuccess)
                    {
                        throw new InvalidOperationException(
                            $"Layla OLED {command:X2}: status {response.Status}.");
                    }

                    return RazerLaylaOledProtocol.ReadByte(response, command);
                }
                catch (Exception exception) when (
                    exception is IOException or InvalidOperationException or InvalidDataException)
                {
                    errors.Add(exception.Message);
                    return null;
                }
            }

            var brightness = await ReadByteAsync(RazerLaylaOledProtocol.GetBrightness)
                .ConfigureAwait(false);
            var roller = await ReadByteAsync(RazerLaylaOledProtocol.GetRollerDirection)
                .ConfigureAwait(false);
            var lowBattery = await ReadByteAsync(RazerLaylaOledProtocol.GetLowBatteryPercent)
                .ConfigureAwait(false);
            var language = await ReadByteAsync(RazerLaylaOledProtocol.GetLanguage)
                .ConfigureAwait(false);
            var timeToHome = await ReadByteAsync(RazerLaylaOledProtocol.GetTimeToHome)
                .ConfigureAwait(false);

            int? screensaverMode = null;
            int? screensaverItem = null;
            try
            {
                var response = await SendRawAsync(
                    RazerLaylaOledProtocol.CommandClass,
                    RazerLaylaOledProtocol.GetScreensaver,
                    [],
                    0,
                    cancellationToken).ConfigureAwait(false);
                if (response.IsUnsupported)
                {
                    unsupported.Add(RazerLaylaOledProtocol.GetScreensaver);
                }
                else if (!response.IsSuccess)
                {
                    throw new InvalidOperationException(
                        $"Layla OLED screensaver: status {response.Status}.");
                }
                else
                {
                    var (mode, item) = RazerLaylaOledProtocol.ReadScreensaver(response);
                    screensaverMode = mode;
                    screensaverItem = item;
                }
            }
            catch (Exception exception) when (
                exception is IOException or InvalidOperationException or InvalidDataException)
            {
                errors.Add(exception.Message);
            }

            return new RazerLaylaOledState(
                brightness,
                roller,
                lowBattery,
                language,
                timeToHome,
                screensaverMode,
                screensaverItem,
                errors,
                unsupported);
        }
        finally
        {
            _gate.Release();
        }
    }

    public Task SetOledBrightnessAsync(int value, CancellationToken cancellationToken = default) =>
        SetOledByteAsync(
            RazerLaylaOledProtocol.SetBrightness,
            RazerLaylaOledProtocol.GetBrightness,
            (byte)Math.Clamp(value, 0, RazerLaylaOledProtocol.MaxBrightness),
            "brightness",
            cancellationToken);

    public Task SetOledRollerDirectionAsync(int value, CancellationToken cancellationToken = default) =>
        SetOledByteAsync(
            RazerLaylaOledProtocol.SetRollerDirection,
            RazerLaylaOledProtocol.GetRollerDirection,
            (byte)Math.Clamp(value, 0, 1),
            "roller direction",
            cancellationToken);

    public Task SetOledLowBatteryPercentAsync(int value, CancellationToken cancellationToken = default) =>
        SetOledByteAsync(
            RazerLaylaOledProtocol.SetLowBatteryPercent,
            RazerLaylaOledProtocol.GetLowBatteryPercent,
            (byte)Math.Clamp(value, 0, RazerLaylaOledProtocol.MaxLowBatteryPercent),
            "low battery",
            cancellationToken);

    public Task SetOledLanguageAsync(int value, CancellationToken cancellationToken = default) =>
        SetOledByteAsync(
            RazerLaylaOledProtocol.SetLanguage,
            RazerLaylaOledProtocol.GetLanguage,
            (byte)Math.Clamp(value, 0, 5),
            "language",
            cancellationToken);

    public Task SetOledTimeToHomeAsync(int value, CancellationToken cancellationToken = default) =>
        SetOledByteAsync(
            RazerLaylaOledProtocol.SetTimeToHome,
            RazerLaylaOledProtocol.GetTimeToHome,
            (byte)Math.Clamp(value, 0, RazerLaylaOledProtocol.MaxTimeToHomeIndex),
            "time to home",
            cancellationToken);

    public async Task SetOledScreensaverAsync(
        int mode,
        int item,
        CancellationToken cancellationToken = default)
    {
        var value = new[]
        {
            (byte)Math.Clamp(mode, 0, 1),
            (byte)Math.Clamp(item, 0, RazerLaylaOledProtocol.ScreensaverItemCount - 1),
        };
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(_disposed != 0, this);
            var response = await SendRawAsync(
                RazerLaylaOledProtocol.CommandClass,
                RazerLaylaOledProtocol.SetScreensaver,
                value,
                0,
                cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccess)
            {
                throw new InvalidOperationException(
                    $"Layla OLED screensaver: status {response.Status}.");
            }

            var check = await SendRawAsync(
                RazerLaylaOledProtocol.CommandClass,
                RazerLaylaOledProtocol.GetScreensaver,
                [],
                0,
                cancellationToken).ConfigureAwait(false);
            if (check.IsUnsupported)
            {
                throw new NotSupportedException("The Control Pod does not expose the screensaver setting.");
            }
            if (!check.IsSuccess)
            {
                throw new InvalidOperationException(
                    $"Layla OLED screensaver readback: status {check.Status}.");
            }

            var (actualMode, actualItem) = RazerLaylaOledProtocol.ReadScreensaver(check);
            if (actualMode != value[0] || actualItem != value[1])
            {
                throw new InvalidOperationException(
                    $"Layla OLED screensaver readback was {actualMode}/{actualItem}, " +
                    $"expected {value[0]}/{value[1]}.");
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task SetOledByteAsync(
        byte setCommand,
        byte getCommand,
        byte value,
        string label,
        CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(_disposed != 0, this);
            var response = await SendRawAsync(
                RazerLaylaOledProtocol.CommandClass,
                setCommand,
                [value],
                0,
                cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccess)
            {
                throw new InvalidOperationException(
                    $"Layla OLED {label}: status {response.Status}.");
            }

            var check = await SendRawAsync(
                RazerLaylaOledProtocol.CommandClass,
                getCommand,
                [],
                0,
                cancellationToken).ConfigureAwait(false);
            if (check.IsUnsupported)
            {
                throw new NotSupportedException($"The Control Pod does not expose the {label} setting.");
            }
            if (!check.IsSuccess)
            {
                throw new InvalidOperationException(
                    $"Layla OLED {label} readback: status {check.Status}.");
            }

            var actual = RazerLaylaOledProtocol.ReadByte(check, getCommand);
            if (actual != value)
            {
                throw new InvalidOperationException(
                    $"Layla OLED {label} readback was {actual}, expected {value}.");
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    private Task<RazerBleResponse> SendRawAsync(
        byte commandClass,
        byte command,
        byte[] payload,
        byte profileId,
        CancellationToken cancellationToken) =>
        _session.SendAsync(
            id => RazerLaylaProtocol.CreateFrame(id, commandClass, command, profileId, payload),
            $"Layla {commandClass:X2}:{command:X2}",
            cancellationToken);
}
