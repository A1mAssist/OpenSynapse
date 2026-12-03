using System.Buffers.Binary;

namespace OpenSynapse.Windows.Protocols;

internal sealed record RazerLegacyMouseHardwareSnapshot(ushort ProductId, byte ProfileId, byte[] Data);
internal sealed record RazerLegacyMouseHardwarePlan(
    RazerLegacyMouseHardwareSnapshot Before, RazerLegacyMouseHardwareSnapshot After, IReadOnlyList<byte> Sources);

internal static class RazerLegacyMouseHardwareProtocol
{
    internal const uint ReadP2Ioctl = 0x8888303C;
    internal const uint WriteP2Ioctl = 0x88883024;
    internal const int P2ProfileLength = 72;
    private static readonly byte[] OrochiSources = [1, 2, 3, 4, 5, 8, 9, 0x20, 0x21];

    internal static bool IsOrochi(ushort productId) => productId is 0x0013 or 0x0014;
    internal static bool Supports(ushort productId) => IsOrochi(productId);

    internal static byte SourceForButton(ushort productId, byte button)
    {
        if (IsOrochi(productId))
            return button switch
            {
                1 or 2 or 3 or 4 or 5 or 0x20 or 0x21 => button,
                9 => 8,
                10 => 9,
                _ => throw new ArgumentOutOfRangeException(nameof(button)),
            };
        throw new ArgumentOutOfRangeException(nameof(productId));
    }

    internal static void Validate(RazerLegacyMouseHardwareSnapshot snapshot)
    {
        if (!Supports(snapshot.ProductId) || snapshot.Data is null ||
            snapshot.Data.Length != P2ProfileLength ||
            snapshot.ProfileId is 0 or 255 || snapshot.Data[0] != snapshot.ProfileId)
            throw new ArgumentException("Invalid legacy mouse hardware snapshot.", nameof(snapshot));
    }

