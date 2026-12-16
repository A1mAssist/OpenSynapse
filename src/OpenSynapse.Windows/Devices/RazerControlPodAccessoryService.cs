using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.Windows.Devices;

internal interface IRazerOledService : IAsyncDisposable
{
    Task<RazerControlPodState> ReadStateAsync(
        CancellationToken cancellationToken = default);
    Task SetBrightnessAsync(int value, CancellationToken cancellationToken = default);
    Task SetRollerDirectionAsync(int value, CancellationToken cancellationToken = default);
    Task SetLowBatteryPercentAsync(int value, CancellationToken cancellationToken = default);
    Task SetLanguageAsync(int value, CancellationToken cancellationToken = default);
    Task SetTimeToHomeAsync(int value, CancellationToken cancellationToken = default);
    Task SetTimeToDimAsync(int value, CancellationToken cancellationToken = default);
    Task SetScreensaverAsync(
        int mode,
        int item,
        CancellationToken cancellationToken = default);
    Task SetHomeScreenActiveItemAsync(
        int value,
        CancellationToken cancellationToken = default);
    Task<RazerBillieOledAdvancedState> ReadAdvancedStateAsync(
        CancellationToken cancellationToken = default) =>
        Task.FromException<RazerBillieOledAdvancedState>(
            new NotSupportedException("This OLED transport has no verified advanced state."));
    Task SetHomeScreenParameterAsync(
        ReadOnlyMemory<byte> payload,
        CancellationToken cancellationToken = default) =>
        Task.FromException(new NotSupportedException("This OLED transport has no verified home screen layout."));
    Task SetAnimationStatesAsync(
        ReadOnlyMemory<byte> states,
        CancellationToken cancellationToken = default) =>
        Task.FromException(new NotSupportedException("This OLED transport has no animation slot state."));
    Task SetImageStatesAsync(
        ReadOnlyMemory<byte> states,
        CancellationToken cancellationToken = default) =>
        Task.FromException(new NotSupportedException("This OLED transport has no image slot state."));
    Task SetCommandDialActiveModeAsync(
        int mode,
        CancellationToken cancellationToken = default) =>
        Task.FromException(new NotSupportedException("This OLED transport has no command dial mode."));
    Task SetCommandDialModeStateAsync(
        ReadOnlyMemory<byte> states,
        CancellationToken cancellationToken = default) =>
        Task.FromException(new NotSupportedException("This OLED transport has no command dial state."));
    Task SetSystemInformationAsync(
        ReadOnlyMemory<byte> payload,
        CancellationToken cancellationToken = default) =>
        Task.FromException(new NotSupportedException("This OLED transport has no system information update."));
    bool SupportsOledImageContent => false;
    Task<RazerOledStoredImageInfo> ReadOledImageInfoAsync(
        RazerOledImageKind kind,
        int userSlot,
        CancellationToken cancellationToken = default) =>
        Task.FromException<RazerOledStoredImageInfo>(
            new NotSupportedException("This OLED transport has no verified image content readback."));
    Task<RazerOledContentUploadResult> UploadOledContentAsync(
        RazerOledContentUploadRequest request,
        IProgress<double>? progress = null,
        CancellationToken cancellationToken = default) =>
        Task.FromException<RazerOledContentUploadResult>(
            new NotSupportedException("This OLED transport has no verified image flash upload."));
}

internal sealed class RazerOledServiceContentAdapter(IRazerOledService service)
    : IRazerOledContentService
{
    private readonly IRazerOledService _service =
        service ?? throw new ArgumentNullException(nameof(service));

    public bool SupportsOledImageContent => _service.SupportsOledImageContent;

    public Task<RazerOledStoredImageInfo> ReadOledImageInfoAsync(
        RazerOledImageKind kind,
        int userSlot,
        CancellationToken cancellationToken = default) =>
        _service.ReadOledImageInfoAsync(kind, userSlot, cancellationToken);

    public Task<RazerOledContentUploadResult> UploadOledContentAsync(
        RazerOledContentUploadRequest request,
        IProgress<double>? progress = null,
        CancellationToken cancellationToken = default) =>
        _service.UploadOledContentAsync(request, progress, cancellationToken);
}

internal sealed class RazerControlPodAccessoryService : IRazerOledService
{
    private readonly RazerAccessoryCommandClient _client;

    internal RazerControlPodAccessoryService(RazerAccessoryCommandClient client) => _client = client;

    internal ushort ProductId => _client.ProductId;

