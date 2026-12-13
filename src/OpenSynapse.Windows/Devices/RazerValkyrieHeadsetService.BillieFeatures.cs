using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.Windows.Devices;

public sealed partial class RazerValkyrieHeadsetService
{
    public bool SupportsBillieHaptics => _productId is 0x0567 or 0x0568;

    internal bool SupportsOled => _productId is 0x0567 or 0x0568;

    public async Task<RazerHapticsControlState> ReadHapticsAsync(
        CancellationToken cancellationToken = default)
    {
        if (!SupportsBillieHaptics)
        {
            throw new NotSupportedException(
                $"Device {_productId:X4} does not expose the Billie haptics command.");
        }

        var data = await QueryHapticsAsync(
            RazerBillieHapticsProtocol.GetIntensityCommand[0],
            RazerBillieHapticsProtocol.CreateGetIntensity(_direction != 0),
            "haptics intensity",
            cancellationToken).ConfigureAwait(false);
        return RazerBillieHapticsProtocol.ReadIntensity(data);
    }

    public async Task SetHapticsAsync(
        bool enabled,
        ushort strength,
        CancellationToken cancellationToken = default)
    {
        if (!SupportsBillieHaptics)
        {
            throw new NotSupportedException(
                $"Device {_productId:X4} does not expose the Billie haptics command.");
        }

        var previous = await ReadHapticsAsync(cancellationToken).ConfigureAwait(false);
        var value = (byte)Math.Clamp((int)strength, 0, 100);
        var target = new RazerHapticsControlState(enabled, value);
        if (previous == target) return;

        try
        {
            await QueryHapticsAsync(
                RazerBillieHapticsProtocol.SetIntensityCommand[0],
                RazerBillieHapticsProtocol.CreateSetIntensity(enabled, value, _direction != 0),
                "set haptics intensity",
                cancellationToken).ConfigureAwait(false);

            for (var attempt = 0; attempt < 3; attempt++)
            {
                var actual = await ReadHapticsAsync(cancellationToken).ConfigureAwait(false);
                if (actual == target) return;
                if (attempt < 2)
                {
                    await Task.Delay(120, cancellationToken).ConfigureAwait(false);
                }
            }

            throw new InvalidOperationException(
                "Haptics readback did not match the requested value.");
        }
        catch
        {
            await TryRestoreHapticsAsync(previous).ConfigureAwait(false);
            throw;
        }
    }

    internal async Task<RazerControlPodState> ReadOledStateAsync(
        CancellationToken cancellationToken = default)
    {
        if (!SupportsOled)
        {
            throw new NotSupportedException(
                $"Device {_productId:X4} does not expose the Billie OLED channel.");
        }

        var errors = new List<string>();
        var brightness = await TryReadOledByteAsync(
            RazerBillieOledProtocol.GetBrightness,
            "OLED brightness",
            errors,
            cancellationToken).ConfigureAwait(false);
        var language = await TryReadOledByteAsync(
            RazerBillieOledProtocol.GetLanguage,
            "OLED language",
            errors,
            cancellationToken).ConfigureAwait(false);
        var timeToHome = await TryReadOledByteAsync(
            RazerBillieOledProtocol.GetTimeToHome,
            "OLED time to home",
            errors,
            cancellationToken).ConfigureAwait(false);
        var timeToDim = await TryReadOledByteAsync(
            RazerBillieOledProtocol.GetTimeToDim,
            "OLED time to dim",
            errors,
            cancellationToken).ConfigureAwait(false);
        var homeItem = await TryReadOledByteAsync(
            RazerBillieOledProtocol.GetHomeScreenActiveItem,
            "OLED home item",
            errors,
            cancellationToken).ConfigureAwait(false);
        var screensaver = await TryReadOledPairAsync(
            RazerBillieOledProtocol.GetScreensaver,
            "OLED screensaver",
            errors,
            cancellationToken).ConfigureAwait(false);

        return new RazerControlPodState(
            brightness,
            null,
            null,
            language,
            timeToHome,
            timeToDim,
            homeItem,
            screensaver,
            errors.Count == 0 ? null : string.Join("; ", errors));
    }

    internal Task SetOledBrightnessAsync(int value, CancellationToken cancellationToken = default) =>
        WriteOledByteAsync(
            RazerBillieOledProtocol.GetBrightness,
            RazerBillieOledProtocol.SetBrightness,
            (byte)Math.Clamp(value, 0, 100),
            "OLED brightness",
            cancellationToken);

    internal Task SetOledLanguageAsync(int value, CancellationToken cancellationToken = default) =>
        WriteOledByteAsync(
            RazerBillieOledProtocol.GetLanguage,
            RazerBillieOledProtocol.SetLanguage,
            (byte)Math.Clamp(value, 0, 255),
            "OLED language",
            cancellationToken);

