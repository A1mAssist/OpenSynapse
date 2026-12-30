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

    internal HidIndexedReport(PackJson data)
    {
        data.Object("short", "long", "directAddress", "receiverSlots", "softwareBits", "softwareMax", "address", "index",
            "transaction", "argument", "errorIndex", "rootIndex", "rootFunction", "resolvedIndex", "version");
        Short = HidReportRequest.Parse(data["short"], 1024, null, "u16be");
        Long = HidReportRequest.Parse(data["long"], 1024, null, "u16be");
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
