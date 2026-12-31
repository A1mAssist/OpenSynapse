using OpenSynapse.Core.Devices;

namespace OpenSynapse.Windows.Protocols;

/// <summary>
/// Product 710 (Blade 16 2025) reports used by the local Synapse product code.
/// </summary>
public static class BladeProduct710Protocol
{
    public static readonly byte TransactionId = BladeWire.Transaction;

    public static byte[] CreateGetNativeDisplayModeRequest() =>
        BladePanelConfigProtocol.CreateGetMiniLedPanelResolutionRequest();

    public static byte[] CreateSetNativeDisplayModeRequest(BladeNativeDisplayMode mode)
    {
        if (!Enum.IsDefined(mode))
        {
            throw new ArgumentOutOfRangeException(nameof(mode));
        }

        return BladePanelConfigProtocol.CreateSetMiniLedPanelResolutionRequest(mode);
    }

    public static byte[] CreateGetSkuHardwareConfigurationRequest() =>
        BladePanelConfigProtocol.CreateGetSkuHardwareConfigurationRequest();

    public static BladeNativeDisplayMode ParseNativeDisplayMode(ReadOnlySpan<byte> response)
        => ParseNativeDisplayMode(response, CreateGetNativeDisplayModeRequest());

    internal static BladeNativeDisplayMode ParseNativeDisplayMode(
        ReadOnlySpan<byte> response,
        ReadOnlySpan<byte> request)
    {
        Validate(response, request, 1, "Blade native display mode", allowRemainingPacketsMismatch: true);
        var mode = (BladeNativeDisplayMode)response[RazerFeatureReport.ArgumentsOffset];
        return Enum.IsDefined(mode)
            ? mode
            : throw new InvalidOperationException($"Blade returned an unknown native display mode: 0x{(byte)mode:X2}.");
    }

    public static BladeSkuHardwareConfiguration ParseSkuHardwareConfiguration(
        ReadOnlySpan<byte> response)
        => ParseSkuHardwareConfiguration(response, CreateGetSkuHardwareConfigurationRequest());

    internal static BladeSkuHardwareConfiguration ParseSkuHardwareConfiguration(
        ReadOnlySpan<byte> response,
        ReadOnlySpan<byte> request)
    {
        Validate(response, request, 1, "Blade SKU hardware configuration", allowRemainingPacketsMismatch: true);
        var raw = response[RazerFeatureReport.ArgumentsOffset];
        return new(
            (raw & BladeWire.Sku[0]) != 0,
            (raw & BladeWire.Sku[1]) != 0,
            (raw & BladeWire.Sku[2]) != 0,
            raw);
    }

    private static void Validate(
        ReadOnlySpan<byte> response,
        ReadOnlySpan<byte> request,
        byte minimumArguments,
        string feature,
        bool allowRemainingPacketsMismatch = false)
    {
        if (!RazerFeatureReport.IsSuccessfulResponse(
                request,
                response,
                minimumArguments,
                allowRemainingPacketsMismatch))
        {
            throw new InvalidOperationException($"{feature} returned an invalid or out-of-order feature report.");
        }
    }
}
