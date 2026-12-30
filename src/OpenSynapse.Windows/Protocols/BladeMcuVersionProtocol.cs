namespace OpenSynapse.Windows.Protocols;

public static class BladeMcuVersionProtocol
{
    private static readonly OpenSynapse.Core.DevicePacks.HidFeatureCommand Command = BladeWire.Command(OpenSynapse.Core.Devices.CapabilityIds.McuVersionGet);
    public static readonly byte CommandClass = Command.Class;
    public static readonly byte CommandId = Command.Id;
    public static readonly byte DataSize = Command.Size;

    public static byte[] CreateGetRequest() => RazerFeatureReport.CreateRequest(BladeWire.Policy, Command);

    public static string Parse(ReadOnlySpan<byte> response, ReadOnlySpan<byte> request)
    {
        if (!RazerFeatureReport.IsSuccessfulResponse(
                request, response, minimumArguments: DataSize, allowRemainingPacketsMismatch: true))
        {
            throw new InvalidOperationException("Blade MCU version returned an invalid or out-of-order feature report.");
        }

        var offset = RazerFeatureReport.ArgumentsOffset;
        return $"{response[offset]}.{response[offset + 1]}.{response[offset + 2]}.{response[offset + 3]}";
    }
}
