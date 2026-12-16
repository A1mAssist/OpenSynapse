namespace OpenSynapse.Windows.Protocols;

public enum RazerDynamicKeystrokeInterruptMode : byte
{
    Any = 0,
    Dedicated = 1,
}

/// <summary>
/// Interrupt keys stored by the keyboard for dynamic-keystroke playback.
/// The bundle sends seven bytes for both operations: profile, enabled, mode and up
/// to four firmware analog key ids. Zero entries in a short hardware reply are
/// padding rather than key id zero.
/// </summary>
public sealed record RazerDynamicKeystrokeInterruptSettings(
    byte ClassId,
    bool Enabled,
    RazerDynamicKeystrokeInterruptMode Mode,
    IReadOnlyList<byte> KeyIds);

public static partial class RazerAnalogKeyProtocol
{
    public const int MaxDynamicKeystrokeInterruptKeys = 4;
    private const byte DynamicKeystrokeProtocolClass = 0x02;
    private const byte GetDynamicKeystrokeInterruptsCommand = 0xAE;
    private const byte SetDynamicKeystrokeInterruptsCommand = 0x2E;
    private const byte DynamicKeystrokeInterruptsSize = 7;

    public static byte[] CreateGetDynamicKeystrokeInterruptsRequest(
        byte transactionId,
        byte profileId)
    {
        Span<byte> arguments = stackalloc byte[DynamicKeystrokeInterruptsSize];
        arguments[0] = profileId;
        return RazerFeatureReport.CreateRequest(
            transactionId,
            DynamicKeystrokeInterruptsSize,
            DynamicKeystrokeProtocolClass,
            GetDynamicKeystrokeInterruptsCommand,
            arguments);
    }

    public static byte[] CreateSetDynamicKeystrokeInterruptsRequest(
        byte transactionId,
        byte profileId,
        bool enabled,
        RazerDynamicKeystrokeInterruptMode mode,
        IReadOnlyList<byte> keyIds)
    {
        ArgumentNullException.ThrowIfNull(keyIds);
        if (!Enum.IsDefined(mode))
        {
            throw new ArgumentOutOfRangeException(nameof(mode));
        }
        if (keyIds.Count > MaxDynamicKeystrokeInterruptKeys)
        {
            throw new ArgumentOutOfRangeException(
                nameof(keyIds),
                $"At most {MaxDynamicKeystrokeInterruptKeys} interrupt keys fit.");
        }

        Span<byte> arguments = stackalloc byte[DynamicKeystrokeInterruptsSize];
        arguments[0] = profileId;
        arguments[1] = enabled ? (byte)0x01 : (byte)0x00;
        arguments[2] = (byte)mode;
        for (var index = 0; index < keyIds.Count; index++)
        {
            arguments[3 + index] = keyIds[index];
        }

        return RazerFeatureReport.CreateRequest(
            transactionId,
            DynamicKeystrokeInterruptsSize,
            DynamicKeystrokeProtocolClass,
            SetDynamicKeystrokeInterruptsCommand,
            arguments);
    }

    public static RazerDynamicKeystrokeInterruptSettings ParseDynamicKeystrokeInterrupts(
        ReadOnlySpan<byte> response)
    {
        var data = Arguments(response, 3);
        if (data.Length > DynamicKeystrokeInterruptsSize)
        {
            throw new InvalidDataException(
                "Dynamic keystroke interrupt settings exceed the seven-byte response.");
        }
        if (data[1] > 1 || data[2] > 1)
        {
            throw new InvalidDataException(
                "Dynamic keystroke interrupt settings contain an invalid enabled or mode value.");
        }

        var keys = new List<byte>(MaxDynamicKeystrokeInterruptKeys);
        for (var index = 3; index < data.Length; index++)
        {
            if (data[index] != 0)
            {
                keys.Add(data[index]);
            }
        }

        return new RazerDynamicKeystrokeInterruptSettings(
            data[0],
            data[1] == 1,
            (RazerDynamicKeystrokeInterruptMode)data[2],
            keys);
    }
}
