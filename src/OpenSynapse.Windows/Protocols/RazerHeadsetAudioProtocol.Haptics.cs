namespace OpenSynapse.Windows.Protocols;

public static partial class RazerHeadsetAudioProtocol
{
    /// <summary>
    /// Marci's Sensa HD haptics use the Interhaptics class-0x16 table over the
    /// consumer-control 91-byte feature report (report id 16, Marci checksum).
    /// </summary>
    public static byte[] GetHapticsMode(byte transactionId) =>
        Create(transactionId, 0, RazerHapticsAccessoryProtocol.CommandClass,
            RazerHapticsAccessoryProtocol.GetMode);

    public static byte[] SetHapticsMode(byte transactionId, byte mode) =>
        Create(transactionId, 1, RazerHapticsAccessoryProtocol.CommandClass,
            RazerHapticsAccessoryProtocol.SetMode, mode);

    public static byte[] GetHapticsIntensity(byte transactionId) =>
        Create(transactionId, 0, RazerHapticsAccessoryProtocol.CommandClass,
            RazerHapticsAccessoryProtocol.GetIntensity);

    public static byte[] SetHapticsIntensity(byte transactionId, bool enabled, byte intensity) =>
        Create(
            transactionId,
            2,
            RazerHapticsAccessoryProtocol.CommandClass,
            RazerHapticsAccessoryProtocol.SetIntensity,
            enabled ? (byte)1 : (byte)0,
            intensity);

    public static byte[] GetHapticsScalar(byte transactionId, byte commandId, ushort bodyPartId = 0) =>
        Create(
            transactionId,
            3,
            RazerHapticsAccessoryProtocol.CommandClass,
            commandId,
            0,
            (byte)(bodyPartId >> 8),
            (byte)bodyPartId);

    public static byte[] SetHapticsScalar(
        byte transactionId,
        byte commandId,
        ushort value,
        ushort bodyPartId = 0) =>
        Create(
            transactionId,
            5,
            RazerHapticsAccessoryProtocol.CommandClass,
            commandId,
            0,
            (byte)(bodyPartId >> 8),
            (byte)bodyPartId,
            (byte)(value >> 8),
            (byte)value);
}
