using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.Windows.Devices;

public sealed record RazerKeyboardOledState(
    byte? Brightness,
    byte? Language,
    byte? TimeToHome,
    byte? TimeToDim,
    RazerOledScreensaverOption? Screensaver,
    byte? HomeScreenActiveItem,
    byte? LowBatteryPercentage,
    byte[]? AnimationStates,
    byte[]? ImageStates,
    byte? HomeScreenType,
    byte[]? HomeScreenParameter,
    IReadOnlyList<string> Errors);

public sealed partial class RazerKeyboardService
{
    private byte[]? _lastOledSystemInformation;

    // 02B4 is the wireless identity admitted by SelectCandidates. 02B5 is the BLE
    // identity and does not expose this protocol-25 OLED channel.
    public bool SupportsOledConfiguration =>
        _productId == 0x02B3 && _requestedProductId is 0x02B3 or 0x02B4;

    public async Task<RazerKeyboardOledState> ReadOledStateAsync(
        CancellationToken cancellationToken = default)
    {
        RequireOled();
        var errors = new List<string>();
        var brightness = await TryReadOledAsync(
            RazerOledProtocol.CreateGetBrightnessRequest, RazerOledProtocol.ReadBrightness,
            "brightness", errors, cancellationToken).ConfigureAwait(false);
        var language = await TryReadOledAsync(
            RazerOledProtocol.CreateGetLanguageRequest, RazerOledProtocol.ReadLanguage,
            "language", errors, cancellationToken).ConfigureAwait(false);
        var timeToHome = await TryReadOledAsync(
            RazerOledProtocol.CreateGetTimeToHomeRequest, RazerOledProtocol.ReadTimeToHome,
            "time to home", errors, cancellationToken).ConfigureAwait(false);
        var timeToDim = await TryReadOledAsync(
            RazerOledProtocol.CreateGetTimeToDimRequest, RazerOledProtocol.ReadTimeToDim,
            "time to dim", errors, cancellationToken).ConfigureAwait(false);
        var lowBattery = await TryReadOledAsync(
            RazerOledProtocol.CreateGetLowBatteryWarningPercentageRequest,
            RazerOledProtocol.ReadLowBatteryWarningPercentage,
            "low battery", errors, cancellationToken).ConfigureAwait(false);
        RazerOledScreensaverOption? screensaver = null;
        try
        {
            var response = await QueryOledAsync(
                RazerOledProtocol.CreateGetScreensaverOptionRequest(NextTransactionId()),
                "read screensaver", cancellationToken).ConfigureAwait(false);
            screensaver = RazerOledProtocol.ReadScreensaverOption(response);
        }
        catch (Exception exception) when (IsExpected(exception))
        {
            errors.Add($"screensaver: {exception.Message}");
        }

        byte? homeItem = null;
        try
        {
            var response = await QueryOledAsync(
                RazerOledProtocol.CreateGetHomeScreenActiveItemRequest(NextTransactionId()),
                "read home screen active item", cancellationToken).ConfigureAwait(false);
            homeItem = RazerOledProtocol.ReadHomeScreenActiveItem(response);
        }
        catch (Exception exception) when (IsExpected(exception))
        {
            errors.Add($"home item: {exception.Message}");
        }

        byte[]? animation = null;
        try
        {
            animation = RazerOledProtocol.ReadHomeScreenAnimationState(
                await QueryOledAsync(
                    RazerOledProtocol.CreateGetHomeScreenAnimationStateRequest(NextTransactionId()),
                    "read animation state", cancellationToken).ConfigureAwait(false));
        }
        catch (Exception exception) when (IsExpected(exception))
        {
            errors.Add($"animation state: {exception.Message}");
        }

        byte[]? images = null;
        try
        {
            images = RazerOledProtocol.ReadHomeScreenImageState(
                await QueryOledAsync(
                    RazerOledProtocol.CreateGetHomeScreenImageStateRequest(NextTransactionId()),
                    "read image state", cancellationToken).ConfigureAwait(false));
        }
        catch (Exception exception) when (IsExpected(exception))
        {
            errors.Add($"image state: {exception.Message}");
        }

        byte[]? homeParameter = null;
        if (homeItem is { } activeHomeType && activeHomeType <= 7)
        {
            try
            {
                homeParameter = await ReadCompleteHomeScreenParameterAsync(
                    activeHomeType, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception exception) when (IsExpected(exception) || exception is ArgumentException)
            {
                errors.Add($"home parameter: {exception.Message}");
            }
        }
        else if (homeItem is byte invalidHomeType)
        {
            errors.Add(
                $"home parameter: active home-screen type 0x{invalidHomeType:X2} is not defined.");
        }

        return new RazerKeyboardOledState(
            brightness,
            language,
            timeToHome,
            timeToDim,
            screensaver,
            homeItem,
            lowBattery,
            animation,
            images,
            homeParameter?[0],
            homeParameter,
            errors);
    }

    public async Task SetOledBrightnessAsync(
        byte brightness,
        CancellationToken cancellationToken = default)
    {
        RequireOled();
        if (brightness > 100)
            throw new ArgumentOutOfRangeException(nameof(brightness));
        await WriteOledByteAndVerifyAsync(
            RazerOledProtocol.CreateGetBrightnessRequest,
            transaction => RazerOledProtocol.CreateSetBrightnessRequest(transaction, brightness),
            RazerOledProtocol.ReadBrightness,
            brightness,
            "brightness",
            cancellationToken).ConfigureAwait(false);
    }

    public async Task SetOledLanguageAsync(
        byte language,
        CancellationToken cancellationToken = default)
    {
        RequireOled();
        if (language > 5)
            throw new ArgumentOutOfRangeException(nameof(language));
        await WriteOledByteAndVerifyAsync(
            RazerOledProtocol.CreateGetLanguageRequest,
            transaction => RazerOledProtocol.CreateSetLanguageRequest(transaction, language),
            RazerOledProtocol.ReadLanguage,
            language,
            "language",
            cancellationToken).ConfigureAwait(false);
    }

    public async Task SetOledTimeToHomeAsync(
        byte choice,
        CancellationToken cancellationToken = default)
    {
        RequireOled();
        if (choice > 4)
            throw new ArgumentOutOfRangeException(nameof(choice));
        await WriteOledByteAndVerifyAsync(
            RazerOledProtocol.CreateGetTimeToHomeRequest,
            transaction => RazerOledProtocol.CreateSetTimeToHomeRequest(transaction, choice),
            RazerOledProtocol.ReadTimeToHome,
            choice,
            "time to home",
            cancellationToken).ConfigureAwait(false);
    }

    public async Task SetOledTimeToDimAsync(
        byte choice,
        CancellationToken cancellationToken = default)
    {
        RequireOled();
        if (choice > 4)
            throw new ArgumentOutOfRangeException(nameof(choice));
        await WriteOledByteAndVerifyAsync(
            RazerOledProtocol.CreateGetTimeToDimRequest,
            transaction => RazerOledProtocol.CreateSetTimeToDimRequest(transaction, choice),
            RazerOledProtocol.ReadTimeToDim,
            choice,
            "time to dim",
            cancellationToken).ConfigureAwait(false);
    }

    public async Task SetOledLowBatteryPercentageAsync(
        byte percentage,
        bool enabled,
        CancellationToken cancellationToken = default)
    {
        RequireOled();
        if (enabled && percentage is < 1 or > 100)
            throw new ArgumentOutOfRangeException(nameof(percentage));
        var raw = enabled ? percentage : (byte)0;
        await WriteOledByteAndVerifyAsync(
            RazerOledProtocol.CreateGetLowBatteryWarningPercentageRequest,
            transaction => RazerOledProtocol.CreateSetLowBatteryWarningPercentageRequest(
                transaction, raw),
            RazerOledProtocol.ReadLowBatteryWarningPercentage,
            raw,
            "low battery warning",
            cancellationToken).ConfigureAwait(false);
    }

    public async Task SetOledScreensaverAsync(
        bool enabled,
        byte item,
        CancellationToken cancellationToken = default)
    {
        RequireOled();
        if (enabled && item > 2)
            throw new ArgumentOutOfRangeException(nameof(item), "OLED screensaver item must be 0..2.");
        var normalizedItem = enabled ? item : (byte)0;
        var target = new RazerOledScreensaverOption(enabled ? (byte)1 : (byte)0, normalizedItem);
        var previous = await ReadScreensaverAsync(cancellationToken).ConfigureAwait(false);
        if (previous == target) return;
        try
        {
            await QueryOledAsync(
                RazerOledProtocol.CreateSetScreensaverOptionRequest(
                    NextTransactionId(), target.Mode, target.Item),
                "set screensaver", cancellationToken).ConfigureAwait(false);
            var actual = await ReadScreensaverAsync(cancellationToken).ConfigureAwait(false);
            if (actual != target)
                throw new InvalidOperationException(
                    $"OLED screensaver readback was {actual.Mode}/{actual.Item}.");
        }
        catch
        {
            await TryRestoreAsync(
                RazerOledProtocol.CreateSetScreensaverOptionRequest,
                previous.Mode, previous.Item, "restore screensaver").ConfigureAwait(false);
            throw;
        }
    }

    public async Task SetOledHomeScreenActiveItemAsync(
        byte item,
        CancellationToken cancellationToken = default)
    {
        RequireOled();
        if (item > 7)
            throw new ArgumentOutOfRangeException(nameof(item));
        await WriteOledByteAndVerifyAsync(
            RazerOledProtocol.CreateGetHomeScreenActiveItemRequest,
            transaction => RazerOledProtocol.CreateSetHomeScreenActiveItemRequest(
                transaction, item),
            response => RazerOledProtocol.ReadHomeScreenActiveItem(response),
            item,
            "home screen active item",
            cancellationToken).ConfigureAwait(false);
    }

    public async Task SetOledAnimationStatesAsync(
        ReadOnlyMemory<byte> states,
        CancellationToken cancellationToken = default)
    {
        RequireOled();
        if (states.Length != RazerOledProtocol.AnimationStateCount)
            throw new ArgumentException("OLED animation state requires six bytes.", nameof(states));
        if (states.Span.ContainsAnyExcept((byte)0, (byte)1))
            throw new ArgumentOutOfRangeException(nameof(states), "OLED animation flags must be 0 or 1.");
        await WriteOledBytesAndVerifyAsync(
            transaction => RazerOledProtocol.CreateGetHomeScreenAnimationStateRequest(transaction),
            transaction => RazerOledProtocol.CreateSetHomeScreenAnimationStateRequest(
                transaction, states.Span),
            RazerOledProtocol.ReadHomeScreenAnimationState,
            states.ToArray(),
            "animation state",
            cancellationToken).ConfigureAwait(false);
    }

    public async Task SetOledImageStatesAsync(
        ReadOnlyMemory<byte> states,
        CancellationToken cancellationToken = default)
    {
        RequireOled();
        if (states.Length != RazerOledProtocol.ImageStateCount)
            throw new ArgumentException("OLED image state requires ten bytes.", nameof(states));
        if (states.Span.ContainsAnyExcept((byte)0, (byte)1))
            throw new ArgumentOutOfRangeException(nameof(states), "OLED image flags must be 0 or 1.");
        await WriteOledBytesAndVerifyAsync(
            transaction => RazerOledProtocol.CreateGetHomeScreenImageStateRequest(transaction),
            transaction => RazerOledProtocol.CreateSetHomeScreenImageStateRequest(
                transaction, states.Span),
            RazerOledProtocol.ReadHomeScreenImageState,
            states.ToArray(),
            "image state",
            cancellationToken).ConfigureAwait(false);
    }

    public async Task SetOledHomeScreenParameterAsync(
        ReadOnlyMemory<byte> payload,
        CancellationToken cancellationToken = default)
    {
        RequireOled();
        var target = payload.ToArray();
        RazerOledProfileCodec.ValidateHomeScreenParameter(target);
        var activeResponse = await QueryOledAsync(
            RazerOledProtocol.CreateGetHomeScreenActiveItemRequest(NextTransactionId()),
            "read active home-screen type", cancellationToken).ConfigureAwait(false);
        var activeType = RazerOledProtocol.ReadHomeScreenActiveItem(activeResponse);
        if (activeType > 7)
            throw new InvalidDataException(
                $"Active OLED home-screen type 0x{activeType:X2} is not defined.");
        var previous = await ReadCompleteHomeScreenParameterAsync(activeType, cancellationToken)
            .ConfigureAwait(false);
        if (previous.AsSpan().SequenceEqual(target))
            return;
        try
        {
            await QueryOledAsync(
                RazerOledProtocol.CreateSetHomeScreenParameterRequest(
                    NextTransactionId(), target),
                "set home screen parameter", cancellationToken).ConfigureAwait(false);
            var actual = await ReadCompleteHomeScreenParameterAsync(target[0], cancellationToken)
                .ConfigureAwait(false);
            if (!actual.AsSpan().SequenceEqual(target))
                throw new InvalidOperationException(
                    "OLED home screen parameter readback did not match the requested layout.");
        }
        catch
        {
            try
            {
                await QueryOledAsync(
                    RazerOledProtocol.CreateSetHomeScreenParameterRequest(
                        NextTransactionId(), previous),
                    "restore home screen parameter", CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception exception) when (IsExpected(exception))
            {
                _diagnostic?.Invoke($"keyboard restore home screen parameter failed: {exception.Message}");
            }
            throw;
        }
    }

    public async Task SetOledSystemInformationAsync(
        ReadOnlyMemory<byte> payload,
        CancellationToken cancellationToken = default)
    {
        RequireOled();
        var target = payload.ToArray();
        RazerOledProfileCodec.ValidateSystemInformationPayload(target);
        try
        {
            var response = await QueryOledAsync(
                RazerOledProtocol.CreateSetSystemInformationRequest(
                    NextTransactionId(), target),
                "set system information", cancellationToken).ConfigureAwait(false);
            var readback = response.AsSpan(RazerFeatureReport.ArgumentsOffset, response[6]);
            RazerOledProfileCodec.ValidateSystemInformationReadback(readback, target);
            _lastOledSystemInformation = target;
        }
        catch
        {
            if (_lastOledSystemInformation is { Length: 40 } previous)
            {
                try
                {
                    await QueryOledAsync(
                        RazerOledProtocol.CreateSetSystemInformationRequest(
                            NextTransactionId(), previous),
                        "restore system information", CancellationToken.None)
                        .ConfigureAwait(false);
                }
                catch (Exception exception) when (IsExpected(exception))
                {
                    _diagnostic?.Invoke(
                        $"keyboard restore system information failed: {exception.Message}");
                }
            }
            throw;
        }
    }

    private async Task<byte> ReadOledByteAsync(
        Func<byte, byte[]> request,
        Func<ReadOnlySpan<byte>, byte> parse,
        string label,
        CancellationToken cancellationToken)
    {
        var response = await QueryOledAsync(
            request(NextTransactionId()), $"read {label}", cancellationToken).ConfigureAwait(false);
        return parse(response);
    }

    private async Task WriteOledByteAndVerifyAsync(
        Func<byte, byte[]> getRequest,
        Func<byte, byte[]> setRequest,
        Func<ReadOnlySpan<byte>, byte> parse,
        byte value,
        string label,
        CancellationToken cancellationToken)
    {
        await WriteOledBytesAndVerifyAsync(
            getRequest,
            setRequest,
            response => [parse(response)],
            [value],
            label,
            cancellationToken).ConfigureAwait(false);
    }

    private async Task WriteOledBytesAndVerifyAsync(
        Func<byte, byte[]> getRequest,
        Func<byte, byte[]> setRequest,
        Func<ReadOnlySpan<byte>, byte[]> parse,
        byte[] value,
        string label,
        CancellationToken cancellationToken)
    {
        RequireOled();
        var previous = await ReadOledBytesAsync(
            getRequest, parse, $"read {label}", cancellationToken).ConfigureAwait(false);
        if (previous.AsSpan().SequenceEqual(value)) return;
        var setCommand = setRequest(NextTransactionId())[8];
        try
        {
            await QueryOledAsync(
                setRequest(NextTransactionId()), $"set {label}", cancellationToken)
                .ConfigureAwait(false);
            var actual = await ReadOledBytesAsync(
                getRequest, parse, $"read back {label}", cancellationToken).ConfigureAwait(false);
            if (!actual.AsSpan().SequenceEqual(value))
                throw new InvalidOperationException(
                    $"OLED {label} readback did not match the requested value.");
        }
        catch
        {
            try
            {
                await RestoreByCommandAsync(setCommand, previous, label)
                    .ConfigureAwait(false);
            }
            catch (Exception exception) when (IsExpected(exception))
            {
                _diagnostic?.Invoke($"keyboard restore {label} failed: {exception.Message}");
            }
            throw;
        }
    }

    private async Task<byte[]> ReadOledBytesAsync(
        Func<byte, byte[]> getRequest,
        Func<ReadOnlySpan<byte>, byte[]> parse,
        string label,
        CancellationToken cancellationToken)
    {
        var response = await QueryOledAsync(
            getRequest(NextTransactionId()), label, cancellationToken).ConfigureAwait(false);
        return parse(response);
    }

    private async Task RestoreByCommandAsync(byte setCommand, byte[] previous, string label)
    {
        var builder = setCommand switch
        {
            (byte)0x03 => (Func<byte, byte[]>)(transaction =>
                RazerOledProtocol.CreateSetBrightnessRequest(transaction, previous[0])),
            (byte)0x05 => transaction =>
                RazerOledProtocol.CreateSetLanguageRequest(transaction, previous[0]),
            (byte)0x04 => transaction =>
                RazerOledProtocol.CreateSetTimeToHomeRequest(transaction, previous[0]),
            (byte)0x06 => transaction =>
                RazerOledProtocol.CreateSetTimeToDimRequest(transaction, previous[0]),
            (byte)0x12 => transaction =>
                RazerOledProtocol.CreateSetLowBatteryWarningPercentageRequest(
                    transaction, previous[0]),
            (byte)0x0D => transaction =>
                RazerOledProtocol.CreateSetHomeScreenActiveItemRequest(
                    transaction, previous[0]),
            (byte)0x14 => transaction =>
                RazerOledProtocol.CreateSetHomeScreenAnimationStateRequest(
                    transaction, previous),
            (byte)0x15 => transaction =>
                RazerOledProtocol.CreateSetHomeScreenImageStateRequest(
                    transaction, previous),
            _ => throw new InvalidOperationException($"No restore builder for command 0x{setCommand:X2}."),
        };
        await QueryOledAsync(
            builder(NextTransactionId()), label, CancellationToken.None).ConfigureAwait(false);
    }

    private async Task<RazerOledScreensaverOption> ReadScreensaverAsync(
        CancellationToken cancellationToken)
    {
        var response = await QueryOledAsync(
            RazerOledProtocol.CreateGetScreensaverOptionRequest(NextTransactionId()),
            "read screensaver", cancellationToken).ConfigureAwait(false);
        return RazerOledProtocol.ReadScreensaverOption(response);
    }

    private async Task TryRestoreAsync(
        Func<byte, byte, byte, byte[]> request,
        byte first,
        byte second,
        string label)
    {
        try
        {
            await QueryOledAsync(
                request(NextTransactionId(), first, second),
                label, CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception exception) when (IsExpected(exception))
        {
            _diagnostic?.Invoke($"keyboard {label} failed: {exception.Message}");
        }
    }

    private async Task<T?> TryReadOledAsync<T>(
        Func<byte, byte[]> request,
        Func<ReadOnlySpan<byte>, T> parse,
        string label,
        List<string> errors,
        CancellationToken cancellationToken)
        where T : struct
    {
        try
        {
            var response = await QueryOledAsync(
                request(NextTransactionId()), $"read {label}", cancellationToken)
                .ConfigureAwait(false);
            return parse(response);
        }
        catch (Exception exception) when (IsExpected(exception))
        {
            errors.Add($"{label}: {exception.Message}");
            return null;
        }
    }

    private async Task<byte[]> QueryOledAsync(
        byte[] request,
        string label,
        CancellationToken cancellationToken)
    {
        var response = await QueryPreparedAsync(request, label, cancellationToken)
            .ConfigureAwait(false);
        if (response is null || response.Length != RazerFeatureReport.Length ||
            !RazerFeatureReport.IsAcceptedStatus(response[1]) ||
            response[7] != RazerOledProtocol.CommandClass ||
            response[8] != request[8])
        {
            throw new InvalidDataException(
                $"Keyboard OLED {label} response did not match command 0x{request[8]:X2}.");
        }
        return response;
    }

    private async Task<byte[]> ReadOledArgumentsAsync(
        byte[] request,
        string label,
        CancellationToken cancellationToken)
    {
        var response = await QueryOledAsync(request, label, cancellationToken).ConfigureAwait(false);
        return response[6] == 0
            ? []
            : response.AsSpan(RazerFeatureReport.ArgumentsOffset, response[6]).ToArray();
    }

    private async Task<byte[]> ReadCompleteHomeScreenParameterAsync(
        byte homeScreenType,
        CancellationToken cancellationToken)
    {
        var data = await ReadOledArgumentsAsync(
            RazerOledProtocol.CreateGetHomeScreenParameterRequest(
                NextTransactionId(), homeScreenType),
            "read home screen parameter",
            cancellationToken).ConfigureAwait(false);
        if (data.Length == 0)
            throw new InvalidDataException("OLED home screen parameter response is empty.");
        if (data[0] != homeScreenType)
            throw new InvalidDataException(
                $"OLED returned home-screen type {data[0]}, requested {homeScreenType}.");
        var expected = RazerOledProfileCodec.ExpectedHomeScreenParameterLength(homeScreenType);
        var minimumResponse = homeScreenType == RazerOledProfileCodec.SystemInfo ? 19 : 7;
        if (data.Length < minimumResponse)
            throw new InvalidDataException(
                $"OLED home screen type {homeScreenType} requires a {minimumResponse}-byte " +
                $"response; got {data.Length}.");
        var canonical = data[..expected];
        if (canonical[0] != homeScreenType)
            throw new InvalidDataException("OLED home-screen response type mismatch.");
        RazerOledProfileCodec.ValidateHomeScreenParameter(canonical);
        return canonical;
    }

    private void RequireOled()
    {
        if (!SupportsOledConfiguration)
            throw new NotSupportedException(
                $"Keyboard {_productId:X4} does not expose the verified 02B3 OLED channel.");
    }

}