    internal Task SetOledTimeToHomeAsync(int value, CancellationToken cancellationToken = default) =>
        WriteOledByteAsync(
            RazerBillieOledProtocol.GetTimeToHome,
            RazerBillieOledProtocol.SetTimeToHome,
            (byte)Math.Clamp(value, 0, 255),
            "OLED time to home",
            cancellationToken);

    internal Task SetOledTimeToDimAsync(int value, CancellationToken cancellationToken = default) =>
        WriteOledByteAsync(
            RazerBillieOledProtocol.GetTimeToDim,
            RazerBillieOledProtocol.SetTimeToDim,
            (byte)Math.Clamp(value, 0, 255),
            "OLED time to dim",
            cancellationToken);

    internal async Task SetOledHomeScreenActiveItemAsync(
        int value,
        CancellationToken cancellationToken = default)
    {
        var target = (byte)Math.Clamp(value, 0, 255);
        var previous = RazerBillieOledProtocol.ReadByte(await QueryOledAsync(
            RazerBillieOledProtocol.GetHomeScreenActiveItem,
            [],
            "read OLED home item",
            cancellationToken).ConfigureAwait(false));
        if (previous == target) return;

        try
        {
            await QueryOledAsync(
                RazerBillieOledProtocol.SetHomeScreenActiveItem,
                [target, target],
                "set OLED home item",
                cancellationToken).ConfigureAwait(false);
            for (var attempt = 0; attempt < 3; attempt++)
            {
                var actual = RazerBillieOledProtocol.ReadByte(await QueryOledAsync(
                    RazerBillieOledProtocol.GetHomeScreenActiveItem,
                    [],
                    "read back OLED home item",
                    cancellationToken).ConfigureAwait(false));
                if (actual == target) return;
                if (attempt < 2) await Task.Delay(120, cancellationToken).ConfigureAwait(false);
            }

            throw new InvalidOperationException(
                "OLED home item readback did not match the requested value.");
        }
        catch
        {
            await TryRestoreOledPairAsync(
                RazerBillieOledProtocol.SetHomeScreenActiveItem,
                previous,
                previous,
                "restore OLED home item").ConfigureAwait(false);
            throw;
        }
    }

    internal async Task SetOledScreensaverAsync(
        int mode,
        int item,
        CancellationToken cancellationToken = default)
    {
        var target = ((byte)Math.Clamp(mode, 0, 255), (byte)Math.Clamp(item, 0, 255));
        var previous = RazerBillieOledProtocol.ReadPair(await QueryOledAsync(
            RazerBillieOledProtocol.GetScreensaver,
            [],
            "read OLED screensaver",
            cancellationToken).ConfigureAwait(false));
        if (previous == target) return;

        try
        {
            await QueryOledAsync(
                RazerBillieOledProtocol.SetScreensaver,
                [target.Item1, target.Item2],
                "set OLED screensaver",
                cancellationToken).ConfigureAwait(false);
            for (var attempt = 0; attempt < 3; attempt++)
            {
                var actual = RazerBillieOledProtocol.ReadPair(await QueryOledAsync(
                    RazerBillieOledProtocol.GetScreensaver,
                    [],
                    "read back OLED screensaver",
                    cancellationToken).ConfigureAwait(false));
                if (actual == target) return;
                if (attempt < 2) await Task.Delay(120, cancellationToken).ConfigureAwait(false);
            }

            throw new InvalidOperationException(
                "OLED screensaver readback did not match the requested value.");
        }
        catch
        {
            await TryRestoreOledPairAsync(
                RazerBillieOledProtocol.SetScreensaver,
                previous.Item1,
                previous.Item2,
                "restore OLED screensaver").ConfigureAwait(false);
            throw;
        }
    }

    internal Task SetOledRollerDirectionAsync(
        int value,
        CancellationToken cancellationToken = default) =>
        throw new NotSupportedException(
            $"Device {_productId:X4} does not expose a verified OLED roller command.");

    internal Task SetOledLowBatteryPercentAsync(
        int value,
        CancellationToken cancellationToken = default) =>
        throw new NotSupportedException(
            $"Device {_productId:X4} does not expose a verified OLED low-battery command.");

    private async Task<byte?> TryReadOledByteAsync(
        byte command,
        string label,
        List<string> errors,
        CancellationToken cancellationToken)
    {
        try
        {
            return RazerBillieOledProtocol.ReadByte(await QueryOledAsync(
                command, [], $"read {label}", cancellationToken).ConfigureAwait(false));
        }
        catch (Exception exception) when (IsExpected(exception))
        {
            errors.Add($"{label}: {exception.Message}");
            return null;
        }
    }

    private async Task<RazerControlPodScreensaver?> TryReadOledPairAsync(
        byte command,
        string label,
        List<string> errors,
        CancellationToken cancellationToken)
    {
        try
        {
            var pair = RazerBillieOledProtocol.ReadPair(await QueryOledAsync(
                command, [], $"read {label}", cancellationToken).ConfigureAwait(false));
            return new RazerControlPodScreensaver(pair.Mode, pair.Item);
        }
        catch (Exception exception) when (IsExpected(exception))
        {
            errors.Add($"{label}: {exception.Message}");
            return null;
        }
    }

