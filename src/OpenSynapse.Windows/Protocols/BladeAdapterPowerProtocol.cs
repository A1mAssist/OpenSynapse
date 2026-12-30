using OpenSynapse.Core.Devices;

namespace OpenSynapse.Windows.Protocols;

public static class BladeAdapterPowerProtocol
{
    private static readonly OpenSynapse.Core.DevicePacks.HidFeatureCommand Command = BladeWire.Command(CapabilityIds.AdapterPowerGet);
    public static readonly byte CommandClass = Command.Class;
    public static readonly byte CommandId = Command.Id;
    public static readonly byte DataSize = Command.Size;

    public static byte[] CreateGetRequest() => RazerFeatureReport.CreateRequest(BladeWire.Policy, Command);

    public static BladeAdapterPowerSnapshot Parse(
        ReadOnlySpan<byte> response,
        ReadOnlySpan<byte> request)
    {
        if (!RazerFeatureReport.IsSuccessfulResponse(
                request, response, DataSize, allowRemainingPacketsMismatch: true))
        {
            throw new InvalidOperationException(
                "Blade adapter power returned an invalid or out-of-order feature report.");
        }

        var offset = RazerFeatureReport.ArgumentsOffset;
        var actualLevel = response[offset];
        var recommendedLevel = response[offset + 1];
        return new BladeAdapterPowerSnapshot(
            actualLevel,
            recommendedLevel,
            GetWatts(actualLevel),
            GetWatts(recommendedLevel));
    }

    public static int? GetWatts(byte level) => level < BladeWire.Watts.Length ? BladeWire.Watts[level] : null;
}
