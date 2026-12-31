using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.Windows.Devices;

public sealed record RazerBillieOledAdvancedState(
    byte? HomeScreenType,
    byte[]? HomeScreenParameter,
    byte[]? AnimationStates,
    byte[]? ImageStates,
    byte? DialActiveMode,
    byte[]? DialModeStates,
    IReadOnlyList<string> Errors);

public sealed partial class RazerValkyrieHeadsetService
{
    private byte[]? _lastBillieSystemInformation;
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

    internal Task SetOledBrightnessAsync(int value, CancellationToken cancellationToken = default)
    {
        EnsureBillieOledRange(value, 0, 100, "brightness");
        return WriteOledByteAsync(
            RazerBillieOledProtocol.GetBrightness,
            RazerBillieOledProtocol.SetBrightness,
            (byte)value,
            "OLED brightness",
            cancellationToken);
    }

    internal Task SetOledLanguageAsync(int value, CancellationToken cancellationToken = default)
    {
        EnsureBillieOledRange(value, 0, 5, "language");
        return WriteOledByteAsync(
            RazerBillieOledProtocol.GetLanguage,
            RazerBillieOledProtocol.SetLanguage,
            (byte)value,
            "OLED language",
            cancellationToken);
    }

    internal Task SetOledTimeToHomeAsync(int value, CancellationToken cancellationToken = default)
    {
        EnsureBillieOledChoice(value, "time to home");
        return WriteOledByteAsync(
            RazerBillieOledProtocol.GetTimeToHome,
            RazerBillieOledProtocol.SetTimeToHome,
            (byte)value,
            "OLED time to home",
            cancellationToken);
    }

    internal Task SetOledTimeToDimAsync(int value, CancellationToken cancellationToken = default)
    {
        EnsureBillieOledChoice(value, "time to dim");
        return WriteOledByteAsync(
            RazerBillieOledProtocol.GetTimeToDim,
            RazerBillieOledProtocol.SetTimeToDim,
            (byte)value,
            "OLED time to dim",
            cancellationToken);
    }

