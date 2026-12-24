using OpenSynapse.Core.Devices;

namespace OpenSynapse.Windows.Protocols;

/// <summary>
/// The shared rzDevice25 00:58 "Set Multiple Device Wired Connection Status" report.
/// Synapse's hyperBoostSystem sends the connected HyperBoost fan list to the laptop EC.
/// The EC uses that list to release HyperBoost's additional CPU/GPU power budget; with
/// no notification it falls back to the lower padless budget after a reboot.
/// </summary>
public static class BladeWiredDeviceProtocol
{
    /// <summary>Fixed 80-byte request payload declared by the 00:58 report.</summary>
    public const byte DataSize = 0x50;

    public const ushort CoolingPadProductId = 0x0F43;
    public const byte CoolingPadEditionId = 0;

    /// <summary>
    /// One list entry is count, isConnect, product id (big-endian) and edition id.
    /// A disconnected list is the all-zero, zero-entry payload the middleware sends.
    /// </summary>
    public static byte[] CreateCoolingPadStatusArguments(bool connected)
    {
        var arguments = new byte[DataSize];
        if (!connected)
        {
            return arguments;
        }

        arguments[0] = 1;
        arguments[1] = 1;
        arguments[2] = (byte)(CoolingPadProductId >> 8);
        arguments[3] = (byte)(CoolingPadProductId & 0xFF);
        arguments[4] = CoolingPadEditionId;
        return arguments;
    }

    public static void ValidateCoolingPadResponse(
        ReadOnlySpan<byte> request,
        ReadOnlySpan<byte> response,
        bool connected)
    {
        if (!RazerFeatureReport.IsSuccessfulResponse(request, response, DataSize))
        {
            throw new InvalidOperationException(
                "Blade wired device status returned an invalid or out-of-order feature report.");
        }

        var arguments = response[RazerFeatureReport.ArgumentsOffset..];
        var expectedCount = connected ? 1 : 0;
        if (arguments[0] != expectedCount ||
            (connected &&
             (arguments[1] != 1 ||
              (ushort)((arguments[2] << 8) | arguments[3]) != CoolingPadProductId ||
              arguments[4] != CoolingPadEditionId)))
        {
            throw new InvalidOperationException(
                $"Blade wired device status readback mismatch: expected cooling pad connected={connected}.");
        }
    }
}
