using OpenSynapse.Core.DevicePacks;
using Record = OpenSynapse.Windows.Protocols.RazerLegacyMouseWire.Record;
using static OpenSynapse.Windows.Protocols.RazerLegacyMouseWire;
using System.Buffers.Binary;

namespace OpenSynapse.Windows.Protocols;

internal sealed record RazerLegacyMouseHardwareSnapshot(ushort ProductId, byte ProfileId, byte[] Data);
internal sealed record RazerLegacyMouseHardwarePlan(
    RazerLegacyMouseHardwareSnapshot Before, RazerLegacyMouseHardwareSnapshot After, IReadOnlyList<byte> Sources);

internal static class RazerLegacyMouseHardwareProtocol
{
    internal const uint ReadP2Ioctl = 0x8888303C;
    internal const uint WriteP2Ioctl = 0x88883024;
    private static readonly PackJson Layout = Data["orochi"].Object("profile", "start", "stride", "settleMs", "rows");
    private static readonly int Stride = Layout["stride"].Integer(4, 4),
        Start = Layout["start"].Integer(1, RazerHidP2Protocol.ProfileDataLength - 9 * Stride),
        Profile = Layout["profile"].Integer(0, Start - 1);
    internal static readonly int SettleMs = Layout["settleMs"].Integer(500, 5000);
    // CMappingP2 swaps rows 4/5 and emits IntlRo/Kana scancodes for extra buttons.
    // [button, hardware source, ...action bytes]; the first byte of a firmware row is immutable.
    private static readonly Row[] Rows = Layout["rows"].Array(9, 9).Select((entry, row) =>
    {
        var values = entry.Array(Stride + 1, Stride + 1).Select(field => field.Byte()).ToArray();
        return new Row(values[0], values[1], Start + row * Stride, values[2..]);
    }).ToArray();
    private sealed record Row(byte Button, byte Source, int Offset, byte[] Action);
    private static readonly Dictionary<byte, Row> ByButton = Rows.ToDictionary(row => row.Button),
        BySource = Rows.ToDictionary(row => row.Source);
    private static readonly byte[] OrochiSources = BySource.Keys.ToArray();

    static RazerLegacyMouseHardwareProtocol()
    {
        foreach (var product in RazerLegacyMouseMappingCatalog.Products.Where(product => IsOrochi(product.ProductId)))
            if (!ByButton.Keys.ToHashSet().SetEquals(product.Inputs.Select(input => input.ButtonId)))
                throw Layout.Error("orochi-source-mismatch");
    }

    internal static bool IsOrochi(ushort productId) => productId is 0x0013 or 0x0014;
    internal static bool Supports(ushort productId) => IsOrochi(productId);

    internal static byte SourceForButton(ushort productId, byte button)
    {
        if (!IsOrochi(productId)) throw new ArgumentOutOfRangeException(nameof(productId));
        return ByButton.TryGetValue(button, out var row) ? row.Source : throw new ArgumentOutOfRangeException(nameof(button));
    }

    internal static void Validate(RazerLegacyMouseHardwareSnapshot snapshot)
    {
        if (!Supports(snapshot.ProductId) || snapshot.Data is null ||
            snapshot.Data.Length != RazerHidP2Protocol.ProfileDataLength ||
            snapshot.ProfileId is 0 or 255 || snapshot.Data[Profile] != snapshot.ProfileId)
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
        var protocol = RazerLegacyMouseMappingProtocol.ForProduct(before.ProductId);
        foreach (var record in records)
        {
            if (record.Length != Record.Length) throw new ArgumentException("Invalid native mapping record.", nameof(records));
            var pid = Read(record, Record.Product);
            if ((pid != 0 && pid != before.ProductId) || (Read(record, Record.Modifier) & Record.LayerMask) != 0)
                throw new ArgumentException("The P2 mapping belongs to a different device or layer.", nameof(records));
            if (!protocol.TryGetButton(record, out var button) || !ByButton.TryGetValue(button, out var row))
                throw new NotSupportedException("Unknown Orochi hardware input.");
            if (sources.Contains(row.Source)) throw new ArgumentException("Duplicate hardware mapping source.", nameof(records));
            row.Action.CopyTo(data, row.Offset + 1);
            sources.Add(row.Source);
        }
        return new(before with { Data = before.Data.ToArray() }, before with { Data = data }, sources);
    }

    internal static (int Offset, int Length) Field(ushort productId, byte source)
    {
        if (IsOrochi(productId) && BySource.TryGetValue(source, out var row)) return (row.Offset, Stride);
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
        return RazerHidP2Protocol.CreateLegacyWriteFrame(snapshot.Data);
    }

    // CRzIoctl::GetFeatureP2 uses a different status field from the read-only probe.
    internal static byte[] ParseP2Response(ReadOnlySpan<byte> response, ReadOnlySpan<byte> request) =>
        RazerHidP2Protocol.ParseLegacyReply(response, request);
}
