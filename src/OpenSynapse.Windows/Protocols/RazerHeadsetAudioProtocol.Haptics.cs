namespace OpenSynapse.Windows.Protocols;

public static partial class RazerHeadsetAudioProtocol
{
    /// <summary>Marci uses the same Interhaptics payloads, with its own transaction and transport checksum.</summary>
    public static byte[] GetHapticsMode(byte transactionId) =>
        RazerHapticsAccessoryProtocol.CreateGetMode(transactionId);

    public static byte[] SetHapticsMode(byte transactionId, byte mode) =>
        RazerHapticsAccessoryProtocol.CreateSetMode(mode, transactionId);

    public static byte[] GetHapticsIntensity(byte transactionId) =>
        RazerHapticsAccessoryProtocol.CreateGetIntensity(transactionId);

    public static byte[] SetHapticsIntensity(byte transactionId, bool enabled, byte intensity) =>
        RazerHapticsAccessoryProtocol.CreateSetIntensity(enabled, intensity, transactionId);

    public static byte[] GetHapticsScalar(byte transactionId, byte commandId, ushort bodyPartId = 0) =>
        RazerHapticsAccessoryProtocol.CreateGetScalar(commandId, bodyPartId, transactionId);

    public static byte[] SetHapticsScalar(byte transactionId, byte commandId, ushort value, ushort bodyPartId = 0) =>
        RazerHapticsAccessoryProtocol.CreateSetScalar(commandId, value, bodyPartId, transactionId);
}