    internal static async Task<RazerControlPodAccessoryService?> ConnectAsync(
        ushort productId,
        Action<string>? diagnostic = null,
        CancellationToken cancellationToken = default)
    {
        var connection = await RazerAccessoryDiscovery.FindAsync(
            productId,
            91,
            diagnostic,
            cancellationToken).ConfigureAwait(false);
        return connection is null
            ? null
            : new RazerControlPodAccessoryService(
                new RazerAccessoryCommandClient(connection, diagnostic));
    }

    public async Task<RazerControlPodState> ReadStateAsync(
        CancellationToken cancellationToken = default)
    {
        var errors = new List<string>();
        var brightness = await TryReadAsync(
            "brightness",
            RazerControlPodAccessoryProtocol.GetBrightness,
            errors,
            cancellationToken).ConfigureAwait(false);
        var direction = await TryReadAsync(
            "roller direction",
            RazerControlPodAccessoryProtocol.GetRollerDirection,
            errors,
            cancellationToken).ConfigureAwait(false);
        var lowBattery = await TryReadAsync(
            "low battery warning",
            RazerControlPodAccessoryProtocol.GetLowBattery,
            errors,
            cancellationToken).ConfigureAwait(false);
        var language = await TryReadAsync(
            "language",
            RazerControlPodAccessoryProtocol.GetLanguage,
            errors,
            cancellationToken).ConfigureAwait(false);
        var timeToHome = await TryReadAsync(
            "time to home",
            RazerControlPodAccessoryProtocol.GetTimeToHome,
            errors,
            cancellationToken).ConfigureAwait(false);
        var timeToDim = await TryReadAsync(
            "time to dim",
            RazerControlPodAccessoryProtocol.GetTimeToDim,
            errors,
            cancellationToken).ConfigureAwait(false);
        var screensaver = await TryReadPairAsync(
            "screensaver",
            RazerControlPodAccessoryProtocol.GetScreensaver,
            errors,
            cancellationToken).ConfigureAwait(false);
        var homeItem = await TryReadHomeItemAsync(
            errors,
            cancellationToken).ConfigureAwait(false);

        return new RazerControlPodState(
            brightness,
            direction,
            lowBattery,
            language,
            timeToHome,
            timeToDim,
            homeItem,
            screensaver,
            errors.Count == 0 ? null : string.Join("; ", errors));
    }

    public Task SetBrightnessAsync(int value, CancellationToken cancellationToken = default) =>
        WriteAsync(
            RazerControlPodAccessoryProtocol.SetBrightness,
            RazerControlPodAccessoryProtocol.GetBrightness,
            value,
            cancellationToken);

    public Task SetRollerDirectionAsync(
        int value,
        CancellationToken cancellationToken = default) =>
        WriteAsync(
            RazerControlPodAccessoryProtocol.SetRollerDirection,
            RazerControlPodAccessoryProtocol.GetRollerDirection,
            value,
            cancellationToken);

    public Task SetLowBatteryPercentAsync(
        int value,
        CancellationToken cancellationToken = default) =>
        WriteAsync(
            RazerControlPodAccessoryProtocol.SetLowBattery,
            RazerControlPodAccessoryProtocol.GetLowBattery,
            value,
            cancellationToken);

    public Task SetLanguageAsync(
        int value,
        CancellationToken cancellationToken = default) =>
        WriteAsync(
            RazerControlPodAccessoryProtocol.SetLanguage,
            RazerControlPodAccessoryProtocol.GetLanguage,
            value,
            cancellationToken);

    public Task SetTimeToHomeAsync(
        int minutes,
        CancellationToken cancellationToken = default) =>
        WriteAsync(
            RazerControlPodAccessoryProtocol.SetTimeToHome,
            RazerControlPodAccessoryProtocol.GetTimeToHome,
            minutes,
            cancellationToken);

    public Task SetTimeToDimAsync(
        int minutes,
        CancellationToken cancellationToken = default) =>
        WriteAsync(
            RazerControlPodAccessoryProtocol.SetTimeToDim,
            RazerControlPodAccessoryProtocol.GetTimeToDim,
            minutes,
            cancellationToken);

    public Task SetScreensaverAsync(
        int mode,
        int item,
        CancellationToken cancellationToken = default) =>
        WritePairAsync(
            RazerControlPodAccessoryProtocol.SetScreensaver,
            RazerControlPodAccessoryProtocol.GetScreensaver,
            mode,
            item,
            cancellationToken);

