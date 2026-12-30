namespace OpenSynapse.Windows.Protocols;

/// <summary>
/// rzDevice25 00:B7 external power status. The middleware only exposes the raw
/// status byte; no enum or scale is defined in the JS.
/// </summary>
public static class BladePowerSupplyProtocol
{
    private static readonly OpenSynapse.Core.DevicePacks.HidFeatureCommand Command = BladeWire.Supply;
    public static readonly byte CommandClass = Command.Class;
    public static readonly byte CommandId = Command.Id;
    public static readonly byte DataSize = Command.Size;

    public static byte[] CreateGetExternalPowerStatusRequest() => RazerFeatureReport.CreateRequest(BladeWire.Policy, Command);

    public static byte ParseExternalPowerStatus(ReadOnlySpan<byte> response)
    {
        var request = CreateGetExternalPowerStatusRequest();
        if (!RazerFeatureReport.IsSuccessfulResponse(request, response, DataSize))
        {
            throw new InvalidOperationException(
                "Blade external power status returned an invalid or out-of-order feature report.");
        }

        return response[RazerFeatureReport.ArgumentsOffset];
    }
}
