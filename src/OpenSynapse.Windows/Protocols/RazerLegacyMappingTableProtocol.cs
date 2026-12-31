using static OpenSynapse.Windows.Protocols.RazerLegacyMouseWire;

namespace OpenSynapse.Windows.Protocols;

internal delegate bool RazerLegacyMappingSourceParser(ReadOnlySpan<byte> record, out byte source);

// The rzudd driver _MAPPINGINFO_ table only; P2/hardware mapping branches need their own adapters.
internal sealed class RazerLegacyMappingTableProtocol(IReadOnlyList<byte> sources,
    RazerLegacyMappingSourceParser tryGetSource, Func<byte, byte[]> defaultRecord,
    Func<byte[], byte, bool> isManagedRecord)
{
    internal static int RecordLength => Record.Length;
    internal static int MaximumRecords => Table.Limit;
    internal static int GetReplyLength => Table.GetReplyLength;
    internal static int SetReplyLength => Table.SetReplyLength;

    internal static byte[] CreateRecord(ushort productId, uint inputType, uint source, uint mappingType, uint modifier)
    {
        var record = new byte[RecordLength];
        Write(record, Record.Product, productId);
        Write(record, Record.Input, inputType);
        Write(record, Record.Type, mappingType);
        Write(record, Record.Code, source);
        Write(record, Record.Modifier, modifier);
        return record;
    }

    internal static byte[] GetMappingsRequest() => Table.Request();

    internal static IReadOnlyList<byte[]> ParseMappings(ReadOnlySpan<byte> reply)
    {
        RazerRzUddProtocol.CheckStatus(reply, "Legacy mapping");
        if (reply.Length < Table.ReplyRecords) throw new InvalidDataException("The legacy mapping reply is truncated.");
        var count = Read(reply, Table.ReplyCount);
        if (count > MaximumRecords || reply.Length < Table.ReplyRecords + count * RecordLength)
            throw new InvalidDataException("The legacy mapping count is invalid.");
        var records = new List<byte[]>((int)count);
        for (var i = 0; i < count; i++) records.Add(reply.Slice(Table.ReplyRecords + i * RecordLength, RecordLength).ToArray());
        return records;
    }

    internal static byte[] SetMappingsRequest(IReadOnlyList<byte[]> records)
    {
        if (records.Count == 0 || records.Count > MaximumRecords || records.Any(record => record.Length != RecordLength))
            throw new ArgumentException("Invalid legacy mapping records.", nameof(records));
        var request = Table.Request(records.Count);
        for (var i = 0; i < records.Count; i++) records[i].CopyTo(request, Table.Records + i * RecordLength);
        return request;
    }

    internal byte[] Find(IReadOnlyList<byte[]> records, byte source)
    {
        var matches = records.Where(record => tryGetSource(record, out var found) && found == source).ToArray();
        if (matches.Length > 1) throw new InvalidDataException("The legacy mapping source is ambiguous.");
        return matches.SingleOrDefault()?.ToArray() ?? defaultRecord(source);
    }

    internal void VerifyReadback(IReadOnlyList<byte[]> expectedRecords, IReadOnlyList<byte[]> actualRecords)
    {
        foreach (var expected in expectedRecords)
            if (!tryGetSource(expected, out var source) || !Find(actualRecords, source).AsSpan().SequenceEqual(expected))
                throw new IOException("Legacy mapping readback did not match the requested assignment.");
    }

    internal string EncodeSnapshot(IReadOnlyList<byte[]> records)
    {
        var snapshot = Convert.ToBase64String(sources.SelectMany(source => Find(records, source)).ToArray());
        try { _ = DecodeSnapshot(snapshot); }
        catch (ArgumentException error) { throw new InvalidDataException("The native legacy mappings cannot be safely restored.", error); }
        return snapshot;
    }

    internal IReadOnlyList<byte[]> DecodeSnapshot(string snapshot)
    {
        var data = DecodeBase64(snapshot);
        if (data.Length != sources.Count * RecordLength) throw new ArgumentException("Invalid legacy mapping recovery length.");
        var records = new List<byte[]>();
        for (var i = 0; i < sources.Count; i++)
        {
            var record = data.AsSpan(i * RecordLength, RecordLength).ToArray();
            if (!tryGetSource(record, out var source) || source != sources[i] || Read(record, Record.Type) is > 16)
                throw new ArgumentException("Invalid legacy mapping recovery source or assignment.");
            records.Add(record);
        }
        return records;
    }

    internal string EncodeOwnedMappings(IReadOnlyList<byte[]> records)
    {
        ValidateOwnedMappings(records);
        return Convert.ToBase64String(records.SelectMany(record => record).ToArray());
    }

    internal IReadOnlyList<byte[]> DecodeOwnedMappings(string snapshot)
    {
        var data = DecodeBase64(snapshot);
        if (data.Length > sources.Count * 2 * RecordLength || data.Length % RecordLength != 0)
            throw new ArgumentException("Invalid legacy owned mapping recovery length.", nameof(snapshot));
        var records = new List<byte[]>();
        for (var offset = 0; offset < data.Length; offset += RecordLength)
            records.Add(data.AsSpan(offset, RecordLength).ToArray());
        ValidateOwnedMappings(records);
        return records;
    }

    internal void ValidateOwnedMappings(IReadOnlyList<byte[]> records)
    {
        if (records.Count > sources.Count * 2) throw new ArgumentException("Too many legacy owned mappings.", nameof(records));
        var seen = new Dictionary<byte, List<byte[]>>();
        foreach (var record in records)
        {
            if (record is null || record.Length != RecordLength || !tryGetSource(record, out var source) ||
                !sources.Contains(source) || !isManagedRecord(record, source))
                throw new ArgumentException("Invalid legacy owned mapping source or assignment.", nameof(records));
            if (!seen.TryGetValue(source, out var previous)) seen[source] = previous = [];
            if (previous.Count == 2 || previous.Any(value => value.AsSpan().SequenceEqual(record)))
                throw new ArgumentException("Duplicate or excessive legacy owned mappings for one source.", nameof(records));
            previous.Add(record);
        }
    }

    internal IReadOnlyList<byte[]> SelectRestoreRecords(IReadOnlyList<byte[]> originals, IReadOnlyList<byte[]> current,
        IReadOnlyCollection<byte>? selectedSources, IReadOnlyList<byte[]>? expectedInstalled) => originals.Where(record =>
        {
            if (!tryGetSource(record, out var source) || (selectedSources is not null && !selectedSources.Contains(source)))
                return false;
            var expected = expectedInstalled?.Where(candidate =>
                tryGetSource(candidate, out var ownedSource) && ownedSource == source).ToArray();
            if (expected is { Length: 0 }) return false;
            var actual = Find(current, source);
            return expected is null ? isManagedRecord(actual, source) : expected.Any(candidate => actual.AsSpan().SequenceEqual(candidate));
        }).ToArray();

    private static byte[] DecodeBase64(string snapshot)
    {
        try { return Convert.FromBase64String(snapshot); }
        catch (FormatException error) { throw new ArgumentException("Invalid legacy mapping recovery data.", nameof(snapshot), error); }
    }

}
