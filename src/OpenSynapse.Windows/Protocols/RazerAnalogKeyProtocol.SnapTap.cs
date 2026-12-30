using OpenSynapse.Core.Devices;

namespace OpenSynapse.Windows.Protocols;

public readonly record struct RazerAnalogSnapTapPair(byte KeyId1, byte KeyId2, byte Mode);

public sealed record RazerAnalogSnapTapState(
    byte ProfileId,
    bool Enabled,
    IReadOnlyList<RazerAnalogSnapTapPair> Pairs);

public static partial class RazerAnalogKeyProtocol
{
    public static int MaxSnapTapPairs => RazerAnalogWire.SnapTap.MaxRows;

    internal static void ValidateSnapTap(AnalogKeyboardLayout? layout, bool enabled,
        IReadOnlyList<RazerAnalogSnapTapPair> pairs, bool legacy = false)
    {
        ArgumentNullException.ThrowIfNull(pairs);
        if (pairs.Count > (legacy ? 1 : MaxSnapTapPairs))
            throw new ArgumentOutOfRangeException(nameof(pairs), "The device cannot store this many Snap Tap pairs.");
        if (enabled && pairs.Count == 0)
            throw new ArgumentException("Snap Tap requires a pair before it can be enabled.", nameof(pairs));
        var used = new HashSet<byte>();
        foreach (var pair in pairs)
        {
            if (legacy && pair.Mode != 0)
                throw new NotSupportedException("This device supports only last-input-priority Snap Tap.");
            if (pair.Mode > 4) throw new ArgumentOutOfRangeException(nameof(pairs));
            if (pair.KeyId1 == 0 || pair.KeyId2 == 0 || !used.Add(pair.KeyId1) || !used.Add(pair.KeyId2) ||
                layout is not null && (!layout.CanSnapTap(pair.KeyId1) || !layout.CanSnapTap(pair.KeyId2)))
                throw new ArgumentException("Snap Tap requires distinct keys on this keyboard.", nameof(pairs));
        }
    }

    internal static void ValidateSnapTapReply(AnalogKeyboardLayout? layout, byte profile,
        RazerAnalogSnapTapState state, bool legacy = false)
    {
        if (state.ProfileId != profile) throw new InvalidDataException("Snap Tap returned a different onboard profile.");
        // Legacy kill-switch firmware can report enabled with an empty pair.
        if (legacy && state.Pairs.Count == 0) return;
        try { ValidateSnapTap(layout, state.Enabled, state.Pairs, legacy); }
        catch (ArgumentException error) { throw new InvalidDataException("Invalid Snap Tap pair or mode.", error); }
    }

    public static byte[] CreateGetAnalogSnapTapRequest(byte transactionId, byte profileId) =>
        RazerAnalogWire.SnapTap.Get(transactionId, [profileId]);

    public static byte[] CreateSetAnalogSnapTapRequest(
        byte transactionId, byte profileId, bool enabled, IReadOnlyList<RazerAnalogSnapTapPair> pairs)
    {
        ArgumentNullException.ThrowIfNull(pairs);
        var command = RazerAnalogWire.SnapTap;
        if (pairs.Count > command.MaxRows)
            throw new ArgumentOutOfRangeException(nameof(pairs), $"At most {command.MaxRows} pairs fit.");
        var data = command.Payload([profileId, (byte)pairs.Count, Flag(enabled)], pairs.Count);
        for (var i = 0; i < pairs.Count; i++)
        {
            var row = data.AsSpan(command.Offset(i), command.Stride);
            row[command.Row[0]] = pairs[i].KeyId1;
            row[command.Row[1]] = pairs[i].KeyId2;
            row[command.Row[2]] = pairs[i].Mode;
        }
        return command.Request(transactionId, true, data);
    }

    public static RazerAnalogSnapTapState ParseAnalogSnapTap(ReadOnlySpan<byte> response)
    {
        var command = RazerAnalogWire.SnapTap;
        var data = command.Read(response);
        var count = data[command.Header[1]];
        if (count > command.MaxRows || data.Length < command.Offset(count))
            throw new InvalidDataException("Razer response has a malformed Snap Tap record.");

        var pairs = new RazerAnalogSnapTapPair[count];
        for (var i = 0; i < count; i++)
        {
            var row = data.Slice(command.Offset(i), command.Stride);
            pairs[i] = new(row[command.Row[0]], row[command.Row[1]], row[command.Row[2]]);
        }
        return new(data[command.Header[0]], data[command.Header[2]] != 0, pairs);
    }
}
