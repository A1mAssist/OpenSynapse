using OpenSynapse.Core.DevicePacks;

namespace OpenSynapse.Windows.Protocols;

public static partial class RazerBleProtocol30
{
    private static byte[] CreateCommand(byte transactionId, string name, byte param6 = 0, byte? param7 = null,
        ReadOnlySpan<byte> payload = default)
    {
        var (commandClass, commandId, defaultParam7) = Wire.Commands[name];
        return CreateFrame(transactionId, commandClass, commandId, param6, param7 ?? defaultParam7, payload);
    }

    private static bool IsCommand(RazerBleResponse response, string name)
    {
        var command = Wire.Commands[name];
        return response.CommandClass == command.Class && response.CommandId == command.Id;
    }

    private static class Wire
    {
        private static readonly PackJson Data = TrustedHidData.Load("razer-ble30")
            .Object("gatt", "frame", "commands", "layouts", "payloadRules", "polling");
        internal static readonly PackJson Gatt = Data["gatt"].Object("service", "write", "notify");
        internal static readonly PackJson Frame = Data["frame"].Object("requestHeaderLength", "responseHeaderLength",
            "payloadChunkLength", "maxTransaction", "maxPayload", "transactionOffset", "lengthOffset", "lengthType",
            "classOffset", "commandOffset", "param6Offset", "param7Offset", "statusOffset", "status",
            "reservedCommand", "allowZeroLengthStandardReply");
        internal static readonly PackJson Status = Frame["status"].Object("success", "busy", "failure", "unsupported");
        internal static readonly int RequestHeader = Frame["requestHeaderLength"].Integer(8, 255);
        internal static readonly int ResponseHeader = Frame["responseHeaderLength"].Integer(RequestHeader + 1, 255);
        internal static readonly int Transaction = HeaderField("transactionOffset");
        internal static readonly int Size = HeaderField("lengthOffset", 3);
        internal static readonly int Class = HeaderField("classOffset");
        internal static readonly int Command = HeaderField("commandOffset");
        internal static readonly int Param6 = HeaderField("param6Offset");
        internal static readonly int Param7 = HeaderField("param7Offset");
        internal static readonly int StatusOffset = HeaderField("statusOffset");
        internal static readonly byte[] ReservedCommand = Frame["reservedCommand"].Array(3, 3).Select(x => x.Byte()).ToArray();
        internal static readonly bool AllowZeroLengthStandardReply = Frame["allowZeroLengthStandardReply"].Boolean();
        internal static readonly byte[] UnsupportedStatuses = Status["unsupported"].Array(1, 16).Select(x => x.Byte()).ToArray();
        internal static readonly Dictionary<string, (byte Class, byte Id, byte Param7)> Commands = Data["commands"].Element
            .EnumerateObject().ToDictionary(property => property.Name, property =>
            {
                var command = Data["commands"][property.Name].Array(2, 3);
                return (command[0].Byte(), command[1].Byte(), command.Length == 3 ? command[2].Byte() : (byte)0);
            });
        internal static readonly PackJson Polling = Data["polling"].Object("fallback", "rates");

        private static readonly PackJson Layouts = Data["layouts"].Object("edition", "mode", "firmware", "sleep-time",
            "time-to-dim", "effect", "button-write", "button-read", "key-write", "key-read", "dpi", "dpi-stage-header",
            "dpi-stage-record", "debounce", "smart-illumination", "snap-tap-write", "snap-tap-read", "snap-tap-pair", "profile-name");
        internal static readonly PayloadLayout Edition = Layout("edition", ("edition", 1));
        internal static readonly PayloadLayout Mode = Layout("mode", ("mode", 1), ("parameter", 1));
        internal static readonly PayloadLayout Firmware = Layout("firmware", ("major", 1), ("minor", 1), ("internal", 1), ("reserved", 1));
        internal static readonly PayloadLayout SleepTime = Layout("sleep-time", ("minutes", 2));
        internal static readonly PayloadLayout TimeToDim = Layout("time-to-dim", ("enabled", 1), ("seconds", 2), ("percentage", 1));
        internal static readonly PayloadLayout Effect = Layout("effect", ("effect", 1), ("direction", 1), ("rate", 1), ("count", 1));
        internal static readonly PayloadLayout ButtonWrite = Layout("button-write", ("class", 1), ("button", 1), ("mode", 1), ("function", 1), ("size", 1));
        internal static readonly PayloadLayout ButtonRead = Layout("button-read", ("button", 1), ("function", 1), ("size", 1));
        internal static readonly PayloadLayout KeyWrite = Layout("key-write", ("function", 1));
        internal static readonly PayloadLayout KeyRead = Layout("key-read", ("mode", 1), ("function", 1));
        internal static readonly PayloadLayout Dpi = Layout("dpi", ("x", 2), ("y", 2), ("z", 2));
        internal static readonly PayloadLayout StageHeader = Layout("dpi-stage-header", ("active", 1), ("count", 1));
        internal static readonly PayloadLayout StageRecord = Layout("dpi-stage-record", ("index", 1), ("x", 2), ("y", 2), ("z", 2));
        internal static readonly PayloadLayout Debounce = Layout("debounce", ("make", 1), ("makeMask", 1), ("break", 1), ("breakMask", 1));
        internal static readonly PayloadLayout SmartIllumination = Layout("smart-illumination", ("status", 1), ("mode", 1));
        internal static readonly PayloadLayout SnapTapWrite = Layout("snap-tap-write", ("count", 1), ("enabled", 1));
        internal static readonly PayloadLayout SnapTapRead = Layout("snap-tap-read", ("profile", 1), ("count", 1), ("enabled", 1));
        internal static readonly PayloadLayout SnapTapPair = Layout("snap-tap-pair", ("first", 1), ("second", 1), ("mode", 1));
        internal static readonly PayloadLayout ProfileName = Layout("profile-name", ("offset", 2), ("lengthRequested", 2));

