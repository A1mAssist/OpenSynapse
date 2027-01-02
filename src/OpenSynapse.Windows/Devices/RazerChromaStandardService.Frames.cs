using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.Windows.Devices;

public sealed partial class RazerChromaStandardService
{
    // Official rzDevice25 manifests use 0F:03 rows with model-specific physical LED counts.
    public static int CustomFrameLedCount(ushort productId) => productId switch
    {
        0x00E2 or 0x00E3 => 7,
        0x00E7 or 0x00E8 => 3,
        _ => 0,
    };
    public static bool SupportsCustomFrames(ushort productId) => CustomFrameLedCount(productId) > 0;

    public async Task SetFrameAsync(
        IReadOnlyList<RazerRgb> colors,
        CancellationToken cancellationToken = default)
    {
        if (_productId is not { } productId || !SupportsCustomFrames(productId) ||
            _channel != RazerChromaChannel.LegacyBrightness)
            throw new NotSupportedException("This Chroma channel has no verified frame writer.");
        ArgumentNullException.ThrowIfNull(colors);
        if (colors.Count != CustomFrameLedCount(productId))
            throw new ArgumentException("The frame must match the device's physical LED count.", nameof(colors));
        cancellationToken.ThrowIfCancellationRequested();
        if (LightingHardwareControlDisabled) return;
        // Frame rows are write-only; waiting for a query reply stalls wireless devices.
        await using var session = await _transport.OpenSessionForProductAsync(
            _devicePath, productId, cancellationToken).ConfigureAwait(false);
        var report = RazerMatrixWire.ExtendedRow.Encode(
            true, 0, 0, colors, static color => color).Create(session.NextTransactionId());
        await session.SendAsync(report, cancellationToken).ConfigureAwait(false);
    }
}