    internal async Task SetOledHomeScreenActiveItemAsync(
        int value,
        CancellationToken cancellationToken = default)
    {
        EnsureBillieOledRange(value, 0, 7, "home item");
        var target = (byte)value;
        var previous = RazerBillieOledProtocol.ReadByte(await QueryOledAsync(
            RazerBillieOledProtocol.GetHomeScreenActiveItem,
            [],
            "read OLED home item",
            cancellationToken).ConfigureAwait(false));
        if (previous == target) return;

        try
        {
            await QueryOledReportAsync(
                RazerBillieOledProtocol.SetHomeScreenActiveItem,
                RazerBillieOledProtocol.CreateSetHomeScreenActiveItem(target),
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
            await TryRestoreOledByteAsync(
                RazerBillieOledProtocol.SetHomeScreenActiveItem,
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
        EnsureBillieOledRange(mode, 0, 1, "screensaver mode");
        if (mode == 1) EnsureBillieOledRange(item, 0, 2, "screensaver item");
        var target = ((byte)mode, mode == 0 ? (byte)0 : (byte)item);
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

    private static void EnsureBillieOledChoice(int value, string label)
    {
        if (value is < 1 or > 4)
        {
            throw new ArgumentOutOfRangeException(
                nameof(value),
                value,
                $"Billie OLED {label} accepts the documented choices 1 through 4.");
        }
    }

    private static void EnsureBillieOledRange(int value, int minimum, int maximum, string label)
    {
        if (value < minimum || value > maximum)
        {
            throw new ArgumentOutOfRangeException(
                nameof(value),
                value,
                $"Billie OLED {label} accepts {minimum} through {maximum}.");
        }
    }

    internal async Task<RazerBillieOledAdvancedState> ReadOledAdvancedStateAsync(
        CancellationToken cancellationToken = default)
    {
        if (!SupportsOled)
            throw new NotSupportedException(
                $"Device {_productId:X4} does not expose the Billie OLED channel.");
        var errors = new List<string>();
        byte? homeType = null;
        byte[]? homeParameter = null;
        try
        {
            var data = await QueryOledAsync(
                RazerBillieOledProtocol.GetHomeScreenParameter,
                [],
                "read home screen parameter",
                cancellationToken).ConfigureAwait(false);
            if (data.Length == 0)
                throw new InvalidDataException("Billie OLED home parameter response is empty.");
            homeType = data[0];
            var expected = RazerOledProfileCodec.ExpectedHomeScreenParameterLength(data[0]);
            if (data.Length >= expected)
            {
                var canonical = data[..expected];
                RazerOledProfileCodec.ValidateHomeScreenParameter(canonical, billie: true);
                homeParameter = canonical;
            }
            else
            {
                errors.Add(
                    $"home parameter: the device returned only {data.Length} byte(s) for " +
                    $"home-screen type {data[0]}; {expected} bytes are required.");
            }
        }
        catch (Exception exception) when (IsExpected(exception) || exception is ArgumentException)
        {
            errors.Add($"home parameter: {exception.Message}");
        }

        var animation = await TryReadOledBytesAsync(
            RazerBillieOledProtocol.GetHomeScreenAnimationState,
            RazerBillieOledProtocol.AnimationSlotCount,
            "animation state", errors, cancellationToken).ConfigureAwait(false);
        var images = await TryReadOledBytesAsync(
            RazerBillieOledProtocol.GetHomeScreenImageState,
            RazerBillieOledProtocol.ImageSlotCount,
            "image state", errors, cancellationToken).ConfigureAwait(false);

        byte? dialMode = null;
        try
        {
            var data = await QueryOledAsync(
                RazerBillieOledProtocol.GetCommandDialActiveMode,
                [],
                "read command dial active mode",
                cancellationToken).ConfigureAwait(false);
            dialMode = RazerBillieOledProtocol.ReadByte(data);
            ValidateBillieDialMode(dialMode.Value);
        }
        catch (Exception exception) when (
            IsExpected(exception) || exception is ArgumentOutOfRangeException)
        {
            dialMode = null;
            errors.Add($"command dial active mode: {exception.Message}");
        }

        byte[]? dialStates = null;
        try
        {
            dialStates = RazerBillieOledProtocol.ReadExact(
                await QueryOledAsync(
                    RazerBillieOledProtocol.GetCommandDialModeState,
                    [],
                    "read command dial mode state",
                    cancellationToken).ConfigureAwait(false),
                RazerBillieOledProtocol.DialModeStateCount);
            if (dialStates.Any(value => value > 1))
                throw new InvalidDataException(
                    "Billie OLED command dial mode state contains a non-boolean flag.");
        }
        catch (Exception exception) when (IsExpected(exception))
        {
            dialStates = null;
            errors.Add($"command dial mode state: {exception.Message}");
        }

        return new RazerBillieOledAdvancedState(
            homeType, homeParameter, animation, images, dialMode, dialStates, errors);
    }

    internal async Task SetOledHomeScreenParameterAsync(
        ReadOnlyMemory<byte> payload,
        CancellationToken cancellationToken = default)
    {
        EnsureSupportsOled();
        var target = payload.ToArray();
        RazerOledProfileCodec.ValidateHomeScreenParameter(target, billie: true);
        var previous = await ReadCompleteBillieHomeParameterAsync(cancellationToken)
            .ConfigureAwait(false);
        if (previous.AsSpan().SequenceEqual(target))
            return;
        try
        {
            await QueryOledAsync(
                RazerBillieOledProtocol.SetHomeScreenParameter,
                target,
                "set home screen parameter",
                cancellationToken).ConfigureAwait(false);
            var actual = await ReadCompleteBillieHomeParameterAsync(cancellationToken)
                .ConfigureAwait(false);
            if (!actual.AsSpan().SequenceEqual(target))
                throw new InvalidOperationException(
                    "Billie OLED home screen parameter readback did not match the requested layout.");
        }
        catch
        {
            await TryRestoreOledPayloadAsync(
                RazerBillieOledProtocol.SetHomeScreenParameter,
                previous,
                "restore home screen parameter").ConfigureAwait(false);
            throw;
        }
    }

    internal Task SetOledAnimationStatesAsync(
        ReadOnlyMemory<byte> states,
        CancellationToken cancellationToken = default) =>
        WriteBillieOledStatesAsync(
            RazerBillieOledProtocol.GetHomeScreenAnimationState,
            RazerBillieOledProtocol.SetHomeScreenAnimationState,
            states,
            RazerBillieOledProtocol.AnimationSlotCount,
            "animation state",
            cancellationToken);

    internal Task SetOledImageStatesAsync(
        ReadOnlyMemory<byte> states,
        CancellationToken cancellationToken = default) =>
        WriteBillieOledStatesAsync(
            RazerBillieOledProtocol.GetHomeScreenImageState,
            RazerBillieOledProtocol.SetHomeScreenImageState,
            states,
            RazerBillieOledProtocol.ImageSlotCount,
            "image state",
            cancellationToken);

    internal Task SetOledCommandDialActiveModeAsync(
        int mode,
        CancellationToken cancellationToken = default)
    {
        EnsureSupportsOled();
        ValidateBillieDialMode(mode);
        return WriteOledByteAsync(
            RazerBillieOledProtocol.GetCommandDialActiveMode,
            RazerBillieOledProtocol.SetCommandDialActiveMode,
            (byte)mode,
            "command dial active mode",
            cancellationToken);
    }

    internal async Task SetOledCommandDialModeStateAsync(
        ReadOnlyMemory<byte> states,
        CancellationToken cancellationToken = default)
    {
        EnsureSupportsOled();
        if (states.Length != RazerBillieOledProtocol.DialModeStateCount)
            throw new ArgumentException("Billie OLED command dial state requires 9 bytes.",
                nameof(states));
        if (states.Span.ToArray().Any(value => value > 1))
            throw new ArgumentOutOfRangeException(nameof(states),
                "Billie OLED command dial state flags must be 0 or 1.");
        var previous = RazerBillieOledProtocol.ReadExact(
            await QueryOledAsync(
                RazerBillieOledProtocol.GetCommandDialModeState,
                [],
                "read command dial mode state",
                cancellationToken).ConfigureAwait(false),
            RazerBillieOledProtocol.DialModeStateCount);
        var target = states.ToArray();
        if (previous.AsSpan().SequenceEqual(target)) return;
        try
        {
            await QueryOledAsync(
                RazerBillieOledProtocol.SetCommandDialModeState,
                target,
                "set command dial mode state",
                cancellationToken).ConfigureAwait(false);
            var actual = RazerBillieOledProtocol.ReadExact(
                await QueryOledAsync(
                    RazerBillieOledProtocol.GetCommandDialModeState,
                    [],
                    "read back command dial mode state",
                    cancellationToken).ConfigureAwait(false),
                RazerBillieOledProtocol.DialModeStateCount);
            if (!actual.AsSpan().SequenceEqual(target))
                throw new InvalidOperationException(
                    "Billie OLED command dial mode state readback did not match.");
        }
        catch
        {
            await TryRestoreOledPayloadAsync(
                RazerBillieOledProtocol.SetCommandDialModeState,
                previous,
                "restore command dial mode state").ConfigureAwait(false);
            throw;
        }
    }

    internal async Task SetOledSystemInformationAsync(
        ReadOnlyMemory<byte> payload,
        CancellationToken cancellationToken = default)
    {
        EnsureSupportsOled();
        var target = payload.ToArray();
        RazerOledProfileCodec.ValidateSystemInformationPayload(target);
        try
        {
            var data = await QueryOledAsync(
                RazerBillieOledProtocol.UpdateSystemInformation,
                target,
                "update system information",
                cancellationToken).ConfigureAwait(false);
            RazerOledProfileCodec.ValidateSystemInformationReadback(data, target);
            _lastBillieSystemInformation = target;
        }
        catch
        {
            if (_lastBillieSystemInformation is { Length: 40 } previous)
            {
                await TryRestoreOledPayloadAsync(
                    RazerBillieOledProtocol.UpdateSystemInformation,
                    previous,
                    "restore system information").ConfigureAwait(false);
            }
            throw;
        }
    }

    private async Task<byte[]?> TryReadOledBytesAsync(
        byte command,
        int length,
        string label,
        List<string> errors,
        CancellationToken cancellationToken)
    {
        try
        {
            var bytes = RazerBillieOledProtocol.ReadExact(
                await QueryOledAsync(command, [], $"read {label}", cancellationToken)
                    .ConfigureAwait(false),
                length);
            if (bytes.Any(value => value > 1))
                throw new InvalidDataException(
                    $"Billie OLED {label} contains a non-boolean flag.");
            return bytes;
        }
        catch (Exception exception) when (IsExpected(exception))
        {
            errors.Add($"{label}: {exception.Message}");
            return null;
        }
    }

    private async Task WriteBillieOledStatesAsync(
        byte getCommand,
        byte setCommand,
        ReadOnlyMemory<byte> states,
        int length,
        string label,
        CancellationToken cancellationToken)
    {
        EnsureSupportsOled();
        if (states.Length != length)
            throw new ArgumentException($"Billie OLED {label} requires {length} bytes.",
                nameof(states));
        if (states.Span.ToArray().Any(value => value > 1))
            throw new ArgumentOutOfRangeException(nameof(states),
                $"Billie OLED {label} flags must be 0 or 1.");
        var previous = RazerBillieOledProtocol.ReadExact(
            await QueryOledAsync(getCommand, [], $"read {label}", cancellationToken)
                .ConfigureAwait(false),
            length);
        var target = states.ToArray();
        if (previous.AsSpan().SequenceEqual(target)) return;
        try
        {
            await QueryOledAsync(setCommand, target, $"set {label}", cancellationToken)
                .ConfigureAwait(false);
            var actual = RazerBillieOledProtocol.ReadExact(
                await QueryOledAsync(getCommand, [], $"read back {label}", cancellationToken)
                    .ConfigureAwait(false),
                length);
            if (!actual.AsSpan().SequenceEqual(target))
                throw new InvalidOperationException(
                    $"Billie OLED {label} readback did not match.");
        }
        catch
        {
            await TryRestoreOledPayloadAsync(
                setCommand, previous, $"restore {label}").ConfigureAwait(false);
            throw;
        }
    }

    private async Task TryRestoreOledPayloadAsync(
        byte command,
        byte[] payload,
        string label)
    {
        try
        {
            await QueryOledAsync(command, payload, label, CancellationToken.None)
                .ConfigureAwait(false);
        }
        catch (Exception exception) when (IsExpected(exception))
        {
            _diagnostic?.Invoke($"{_profile} {label} failed: {exception.Message}");
        }
    }

    private void EnsureSupportsOled()
    {
        if (!SupportsOled)
            throw new NotSupportedException(
                $"Device {_productId:X4} does not expose the Billie OLED channel.");
    }

    private static void ValidateBillieDialMode(int mode)
    {
        if (mode != 0 && mode is not (>= 16 and <= 23))
            throw new ArgumentOutOfRangeException(
                nameof(mode), mode, "Unknown Billie OLED command dial mode.");
    }

    private async Task<byte[]> ReadCompleteBillieHomeParameterAsync(
        CancellationToken cancellationToken)
    {
        var data = await QueryOledAsync(
            RazerBillieOledProtocol.GetHomeScreenParameter,
            [],
            "read home screen parameter",
            cancellationToken).ConfigureAwait(false);
        if (data.Length == 0)
            throw new InvalidDataException("Billie OLED home parameter response is empty.");
        var expected = RazerOledProfileCodec.ExpectedHomeScreenParameterLength(data[0]);
        if (data.Length < expected)
            throw new InvalidDataException(
                $"Billie returned only {data.Length} byte(s) for home screen type {data[0]}; " +
                $"the complete {expected}-byte layout is required to preserve rollback state.");
        var canonical = data[..expected];
        RazerOledProfileCodec.ValidateHomeScreenParameter(canonical, billie: true);
        return canonical;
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
        return await QueryOledReportAsync(command, report, label, cancellationToken)
            .ConfigureAwait(false);
    }

    private async Task<byte[]> QueryOledReportAsync(
        byte command,
        byte[] report,
        string label,
        CancellationToken cancellationToken)
    {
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
            !RazerBillieHapticsProtocol.IsAcknowledged(data))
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
