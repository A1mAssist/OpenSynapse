using System.Buffers.Binary;
using System.Globalization;
using OpenSynapse.Core.DevicePacks;
using OpenSynapse.Windows.Devices;

namespace OpenSynapse.Windows.Protocols;

// The host still selects verified products, driver handles, IOCTLs, ownership and recovery scope.
internal static class RazerLegacyMouseWire
{
    internal static readonly PackJson Data = TrustedHidData.Load("razer-legacy-mouse")
        .Object("deathAdder35g", "table", "record", "orochi", "inputs");

    internal static uint Read(ReadOnlySpan<byte> data, int offset) => BinaryPrimitives.ReadUInt32LittleEndian(data[offset..]);
    internal static void Write(Span<byte> data, int offset, uint value) => BinaryPrimitives.WriteUInt32LittleEndian(data[offset..], value);

    private static int Word(PackJson field, int length)
    {
        var offset = field.Integer(0, length - sizeof(uint));
        return offset % sizeof(uint) == 0 ? offset : throw field.Error("unaligned-dword");
    }

    internal static class Table
    {
        private static readonly PackJson Source = Data["table"].Object("limit", "getLength", "getReplyLength", "setLength", "setReplyLength",
            "classOffset", "commandOffset", "countOffset", "recordsOffset", "class", "get", "set", "replyCount", "replyRecords");
        internal static readonly int Limit = Source["limit"].Integer(1, 512),
            GetLength = Source["getLength"].Integer(16, 64), SetLength = Source["setLength"].Integer(GetLength, 32792),
            GetReplyLength = Source["getReplyLength"].Integer(12, 32784), SetReplyLength = Source["setReplyLength"].Integer(8, 64),
            Records = Source["recordsOffset"].Integer(12, SetLength - Limit * Record.Length),
            ReplyRecords = Source["replyRecords"].Integer(12, GetReplyLength - Limit * Record.Length),
            ReplyCount = Word(Source["replyCount"], ReplyRecords);
        private static readonly int Header = Math.Min(Records, GetLength), Class = Word(Source["classOffset"], Header),
            Command = Word(Source["commandOffset"], Header), Count = Word(Source["countOffset"], Header);
        private static readonly byte ClassId = Source["class"].Byte(), Get = Source["get"].Byte(), Set = Source["set"].Byte();

        static Table()
        {
            if (Class == Command || Command == Count || Count == Class || Get == Set || ReplyCount < 8)
                throw Source.Error("invalid-mapping-table");
        }

        internal static byte[] Request(int? count = null)
        {
            var request = new byte[count.HasValue ? SetLength : GetLength];
            Write(request, Class, ClassId);
            Write(request, Command, count.HasValue ? Set : Get);
            Write(request, Count, (uint)(count ?? Limit));
            return request;
        }
    }

    internal static class Record
    {
        private static readonly PackJson Source = Data["record"].Object("length", "product", "input", "type", "source", "modifier",
            "action", "scan", "flags", "modifiers", "extendedFlag", "extendedPrefix", "layerMask", "notify", "event", "break", "down", "up",
            "breakInputs", "default", "disabled", "button", "dpi", "keyboard", "buttons", "buttonDpi", "buttonOff", "doubleClick", "dpiActions");
        // Driver notifications and persisted recovery records share this ABI.
        internal static readonly int Length = Source["length"].Integer(RazerRzUddProtocol.EventLength, RazerRzUddProtocol.EventLength),
            Product = Word(Source["product"], Length), Input = Word(Source["input"], Length), Type = Word(Source["type"], Length),
            Code = Word(Source["source"], Length), Modifier = Word(Source["modifier"], Length), Action = Word(Source["action"], Length),
            Scan = Source["scan"].Integer(Action, Action + 2), Flags = Source["flags"].Integer(Action, Action + 2),
            Modifiers = Word(Source["modifiers"], Length), ExtendedFlag = Source["extendedFlag"].Integer(1, ushort.MaxValue),
            ExtendedPrefix = Source["extendedPrefix"].Integer(1, ushort.MaxValue);
        internal static readonly uint LayerMask = Hex("layerMask"), Notify = Hex("notify"), Event = Hex("event"),
            Break = Hex("break"), Down = Hex("down"), Up = Hex("up"), Default = Source["default"].Byte(),
            Disabled = Source["disabled"].Byte(), Button = Source["button"].Byte(), Dpi = Source["dpi"].Byte(),
            Keyboard = Source["keyboard"].Byte(), ButtonOff = Source["buttonOff"].Byte(), DoubleClick = Source["doubleClick"].Byte();
        internal static readonly HashSet<uint> BreakInputs = Source["breakInputs"].Array(1, 16).Select(item => (uint)item.Byte()).ToHashSet();
        internal static readonly IReadOnlyDictionary<uint, byte> Buttons = Map("buttons"), ButtonDpi = Map("buttonDpi"), DpiActions = Map("dpiActions");
        internal static readonly IReadOnlyDictionary<byte, uint> NativeDpi = DpiActions.ToDictionary(item => item.Value, item => item.Key);

        static Record()
        {
            if (new[] { Product, Input, Type, Code, Modifier, Action, Modifiers }.Distinct().Count() != 7 ||
                Math.Abs(Scan - Flags) != 2 || (Down & Up) != 0 || Down == 0 || Up == 0 ||
                (LayerMask & (Notify | Down | Up)) != 0 || (Notify & (Down | Up)) != 0 ||
                new[] { Disabled, Button, Dpi, Keyboard, Default }.Distinct().Count() != 5 ||
                !NativeDpi.Keys.ToHashSet().SetEquals([1, 2, 6, 7])) throw Source.Error("invalid-legacy-record");
        }

        private static uint Hex(string name)
        {
            var text = Source[name].Text();
            return text.Length == 8 && uint.TryParse(text, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var value)
                ? value : throw Source[name].Error("expected-dword");
        }

        private static Dictionary<uint, byte> Map(string name) => Source[name].Array(1, 16)
            .Select(entry => entry.Array(2, 2)).ToDictionary(pair => (uint)pair[0].Byte(), pair => pair[1].Byte());
    }

    // [UI button, rzudd source type, source code, default function, ...default action bytes].
    // Order is part of the recovery format; the physical 123/Num switch selects different banks.
    internal static IReadOnlyList<RazerLegacyMouseMappingInput> Inputs(params ReadOnlySpan<string> groups)
    {
        var inputs = new List<RazerLegacyMouseMappingInput>();
        var ids = new HashSet<byte>();
        var sources = new HashSet<(byte, byte)>();
        foreach (var group in groups)
        foreach (var entry in Data["inputs"][group].Array(1, 64))
        {
            var row = entry.Array(4, 9).Select(n => n.Byte()).ToArray();
            if (row[0] == 0 || !ids.Add(row[0]) || !sources.Add((row[1], row[2])) ||
                row[3] is not (RazerHidMappingFunctions.ButtonCode or RazerHidMappingFunctions.KeyCode or
                    RazerHidMappingFunctions.Dpi or RazerLegacyMouseMappingProtocol.PreservedNativeFunction))
                throw entry.Error("invalid-legacy-source");
            inputs.Add(new(row[0], row[1], row[2], row[3], row[4..]));
        }
        return inputs.ToArray();
    }
}