        private static readonly PackJson Rules = Data["payloadRules"].Object("dpiStages", "mouseMapping", "keyboardMapping",
            "effects", "snapTap", "haptics", "nameReplyPrefixLength", "percentScale", "serialAsciiMin", "serialAsciiMax");
        private static readonly PackJson StageRules = Rules["dpiStages"].Object("minimum", "maximum", "activeIndexBase",
            "readIndexBase", "writeIndexBase", "writeTrailerLength");
        private static readonly PackJson MouseMapping = Rules["mouseMapping"].Object("maximumMode", "maxData", "readDataOffset", "readDataStride");
        private static readonly PackJson KeyboardMapping = Rules["keyboardMapping"].Object("normalMode", "maxData");
        private static readonly PackJson Effects = Rules["effects"].Object("regionMask", "colorWidth", "maxColors");
        private static readonly PackJson SnapTap = Rules["snapTap"].Object("maxPairs", "writeTrailerLength");
        private static readonly PackJson Haptics = Rules["haptics"].Object("minProfile", "maxProfile", "minStage", "maxStage");
        internal static readonly int MinStages = StageRules["minimum"].Integer(1, 32);
        internal static readonly int MaxStages = StageRules["maximum"].Integer(MinStages, 32);
        internal static readonly int ActiveIndexBase = StageRules["activeIndexBase"].Integer(0, 1);
        internal static readonly int ReadIndexBase = StageRules["readIndexBase"].Integer(0, 1);
        internal static readonly int WriteIndexBase = StageRules["writeIndexBase"].Integer(0, 1);
        internal static readonly int StageTrailer = StageRules["writeTrailerLength"].Integer(0, 32);
        internal static readonly byte MaxMouseMode = MouseMapping["maximumMode"].Byte();
        internal static readonly byte MaxMouseData = MouseMapping["maxData"].Byte();
        internal static readonly int MouseReadData = MouseMapping["readDataOffset"].Integer(ButtonRead.Length, 254);
        internal static readonly int MouseReadStride = MouseMapping["readDataStride"].Integer(1, 254);
        internal static readonly byte NormalKeyboardMode = KeyboardMapping["normalMode"].Byte();
        internal static readonly byte MaxKeyData = KeyboardMapping["maxData"].Byte();
        internal static readonly byte RegionMask = Effects["regionMask"].Byte();
        internal static readonly int ColorWidth = Effects["colorWidth"].Integer(1, 16);
        internal static readonly int MaxColors = Effects["maxColors"].Integer(1, 16);
        internal static readonly byte MaxSnapTapPairs = SnapTap["maxPairs"].Byte();
        internal static readonly int SnapTapTrailer = SnapTap["writeTrailerLength"].Integer(0, 32);
        internal static readonly byte MinHapticProfile = Haptics["minProfile"].Byte();
        internal static readonly int MaxHapticProfile = Haptics["maxProfile"].Integer(MinHapticProfile, byte.MaxValue);
        internal static readonly byte MinHapticStage = Haptics["minStage"].Byte();
        internal static readonly int MaxHapticStage = Haptics["maxStage"].Integer(MinHapticStage, byte.MaxValue);
        internal static readonly int ProfileNameReplyPrefix = Rules["nameReplyPrefixLength"].Integer(0, 254);
        internal static readonly int PercentScale = Rules["percentScale"].Integer(1, byte.MaxValue);
        internal static readonly byte SerialMin = Rules["serialAsciiMin"].Byte();
        internal static readonly byte SerialMax = (byte)Rules["serialAsciiMax"].Integer(SerialMin, 127);

        static Wire()
        {
            Frame["lengthType"].Require("u24le");
            if (new[] { Transaction, Size, Size + 1, Size + 2, Class, Command, Param6, Param7 }.Distinct().Count() != 8 ||
                StatusOffset == Transaction || StatusOffset == Class || StatusOffset == Command ||
                StatusOffset >= Size && StatusOffset < Size + 3)
                throw Frame.Error("overlapping-header-fields");
        }

        internal static Guid Uuid(string name) => Guid.ParseExact(Gatt[name].Text(), "D");

        private static int HeaderField(string name, int width = 1) => Frame[name].Integer(0, RequestHeader - width);

        private static PayloadLayout Layout(string name, params (string Key, int Width)[] fields)
        {
            var layout = Layouts[name].Object(["length", .. fields.Select(field => field.Key)]);
            var length = layout["length"].Integer(1, 254);
            var offsets = new Dictionary<string, int>();
            var occupied = new HashSet<int>();
            foreach (var (key, width) in fields)
            {
                var offset = layout[key].Integer(0, length - width);
                for (var index = offset; index < offset + width; index++)
                    if (!occupied.Add(index)) throw layout[key].Error("overlap");
                offsets.Add(key, offset);
            }
            return new(length, offsets);
        }
    }

    private sealed record PayloadLayout(int Length, IReadOnlyDictionary<string, int> Offsets)
    {
        internal int this[string field] => Offsets[field];

        internal byte[] Encode(params (string Field, byte Value)[] fields)
        {
            var payload = new byte[Length];
            foreach (var (field, value) in fields) payload[this[field]] = value;
            return payload;
        }
    }
}
