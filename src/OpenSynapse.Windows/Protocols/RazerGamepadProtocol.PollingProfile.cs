namespace OpenSynapse.Windows.Protocols;

public static partial class RazerGamepadProtocol
{
    public static byte[] CreateGetProfileIdListRequest(byte transactionId) => Create(transactionId, Command.ProfileIdsGet);

    public static IReadOnlyList<byte> ReadProfileIdList(ReadOnlySpan<byte> response) => ReadIdList(response);

    public static byte[] CreateSetActiveProfileIdRequest(byte transactionId, byte profileId) =>
        Create(transactionId, Command.ActiveProfileSet, Wire.Single, [profileId]);

    public static byte[] CreateGetProfilePollingRateRequest(byte transactionId, byte profileId) =>
        Create(transactionId, Command.PollingGet, Wire.Pair, [profileId]);

    public static byte[] CreateSetProfilePollingRateRequest(byte transactionId, byte profileId, byte code) =>
        Create(transactionId, Command.PollingSet, Wire.Pair, [profileId, code]);

    public static byte[] CreateGetHighSpeedPollingRateRequest(byte transactionId, byte profileId) =>
        Create(transactionId, Command.HighSpeedPollingGet, Wire.Pair, [profileId]);

    public static byte[] CreateSetHighSpeedPollingRateRequest(byte transactionId, byte profileId, byte code) =>
        Create(transactionId, Command.HighSpeedPollingSet, Wire.Pair, [profileId, code]);

    /// <summary>
    /// Wolverine V3 Pro (0A4C) enumerates the same PID on USB and on its wireless
    /// receiver. A successful dock firmware reply identifies the wireless link.
    /// </summary>
    public static byte[] CreateGetDockExtendedFirmwareVersionRequest(byte transactionId) =>
        Create(transactionId, Command.DockExtendedFirmwareGet);

    public static byte ReadPollingCode(ReadOnlySpan<byte> response, byte profileId) => ReadOption(response, profileId);

    public static byte EncodeStandardPollingRate(int hertz) => Wire.StandardPolling.Encode(hertz);
    public static int DecodeStandardPollingRate(byte code) => Wire.StandardPolling.Decode(code);
    public static byte EncodeHighSpeedPollingRate(int hertz) => Wire.HighSpeedPolling.Encode(hertz);
    public static int DecodeHighSpeedPollingRate(byte code) => Wire.HighSpeedPolling.Decode(code);
}
