namespace OpenSynapse.Windows.Protocols;

public static partial class RazerGamepadProtocol
{
    /// <summary>
    /// Wolverine V3 Pro exposes Sensa HD haptics through the Interhaptics class-0x16
    /// table. The same 91-byte feature report carries it; only the command class differs.
    /// </summary>
    public const byte HapticsCommandClass = 0x16;

    public static byte[] CreateGetInterhapticsModeRequest(byte transactionId) =>
        CreateForClass(
            transactionId, 0, HapticsCommandClass, RazerHapticsAccessoryProtocol.GetMode, []);

    public static byte[] CreateSetInterhapticsModeRequest(byte transactionId, byte mode) =>
        CreateForClass(
            transactionId, 1, HapticsCommandClass, RazerHapticsAccessoryProtocol.SetMode, [mode]);

    public static byte[] CreateGetInterhapticsIntensityRequest(byte transactionId) =>
        CreateForClass(
            transactionId, 0, HapticsCommandClass, RazerHapticsAccessoryProtocol.GetIntensity, []);

    public static byte[] CreateSetInterhapticsIntensityRequest(
        byte transactionId,
        bool enabled,
        byte intensity) =>
        CreateForClass(
            transactionId,
            2,
            HapticsCommandClass,
            RazerHapticsAccessoryProtocol.SetIntensity,
            [enabled ? (byte)1 : (byte)0, intensity]);
}
