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
    public static int MaxDynamicKeystrokeInterruptKeys => RazerAnalogWire.Interrupt.MaxRows;

    public static byte[] CreateGetDynamicKeystrokeInterruptsRequest(byte transactionId, byte profileId) =>
        RazerAnalogWire.Interrupt.Get(transactionId, [profileId]);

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

        var command = RazerAnalogWire.Interrupt;
        var data = command.Payload([profileId, Flag(enabled), (byte)mode], keyIds.Count);
        for (var i = 0; i < keyIds.Count; i++) data[command.Offset(i) + command.Row[0]] = keyIds[i];
        return command.Request(transactionId, true, data);
    }

    public static RazerDynamicKeystrokeInterruptSettings ParseDynamicKeystrokeInterrupts(ReadOnlySpan<byte> response)
    {
        var command = RazerAnalogWire.Interrupt;
        var data = command.Read(response);
        if (data.Length > command.Capacity)
            throw new InvalidDataException("Dynamic keystroke interrupt settings exceed the response capacity.");
        var enabled = data[command.Header[1]];
        var mode = (RazerDynamicKeystrokeInterruptMode)data[command.Header[2]];
        if (enabled > 1 || !Enum.IsDefined(mode))
            throw new InvalidDataException("Dynamic keystroke interrupt settings contain an invalid enabled or mode value.");

        var keys = new List<byte>(command.MaxRows);
        for (var offset = command.Header.Length + command.Row[0]; offset < data.Length; offset += command.Stride)
            if (data[offset] != 0) keys.Add(data[offset]);
        return new(data[command.Header[0]], enabled == 1, mode, keys);
    }
}
