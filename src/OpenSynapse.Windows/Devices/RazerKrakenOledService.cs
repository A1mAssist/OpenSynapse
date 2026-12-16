using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.Windows.Devices;

/// <summary>
/// OLED settings for the Kraken V4 Pro (0567/0568). The device is a 64-byte
/// AudioBillieT1 channel, so it must not use the 91-byte Control Pod service.
/// </summary>
internal sealed class RazerKrakenOledService : IRazerOledService
{
    private readonly RazerValkyrieHeadsetService _service;

    private RazerKrakenOledService(RazerValkyrieHeadsetService service) => _service = service;

    internal static async Task<RazerKrakenOledService?> ConnectAsync(
        ushort productId,
        Action<string>? diagnostic = null,
        CancellationToken cancellationToken = default)
    {
        var connections = await RazerHeadsetAudioService
            .FindAllAsync(diagnostic, cancellationToken)
            .ConfigureAwait(false);
        var connection = connections.FirstOrDefault(
            item => item.ProductId == productId &&
                item.Transport == RazerHeadsetAudioTransport.Billie64);
        if (connection is null)
        {
            diagnostic?.Invoke(
                $"Kraken OLED {productId:X4} found no 64-byte Billie channel.");
            return null;
        }

        return new RazerKrakenOledService(
            new RazerValkyrieHeadsetService(productId, connection.DevicePath, diagnostic));
    }

    public Task<RazerControlPodState> ReadStateAsync(
        CancellationToken cancellationToken = default) =>
        _service.ReadOledStateAsync(cancellationToken);

    public Task SetBrightnessAsync(
        int value,
        CancellationToken cancellationToken = default) =>
        _service.SetOledBrightnessAsync(value, cancellationToken);

    public Task SetRollerDirectionAsync(
        int value,
        CancellationToken cancellationToken = default) =>
        _service.SetOledRollerDirectionAsync(value, cancellationToken);

    public Task SetLowBatteryPercentAsync(
        int value,
        CancellationToken cancellationToken = default) =>
        _service.SetOledLowBatteryPercentAsync(value, cancellationToken);

    public Task SetLanguageAsync(
        int value,
        CancellationToken cancellationToken = default) =>
        _service.SetOledLanguageAsync(value, cancellationToken);

    public Task SetTimeToHomeAsync(
        int value,
        CancellationToken cancellationToken = default) =>
        _service.SetOledTimeToHomeAsync(value, cancellationToken);

    public Task SetTimeToDimAsync(
        int value,
        CancellationToken cancellationToken = default) =>
        _service.SetOledTimeToDimAsync(value, cancellationToken);

    public Task SetScreensaverAsync(
        int mode,
        int item,
        CancellationToken cancellationToken = default) =>
        _service.SetOledScreensaverAsync(mode, item, cancellationToken);

    public Task SetHomeScreenActiveItemAsync(
        int value,
        CancellationToken cancellationToken = default) =>
        _service.SetOledHomeScreenActiveItemAsync(value, cancellationToken);

    public Task<RazerBillieOledAdvancedState> ReadAdvancedStateAsync(
        CancellationToken cancellationToken = default) =>
        _service.ReadOledAdvancedStateAsync(cancellationToken);

    public Task SetHomeScreenParameterAsync(
        ReadOnlyMemory<byte> payload,
        CancellationToken cancellationToken = default) =>
        _service.SetOledHomeScreenParameterAsync(payload, cancellationToken);

    public Task SetAnimationStatesAsync(
        ReadOnlyMemory<byte> states,
        CancellationToken cancellationToken = default) =>
        _service.SetOledAnimationStatesAsync(states, cancellationToken);

    public Task SetImageStatesAsync(
        ReadOnlyMemory<byte> states,
        CancellationToken cancellationToken = default) =>
        _service.SetOledImageStatesAsync(states, cancellationToken);

    public Task SetCommandDialActiveModeAsync(
        int mode,
        CancellationToken cancellationToken = default) =>
        _service.SetOledCommandDialActiveModeAsync(mode, cancellationToken);

    public Task SetCommandDialModeStateAsync(
        ReadOnlyMemory<byte> states,
        CancellationToken cancellationToken = default) =>
        _service.SetOledCommandDialModeStateAsync(states, cancellationToken);

    public Task SetSystemInformationAsync(
        ReadOnlyMemory<byte> payload,
        CancellationToken cancellationToken = default) =>
        _service.SetOledSystemInformationAsync(payload, cancellationToken);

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

    public ValueTask DisposeAsync() => _service.DisposeAsync();
}
