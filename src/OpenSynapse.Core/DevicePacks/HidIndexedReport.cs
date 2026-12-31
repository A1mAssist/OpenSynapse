namespace OpenSynapse.Core.DevicePacks;

// An indexed command echoes the address, resolved index and function/software transaction.
// Resolving the feature and tracking the lifetime of its index belong to the exchange.
internal sealed class HidIndexedReport
{
    internal HidReportRequest Short { get; }
    internal HidReportRequest Long { get; }
    internal byte ShortId { get; }
    internal byte LongId { get; }
    internal byte DirectAddress { get; }
    internal int SoftwareMax { get; }
    internal int Address { get; }
    internal int Index { get; }
    internal int Transaction { get; }
    internal int Argument { get; }
    internal byte ErrorIndex { get; }
    internal byte RootIndex { get; }
    internal byte RootFunction { get; }
    internal int ResolvedIndex { get; }
    internal int Version { get; }
    private readonly int _slots, _softwareBits;

    private readonly string _errors;
    internal string Error(string reason) => _errors + "." + reason;

    internal void CheckSequence(int first, int count, PackJson source)
    {
        if (first + count > (1 << _softwareBits)) throw source.Error("transaction-overflow");
    }

    internal HidIndexedReport(PackJson data)
    {
        data.Object("errors", "short", "long", "directAddress", "receiverSlots", "softwareBits", "softwareMax", "address", "index",
            "transaction", "argument", "errorIndex", "rootIndex", "rootFunction", "resolvedIndex", "version");
        _errors = data.Has("errors") ? data["errors"].Identifier() : "response";
        Short = HidReportRequest.Parse(data["short"], 65, null, "u16be");
        Long = HidReportRequest.Parse(data["long"], 65, null, "u16be");
        ShortId = Short.Encode()[0];
        LongId = Long.Encode()[0];
        DirectAddress = data["directAddress"].Byte();
        _slots = data["receiverSlots"].Integer(1, DirectAddress - 1);
        _softwareBits = data["softwareBits"].Integer(1, 7);
        SoftwareMax = data["softwareMax"].Integer(1, (1 << _softwareBits) - 1);
        Argument = data["argument"].Integer(4, Short.Length - 2);
        Address = data["address"].Integer(1, Argument - 1);
        Index = data["index"].Integer(1, Argument - 1);
        Transaction = data["transaction"].Integer(1, Argument - 1);
        ErrorIndex = data["errorIndex"].Byte();
        RootIndex = data["rootIndex"].Byte();
        RootFunction = Function(data["rootFunction"]);
        ResolvedIndex = data["resolvedIndex"].Integer(Argument, Short.Length - 1);
        Version = data["version"].Integer(Argument, Short.Length - 1);
        if (Short.Length >= Long.Length || ShortId == LongId || ErrorIndex == RootIndex || ResolvedIndex == Version ||
            Address == Index || Address == Transaction || Index == Transaction ||
            data["short"]["input"]["offset"].Byte() != Argument || data["long"]["input"]["offset"].Byte() != Argument)
            throw data.Error("indexed-report-layout");
    }

    internal bool Receiver(byte address) => address >= 1 && address <= _slots;
    internal byte Function(PackJson value) => (byte)value.Integer(0, byte.MaxValue >> _softwareBits);

    internal HidReportSequence Resolve(HidReportRequest report, byte address, int software, ushort feature, byte maxVersion)
    {
        var bytes = Encode(report, address, RootIndex, RootFunction, software, feature);
        return HidReportSequence.Single(Query(new(bytes, null, null, false)), (state, response) =>
        {
            var index = response[ResolvedIndex];
            if (index == RootIndex || index == ErrorIndex || !state.ReserveIndex(index))
                throw new InvalidDataException(Error("feature-index"));
            if (response[Version] > maxVersion) throw new InvalidDataException(Error("feature-version"));
        });
    }

    internal HidReportExchange Query(HidReportRequest request) => new(request, Short.Length,
        new Dictionary<int, byte>(), null, Long.Length, null, validateHeader: Check);

    private void Check(byte[] request, byte[] response)
    {
        var id = response.Length == Short.Length ? ShortId :
            response.Length == Long.Length ? LongId : throw new InvalidDataException(Error("length"));
        if (response[0] != id || response.Length < request.Length) throw new InvalidDataException(Error("report"));
        if (response[Address] != request[Address]) throw new InvalidDataException(Error("address"));
        if (response[Index] == ErrorIndex) throw new InvalidDataException(Error("error"));
        if (response[Index] != request[Index] || response[Transaction] != request[Transaction])
            throw new InvalidDataException(Error("transaction"));
    }

    internal byte[] Encode(HidReportRequest report, byte address, byte index, byte function, int software, ushort feature)
    {
        if (software >= (1 << _softwareBits)) throw new ArgumentOutOfRangeException(nameof(software));
        var bytes = report.Encode(value: feature);
        bytes[Address] = address;
        bytes[Index] = index;
        bytes[Transaction] = (byte)((function << _softwareBits) | software);
        return bytes;
    }
}