    private async Task WriteOledByteAsync(
        byte getCommand,
        byte setCommand,
        byte value,
        string label,
        CancellationToken cancellationToken)
    {
        var previous = RazerBillieOledProtocol.ReadByte(await QueryOledAsync(
            getCommand, [], $"read {label}", cancellationToken).ConfigureAwait(false));
        if (previous == value) return;

        try
        {
            await QueryOledAsync(
                setCommand, [value], $"set {label}", cancellationToken).ConfigureAwait(false);
            for (var attempt = 0; attempt < 3; attempt++)
            {
                var actual = RazerBillieOledProtocol.ReadByte(await QueryOledAsync(
                    getCommand, [], $"read back {label}", cancellationToken).ConfigureAwait(false));
                if (actual == value) return;
                if (attempt < 2) await Task.Delay(120, cancellationToken).ConfigureAwait(false);
            }

            throw new InvalidOperationException(
                $"{label} readback did not match the requested value.");
        }
        catch
        {
            await TryRestoreOledByteAsync(setCommand, previous, label).ConfigureAwait(false);
            throw;
        }
    }

    private async Task TryRestoreOledByteAsync(
        byte setCommand,
        byte previous,
        string label)
    {
        try
        {
            await QueryOledAsync(
                setCommand,
                [previous],
                $"restore {label}",
                CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception exception) when (IsExpected(exception))
        {
            _diagnostic?.Invoke($"{_profile} restore {label} failed: {exception.Message}");
        }
    }

    private async Task TryRestoreOledPairAsync(
        byte setCommand,
        byte first,
        byte second,
        string label)
    {
        try
        {
            await QueryOledAsync(
                setCommand,
                [first, second],
                label,
                CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception exception) when (IsExpected(exception))
        {
            _diagnostic?.Invoke($"{_profile} {label} failed: {exception.Message}");
        }
    }

    private async Task<byte[]> QueryOledAsync(
        byte command,
        byte[] payload,
        string label,
        CancellationToken cancellationToken)
    {
        var report = payload.Length == 0
            ? RazerBillieOledProtocol.CreateGet(command)
            : RazerBillieOledProtocol.CreateSet(command, payload);
        _diagnostic?.Invoke($"{_profile} OLED {label}: command=0x{command:X2}");
        var response = await _transport.QueryAsync(
            report,
            candidate => RazerBillieOledProtocol.TryRead(
                candidate, command, out _, out _),
            cancellationToken).ConfigureAwait(false);
        if (response is null)
        {
            throw new IOException($"Billie OLED {label} returned no matching response.");
        }

        if (!RazerBillieOledProtocol.TryRead(
                response, command, out var status, out var data))
        {
            throw new InvalidDataException(
                $"Billie OLED {label} response did not match the request.");
        }

        if (status != RazerValkyrieHeadsetProtocol.StatusOk)
        {
            throw new InvalidDataException(
                $"Billie OLED {label} failed with status {status}.");
        }

        return data;
    }

    private async Task<byte[]> QueryHapticsAsync(
        byte expectedCommand,
        byte[] report,
        string label,
        CancellationToken cancellationToken)
    {
        _diagnostic?.Invoke($"{_profile} haptics {label}: command=0x{expectedCommand:X2}");
        var response = await _transport.QueryAsync(
            report,
            candidate => RazerBillieHapticsProtocol.TryRead(
                candidate, expectedCommand, out _, out _),
            cancellationToken).ConfigureAwait(false);
        if (response is null)
        {
            throw new IOException($"Billie haptics {label} returned no matching response.");
        }

        if (!RazerBillieHapticsProtocol.TryRead(
                response, expectedCommand, out var status, out var data))
        {
            throw new InvalidDataException(
                $"Billie haptics {label} response did not match the request.");
        }

        if (status != RazerValkyrieHeadsetProtocol.StatusOk ||
            data.Length < 2 ||
            data[1] != 1)
        {
            throw new InvalidDataException(
                $"Billie haptics {label} failed with status {status}.");
        }

        return data;
    }

    private async Task TryRestoreHapticsAsync(RazerHapticsControlState previous)
    {
        try
        {
            await QueryHapticsAsync(
                RazerBillieHapticsProtocol.SetIntensityCommand[0],
                RazerBillieHapticsProtocol.CreateSetIntensity(
                    previous.Enabled,
                    (byte)Math.Min(previous.Strength, (ushort)byte.MaxValue),
                    _direction != 0),
                "restore haptics intensity",
                CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception exception) when (IsExpected(exception))
        {
            _diagnostic?.Invoke($"{_profile} restore haptics failed: {exception.Message}");
        }
    }
}
