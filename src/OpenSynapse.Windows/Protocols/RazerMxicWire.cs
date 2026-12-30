using System.Buffers.Binary;
using OpenSynapse.Core.DevicePacks;

namespace OpenSynapse.Windows.Protocols;

internal enum MxicDialect { Legacy, MabelT1, Class18, ValkyrieT3, Joliet, Protocol40 }

// MXIC and AudioValkyrie share command triplets but not the report envelope.
internal static class RazerMxicWire
{
    internal static readonly PackJson Data = TrustedHidData.Load("razer-mxic").Object(
        "length", "requestCode", "replyCode", "sidetoneMax", "commands", "mxic", "valkyrie", "prefixes", "t3",
        "products", "valkyrieSidetoneAnc", "featureRoutes");
    internal static readonly PackJson WideDefinition = TrustedHidData.Load("razer-protocol40").Object(
        "channel", "lightingTransaction", "responseFields", "selectors", "chroma");
    internal static readonly HidSizedProfile Wide = new(WideDefinition["channel"]), Compact = new(Data["t3"]);
    private static readonly Dictionary<string, HidSizedProfile> Profiles = new() { ["wide"] = Wide, ["compact"] = Compact };
    private static readonly Dictionary<string, HidFeatureRoute> Features = Data["featureRoutes"].Element.EnumerateObject()
        .ToDictionary(row => row.Name, row => new HidFeatureRoute(Data["featureRoutes"][row.Name], Profiles));
    internal static HidFeatureRoute Feature(PackJson name) =>
        Features.GetValueOrDefault(name.Identifier()) ?? throw name.Error("unknown-feature-route");

    internal readonly record struct Product(MxicDialect Dialect, bool Mxic, HidFeatureRoute? Feature, bool Battery, bool WirelessStatus,
        bool Sidetone, bool Eq, bool Dnd, bool Mic, bool Touch, bool SystemMute, bool EqGroup, bool CombinedEqWrite);
    private static readonly Dictionary<ushort, Product> Products = TrustedHidData.Products(Data["products"], ParseProduct);
    internal static Product For(ushort id) => Products.GetValueOrDefault(id);

    private static Product ParseProduct(PackJson row)
    {
        row.Object("ids", "dialect", "feature", "airoha", "battery", "wirelessStatus", "sidetone", "eq", "dnd", "mic",
            "touch", "systemMute", "eqGroup", "combinedEqWrite");
        bool Has(string key) => row.Has(key) && row[key].Boolean();
        var dialect = row["dialect"].Identifier() switch
        {
            "legacy" => MxicDialect.Legacy, "mabel" => MxicDialect.MabelT1, "class18" => MxicDialect.Class18,
            "valkyrie-t3" => MxicDialect.ValkyrieT3, "joliet" => MxicDialect.Joliet, "protocol40" => MxicDialect.Protocol40,
            _ => throw row["dialect"].Error("unknown audio dialect"),
        };
        var feature = row.Has("feature") ? Feature(row["feature"]) : null;
        if (feature is not null && dialect is MxicDialect.Legacy or MxicDialect.MabelT1 ||
            dialect is MxicDialect.ValkyrieT3 or MxicDialect.Joliet && feature?.Profile != Compact ||
            dialect == MxicDialect.Class18 && feature?.Profile != Wide ||
            dialect == MxicDialect.Protocol40 && feature is not null && feature.Profile != Wide ||
            (Has("airoha") || Has("eq") || Has("dnd") || Has("mic") || Has("touch")) && dialect != MxicDialect.Protocol40 ||
            (Has("systemMute") || Has("eqGroup") || Has("wirelessStatus")) && dialect != MxicDialect.Legacy ||
            Has("combinedEqWrite") && dialect != MxicDialect.Joliet)
            throw row.Error("incompatible audio route");
        return new(dialect, Mxic: !Has("airoha"), Feature: feature, Battery: Has("battery"),
            WirelessStatus: Has("wirelessStatus"), Sidetone: Has("sidetone"), Eq: Has("eq"), Dnd: Has("dnd"),
            Mic: Has("mic"), Touch: Has("touch"), SystemMute: Has("systemMute"), EqGroup: Has("eqGroup"),
            CombinedEqWrite: Has("combinedEqWrite"));
    }

    internal static readonly int Length = Data["length"].Integer(16, 255);
    internal static readonly byte SidetoneMax = (byte)Data["sidetoneMax"].Integer(1, 255);
    private static readonly byte RequestCode = Data["requestCode"].Byte(), ReplyCode = Data["replyCode"].Byte();
    private static readonly PackJson Commands = Data["commands"];
    private static readonly Dictionary<string, (byte Id, byte Request, byte Reply)> Triplets = Commands.Element
        .EnumerateObject().ToDictionary(entry => entry.Name, entry =>
        {
            var row = Commands[entry.Name].Object("id", "request", "reply");
            return (row["id"].Byte(), row["request"].Byte(), row["reply"].Byte());
        });
    private static readonly Dictionary<string, byte[]> Prefixes = Data["prefixes"].Element.EnumerateObject()
        .ToDictionary(entry => entry.Name, entry => Data["prefixes"][entry.Name].Array(1, Length)
            .Select(item => item.Byte()).ToArray());

    internal static byte[] Prefix(string name) => Prefixes[name].ToArray();
    internal static byte[] Request(string name)
    {
        var row = Triplets[name];
        return [row.Id, RequestCode, row.Request];
    }

