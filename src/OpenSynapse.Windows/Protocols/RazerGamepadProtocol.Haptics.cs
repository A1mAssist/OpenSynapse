namespace OpenSynapse.Windows.Protocols;

public static partial class RazerGamepadProtocol
{
    public const byte HapticsCommandClass = 0x16;

    public static byte[] CreateGetInterhapticsModeRequest(byte transactionId) =>
        Create(transactionId, Command.InterhapticsModeGet);

    public static byte[] CreateSetInterhapticsModeRequest(byte transactionId, byte mode) =>
        Create(transactionId, Command.InterhapticsModeSet, Wire.Single, [mode]);

    public static byte[] CreateGetInterhapticsIntensityRequest(byte transactionId) =>
        Create(transactionId, Command.InterhapticsIntensityGet);

    public static byte[] CreateSetInterhapticsIntensityRequest(byte transactionId, bool enabled, byte intensity) =>
        Create(transactionId, Command.InterhapticsIntensitySet, Wire.Pair, [(ushort)(enabled ? 1 : 0), intensity]);
}