    public async Task SetHomeScreenActiveItemAsync(
        int item,
        CancellationToken cancellationToken = default)
    {
        await QueryAsync(
            RazerControlPodAccessoryProtocol.SetHomeScreenActiveItem,
            2,
            new byte[] { checked((byte)item), checked((byte)item) },
            cancellationToken).ConfigureAwait(false);
        var readback = await QueryAsync(
            RazerControlPodAccessoryProtocol.GetHomeScreenActiveItem,
            0,
            ReadOnlyMemory<byte>.Empty,
            cancellationToken).ConfigureAwait(false);
        var actual = RazerControlPodAccessoryProtocol.ReadPair(readback).Item;
        if (actual != item)
        {
            throw new InvalidOperationException(
                $"Control Pod home item readback was {actual}, expected {item}.");
        }
    }

    public ValueTask DisposeAsync() => _client.DisposeAsync();

    private async Task WriteAsync(
        byte setCommand,
        byte getCommand,
        int value,
        CancellationToken cancellationToken)
    {
        await QueryAsync(
            setCommand,
            1,
            new byte[] { checked((byte)value) },
            cancellationToken).ConfigureAwait(false);
        var readback = await QueryAsync(
            getCommand,
            0,
            ReadOnlyMemory<byte>.Empty,
            cancellationToken).ConfigureAwait(false);
        var actual = RazerControlPodAccessoryProtocol.ReadByte(readback);
        if (Math.Abs(actual - value) > 1)
        {
            throw new InvalidOperationException(
                $"Control Pod readback was {actual}, expected {value}.");
        }
    }

    private async Task WritePairAsync(
        byte setCommand,
        byte getCommand,
        int first,
        int second,
        CancellationToken cancellationToken)
    {
        await QueryAsync(
            setCommand,
            2,
            new byte[] { checked((byte)first), checked((byte)second) },
            cancellationToken).ConfigureAwait(false);
        var readback = await QueryAsync(
            getCommand,
            0,
            ReadOnlyMemory<byte>.Empty,
            cancellationToken).ConfigureAwait(false);
        var actual = RazerControlPodAccessoryProtocol.ReadPair(readback);
        if (actual != (first, second))
        {
            throw new InvalidOperationException(
                $"Control Pod readback was {actual.Mode}/{actual.Item}, expected {first}/{second}.");
        }
    }

    private async Task<int?> TryReadAsync(
        string label,
        byte commandId,
        List<string> errors,
        CancellationToken cancellationToken)
    {
        try
        {
            var response = await QueryAsync(
                commandId, 0, ReadOnlyMemory<byte>.Empty, cancellationToken)
                .ConfigureAwait(false);
            return RazerControlPodAccessoryProtocol.ReadByte(response);
        }
        catch (Exception exception) when (IsExpected(exception))
        {
            errors.Add($"{label}: {exception.Message}");
            return null;
        }
    }

    private async Task<RazerControlPodScreensaver?> TryReadPairAsync(
        string label,
        byte commandId,
        List<string> errors,
        CancellationToken cancellationToken)
    {
        try
        {
            var response = await QueryAsync(
                commandId, 0, ReadOnlyMemory<byte>.Empty, cancellationToken)
                .ConfigureAwait(false);
            var (mode, item) = RazerControlPodAccessoryProtocol.ReadPair(response);
            return new RazerControlPodScreensaver(mode, item);
        }
        catch (Exception exception) when (IsExpected(exception))
        {
            errors.Add($"{label}: {exception.Message}");
            return null;
        }
    }

    private async Task<int?> TryReadHomeItemAsync(
        List<string> errors,
        CancellationToken cancellationToken)
    {
        try
        {
            var response = await QueryAsync(
                RazerControlPodAccessoryProtocol.GetHomeScreenActiveItem,
                0,
                ReadOnlyMemory<byte>.Empty,
                cancellationToken).ConfigureAwait(false);
            return RazerControlPodAccessoryProtocol.ReadPair(response).Item;
        }
        catch (Exception exception) when (IsExpected(exception))
        {
            errors.Add($"home item: {exception.Message}");
            return null;
        }
    }

    private Task<byte[]> QueryAsync(
        byte commandId,
        byte dataSize,
        ReadOnlyMemory<byte> arguments,
        CancellationToken cancellationToken) =>
        _client.QueryAsync(
            dataSize,
            RazerControlPodAccessoryProtocol.CommandClass,
            commandId,
            arguments,
            response => RazerAccessoryProtocol.MatchesCommand(
                response,
                RazerControlPodAccessoryProtocol.CommandClass,
                commandId),
            cancellationToken);

    private static bool IsExpected(Exception exception) =>
        exception is IOException or InvalidDataException or InvalidOperationException or
            NotSupportedException or TimeoutException or UnauthorizedAccessException or
            System.ComponentModel.Win32Exception or ArgumentException;
}