    internal static byte[] Header(string name)
    {
        var row = Triplets[name];
        return [row.Id, ReplyCode, row.Reply];
    }

    private static readonly PackJson Layout = Data["mxic"].Object("standard", "mabel", "lengthOffset", "lengthBias",
        "audioType", "remoteType", "remoteCommand", "statusOffset", "success", "replyOffset", "mabelReplyOffset",
        "mabelLengthOffset", "sync", "headerLength", "sizeLE");
    private static readonly int LengthOffset = Layout["lengthOffset"].Integer(1, Length - 1);
    private static readonly Envelope Standard = ParseEnvelope(Layout["standard"]), Mabel = ParseEnvelope(Layout["mabel"]);
    private static readonly int Capacity = Length - Math.Max(Standard.Header.Length, Mabel.Header.Length);
    private static readonly int LengthBias = Layout["lengthBias"].Integer(0, 255 - Capacity);
    internal static readonly byte AudioType = Layout["audioType"].Byte(), RemoteType = Layout["remoteType"].Byte(),
        RemoteCommand = Layout["remoteCommand"].Byte(), Success = Layout["success"].Byte();
    private static readonly int Reply = Layout["replyOffset"].Integer(1, Length - 1),
        MabelReply = Layout["mabelReplyOffset"].Integer(2, Length - 1),
        MabelLength = Layout["mabelLengthOffset"].Integer(1, MabelReply - 1),
        HeaderLength = Layout["headerLength"].Integer(3, Length - Math.Max(Reply, MabelReply));
    internal static readonly int StatusOffset = Layout["statusOffset"].Integer(1, Reply - 1);
    private static readonly byte[] Sync = Layout["sync"].Array(1, HeaderLength - 2).Select(x => x.Byte()).ToArray();
    private static readonly int Size = Layout["sizeLE"].Integer(Sync.Length, HeaderLength - 2);
    internal static byte MabelId => Mabel.Header[0];
    private sealed record Envelope(byte[] Header, int Type, int Size);

    private static Envelope ParseEnvelope(PackJson json)
    {
        json.Object("header", "typeOffset", "sizeOffset");
        var header = json["header"].Array(4, Length - 1).Select(x => x.Byte()).ToArray();
        var type = json["typeOffset"].Integer(1, header.Length - 1);
        var size = json["sizeOffset"].Integer(1, header.Length - 1);
        if (LengthOffset >= header.Length || type == size || type == LengthOffset || size == LengthOffset ||
            header[type] != 0 || header[size] != 0 || header[LengthOffset] != 0)
            throw json.Error("invalid-envelope-slots");
        return new(header, type, size);
    }

    static RazerMxicWire()
    {
        // The public default argument is part of the existing caller contract.
        if (Standard.Header[0] != RazerMxicHeadsetProtocol.ReportId || MabelId == Standard.Header[0])
            throw Layout.Error("report-id-mismatch");
    }

    private static Envelope Select(byte reportId) => reportId == MabelId ? Mabel : Standard;
    internal static int CommandOffset(byte reportId) => Select(reportId).Header.Length;

    internal static byte[] Encode(byte reportId, byte type, ReadOnlySpan<byte> command, ReadOnlySpan<byte> data)
    {
        // Both dialects enforce the longer header's limit, including the short Mabel variant.
        if (command.Length > Capacity || data.Length > Capacity - command.Length)
            throw new ArgumentException("MXIC command and data exceed the report capacity.");
        var total = command.Length + data.Length;
        var layout = Select(reportId);
        var report = new byte[Length];
        layout.Header.CopyTo(report, 0);
        report[0] = reportId;
        report[LengthOffset] = (byte)(total + LengthBias);
        report[layout.Type] = type;
        report[layout.Size] = (byte)total;
        command.CopyTo(report.AsSpan(layout.Header.Length));
        data.CopyTo(report.AsSpan(layout.Header.Length + command.Length));
        return report;
    }

    internal static bool TryRead(ReadOnlySpan<byte> report, byte id, ReadOnlySpan<byte> expected,
        out byte[] value, out int remaining)
    {
        value = [];
        remaining = 0;
        var mabel = id == MabelId;
        var start = mabel ? MabelReply : Reply;
        if (report.Length < start || report[0] != id) return false;
        var packet = report[start..];
        if (mabel)
        {
            if (report[MabelLength] > packet.Length) return false;
            packet = packet[..report[MabelLength]];
        }
        while (packet.Length >= HeaderLength)
        {
            // Only the standard stream allows unrelated bytes between PI records.
            if (!packet.StartsWith(Sync))
            {
                if (mabel) return false;
                packet = packet[1..];
                continue;
            }
            var length = BinaryPrimitives.ReadUInt16LittleEndian(packet[Size..]);
            packet = packet[HeaderLength..];
            if (length > packet.Length && !mabel) return false;
            var data = packet[..Math.Min(length, packet.Length)];
            if (data.StartsWith(expected))
            {
                remaining = length - data.Length;
                if (remaining > Length - MabelReply) return false;
                value = data[expected.Length..].ToArray();
                return true;
            }
            packet = packet[data.Length..];
        }
        return false;
    }

    internal static bool TryContinue(ReadOnlySpan<byte> report, byte[] pending, int remaining, out byte[] value)
    {
        value = [];
        if (remaining < 1 || remaining > Length - MabelReply || report.Length < MabelReply + remaining ||
            report[0] != MabelId || report[MabelLength] != remaining) return false;
        value = [.. pending, .. report.Slice(MabelReply, remaining)];
        return true;
    }
}
