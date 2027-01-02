using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.Windows.Devices;

public sealed partial class RazerChromaStandardService
{
    // These USB identities advertise the same 1x3 frame in their official manifest.
    public static bool SupportsCustomFrames(ushort productId) => productId is 0x00E7 or 0x00E8;

    public async Task SetFrameAsync(
        IReadOnlyList<RazerRgb> colors,
        CancellationToken cancellationToken = default)
    {
        if (_productId is not { } productId || !SupportsCustomFrames(productId) ||
            _channel != RazerChromaChannel.LegacyBrightness)
            throw new NotSupportedException("This Chroma channel has no verified frame writer.");
        ArgumentNullException.ThrowIfNull(colors);
        if (colors.Count != 3) throw new ArgumentException("The device requires three LEDs.", nameof(colors));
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
