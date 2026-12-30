namespace OpenSynapse.Windows.Protocols;

public enum ViperBatteryChemistry : byte
{
    Alkaline = 0x00,
    RechargeableNiMh = 0x01,
    Lithium = 0x02,
}

/// <summary>
/// Source-backed battery discharge-curve commands from the Product 184
/// rzDevice25 dependency. Product 184 calls SET; GET must still pass a real
/// device probe before it can be used as a production readback gate.
/// </summary>
public static class ViperBatteryChemistryProtocol
{
    public static byte[] CreateGetRequest() =>
        RazerHidMouseProtocol.Misc.Request(ViperProduct184Protocol.TransactionId, "get_battery_discharge_curve");

    public static byte[] CreateSetRequest(ViperBatteryChemistry chemistry) =>
        ViperProduct184Protocol.CreateSetBatteryChemistryRequest(chemistry);

    public static ViperBatteryChemistry ParseGetResponse(ReadOnlySpan<byte> response)
    {
        var request = CreateGetRequest();
        if (!RazerFeatureReport.IsSuccessfulResponse(request, response, 1))
        {
            throw new InvalidOperationException("Viper battery chemistry returned an invalid or out-of-order feature report.");
        }

        var chemistry = (ViperBatteryChemistry)response[RazerFeatureReport.ArgumentsOffset];
        return Enum.IsDefined(chemistry)
            ? chemistry
            : throw new InvalidOperationException($"Viper returned an unknown battery chemistry: 0x{(byte)chemistry:X2}.");
    }
}
