using OpenSynapse.Core.Displays;

namespace OpenSynapse.Windows.Protocols;

public static class BladeDisplayMuxProtocol
{
    public static readonly byte TransactionId = BladeWire.Transaction;

    public static byte[] CreateGetModeRequest() =>
        BladePanelConfigProtocol.CreateGetVgaConfigureSettingRequest();

    public static byte[] CreateSetModeRequest(BladeDisplayMuxMode mode)
    {
        if (!Enum.IsDefined(mode))
        {
            throw new ArgumentOutOfRangeException(nameof(mode));
        }

        return BladePanelConfigProtocol.CreateSetVgaConfigureSettingRequest((byte)mode);
    }

    public static byte[] CreateGetCapabilitiesRequest() =>
        BladePanelConfigProtocol.CreateGetVgaHardwareInformationRequest();

    public static BladeDisplayMuxMode ParseMode(
        ReadOnlySpan<byte> response,
        ReadOnlySpan<byte> request)
    {
        Validate(response, request);
        var raw = response[RazerFeatureReport.ArgumentsOffset + BladeWire.Value];
        return raw switch
        {
            0x00 => BladeDisplayMuxMode.Hybrid,
            0x01 => BladeDisplayMuxMode.Discrete,
            0x02 => BladeDisplayMuxMode.Dds,
            _ => throw new InvalidOperationException(
                $"Blade returned an unknown display MUX mode: 0x{raw:X2}."),
        };
    }

    public static BladeDisplayMuxCapabilities ParseCapabilities(
        ReadOnlySpan<byte> response,
        ReadOnlySpan<byte> request)
    {
        Validate(response, request);
        return (BladeDisplayMuxCapabilities)response[RazerFeatureReport.ArgumentsOffset + BladeWire.Value];
    }

    private static void Validate(ReadOnlySpan<byte> response, ReadOnlySpan<byte> request)
    {
        if (!RazerFeatureReport.IsSuccessfulResponse(request, response, BladePanelConfigProtocol.VgaConfigureDataSize))
        {
            throw new InvalidOperationException(
                "Blade display MUX returned an invalid or out-of-order feature report.");
        }
    }
}