    internal static string EncodeSnapshot(RazerLegacyMouseHardwareSnapshot snapshot)
    {
        Validate(snapshot);
        var bytes = new byte[4 + snapshot.Data.Length];
        bytes[0] = 1;
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(1), snapshot.ProductId);
        bytes[3] = snapshot.ProfileId;
        snapshot.Data.CopyTo(bytes, 4);
        return Convert.ToBase64String(bytes);
    }

    internal static RazerLegacyMouseHardwareSnapshot DecodeSnapshot(string encoded)
    {
        byte[] bytes;
        try { bytes = Convert.FromBase64String(encoded); }
        catch (FormatException error) { throw new ArgumentException("Invalid hardware recovery encoding.", nameof(encoded), error); }
        if (bytes.Length < 4 || bytes[0] != 1) throw new ArgumentException("Invalid hardware recovery version.", nameof(encoded));
        var snapshot = new RazerLegacyMouseHardwareSnapshot(
            BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(1)), bytes[3], bytes[4..]);
        Validate(snapshot);
        return snapshot;
    }

    internal static RazerLegacyMouseHardwarePlan Prepare(
        RazerLegacyMouseHardwareSnapshot before, IReadOnlyList<byte[]> records)
    {
        Validate(before);
        var data = before.Data.ToArray();
        var sources = new List<byte>();
        foreach (var record in records)
        {
            if (record.Length != 64) throw new ArgumentException("Invalid native mapping record.", nameof(records));
            if (Read(record, 0) != 0 && Read(record, 0) != before.ProductId ||
                (Read(record, 16) & 0x07FFFFFF) != 0)
                throw new ArgumentException("The P2 mapping belongs to a different device or layer.", nameof(records));
            var type = Read(record, 4);
            var code = Read(record, 12);
            var source = type == 2 && code == 0x73 ? (byte)0x20 :
                type == 2 && code == 0x70 ? (byte)0x21 :
                type == 1 && code is 1 or 2 or 3 or 4 or 5 or 8 or 9 ? (byte)code :
                throw new NotSupportedException("Unknown Orochi hardware input.");
            var (offset, _) = Field(before.ProductId, source);
            // CMappingP2::SetMappings: 4/5 swap rows; extra buttons emit IntlRo/Kana scancodes.
            data[offset + 1] = source is 0x20 or 0x21 ? (byte)49 :
                source == 4 ? (byte)5 : source == 5 ? (byte)4 : source;
            data[offset + 2] = source == 0x20 ? (byte)135 : source == 0x21 ? (byte)136 : (byte)0;
            data[offset + 3] = 0;
            if (sources.Contains(source)) throw new ArgumentException("Duplicate hardware mapping source.", nameof(records));
            sources.Add(source);
        }
        return new(before with { Data = before.Data.ToArray() }, before with { Data = data }, sources);
    }

    internal static (int Offset, int Length) Field(ushort productId, byte source)
    {
        if (IsOrochi(productId))
        {
            var row = source switch { 1 => 0, 2 => 1, 3 => 2, 4 => 4, 5 => 3,
                8 => 7, 9 => 8, 0x20 => 6, 0x21 => 5, _ => -1 };
            if (row >= 0) return (20 + row * 4, 4);
        }
        throw new ArgumentException("Unknown hardware mapping source.", nameof(source));
    }

    internal static void ValidatePlan(RazerLegacyMouseHardwarePlan plan)
    {
        Validate(plan.Before);
        Validate(plan.After);
        if (plan.Before.ProductId != plan.After.ProductId || plan.Before.ProfileId != plan.After.ProfileId ||
            plan.Sources.Distinct().Count() != plan.Sources.Count)
            throw new ArgumentException("Hardware plan changes device, slot or repeats a source.", nameof(plan));
        var allowed = new HashSet<int>();
        foreach (var source in plan.Sources)
        {
            var (offset, length) = Field(plan.Before.ProductId, source);
            // A P2 row's source byte is identity, not an editable action.
            for (var i = 1; i < length; i++) allowed.Add(offset + i);
        }
        for (var i = 0; i < plan.Before.Data.Length; i++)
            if (!allowed.Contains(i) && plan.Before.Data[i] != plan.After.Data[i])
                throw new ArgumentException("Hardware plan changes an unowned source or non-mapping setting.", nameof(plan));
    }

    internal static void ValidateRecovery(RazerLegacyMouseHardwareSnapshot original,
        RazerLegacyMouseHardwareSnapshot expected, IReadOnlyCollection<byte> sources)
    {
        // A partial release may use snapshots that also include the other owned sources.
        ValidatePlan(new(original, expected, OrochiSources));
        if (sources.Distinct().Count() != sources.Count)
            throw new ArgumentException("Duplicate hardware recovery source.", nameof(sources));
        foreach (var source in sources) _ = Field(original.ProductId, source);
    }

    internal static byte[] CreateP2WriteFrame(RazerLegacyMouseHardwareSnapshot snapshot)
    {
        Validate(snapshot);
        var packet = RazerHidP2Protocol.CreateReadProfileDataPacket(snapshot.ProfileId);
        var frame = RazerHidP2Protocol.CreateTransportFrame(packet);
        frame[3] = 0;
        snapshot.Data.CopyTo(frame, 9);
        frame[89] = RazerFeatureReport.CalculateCrc(frame);
        return frame;
    }

    internal static byte[] ParseP2Response(ReadOnlySpan<byte> response, ReadOnlySpan<byte> request)
    {
        // CRzIoctl::GetFeatureP2 decodes status from byte 2; byte 1 is the envelope version.
        if (request.Length != 91 || response.Length != 91 || response[0] != 0 ||
            response[1] != 1 || response[2] != 2 || response[3] != request[3] ||
            response[4] != request[4] || response[5] != request[5] || response[5] > 80 ||
            response[89] != RazerFeatureReport.CalculateCrc(response))
            throw new InvalidDataException("The P2 hardware response status, header or checksum is invalid.");
        var packet = new byte[6 + response[5]];
        packet[0] = response[4];
        packet[1] = response[5];
        packet[2] = response[3];
        packet[3] = response[7];
        packet[4] = response[6];
        packet[5] = response[8];
        response.Slice(9, response[5]).CopyTo(packet.AsSpan(6));
        return packet;
    }

    private static uint Read(byte[] data, int offset) => BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(offset));
}
