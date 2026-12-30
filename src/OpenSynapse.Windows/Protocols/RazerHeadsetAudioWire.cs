using OpenSynapse.Core.DevicePacks;

namespace OpenSynapse.Windows.Protocols;

/// <summary>Headset and microphone fields within the existing feature-91 and short protocol-25 envelopes.</summary>
internal static class RazerHeadsetAudioWire
{
    private static readonly PackJson Data = TrustedHidData.Load("razer-headset-audio").Object(
        "commands", "transactionMax", "scalar", "array", "identity", "parametricEq", "compressor", "io");
    private static readonly PackJson Source = Data["commands"];
    private static readonly Dictionary<string, HidFeatureCommand> Commands = Source.Element.EnumerateObject()
        .ToDictionary(entry => entry.Name, entry => HidFeatureCommand.Parse(Source[entry.Name]));
    internal static HidFeatureCommand Command(string name) => Commands.TryGetValue(name, out var command)
        ? command : RazerProtocol25FeatureProtocol.Command(name);
    internal static readonly byte TransactionMax = (byte)Data["transactionMax"].Integer(1, byte.MaxValue);

    private static readonly PackJson Scalar = Data["scalar"].Object("profile", "value", "extra");
    internal static readonly int Profile = Scalar["profile"].Integer(0, Command("anc").Size - 1),
        Value = Scalar["value"].Integer(Profile + 1, Command("limiter").Size - 1),
        Extra = Scalar["extra"].Integer(Value + 1, Command("reverb").Size - 1);
    private static readonly PackJson ArrayHeader = Data["array"].Object("profile", "first");
    internal static readonly int ArrayProfile = ArrayHeader["profile"].Integer(0, 79),
        First = ArrayHeader["first"].Integer(ArrayProfile + 1, 80);

    private static readonly PackJson Identity = Data["identity"].Object("major", "minor", "serialLength", "serialStart", "edition", "batteryValue");
    internal static readonly int Major = Identity["major"].Integer(0, Command("firmware").Size - 1),
        Minor = Identity["minor"].Integer(0, Command("firmware").Size - 1),
        SerialLength = Identity["serialLength"].Integer(0, Command("serial").Size - 1),
        SerialStart = Identity["serialStart"].Integer(SerialLength + 1, Command("serial").Size - 1),
        SerialCapacity = Command("serial").Size - SerialStart,
        Edition = Identity["edition"].Integer(0, Command("edition").Size - 1),
        Battery = Identity["batteryValue"].Integer(0, Command("battery").Size - 1);

    internal static class Eq
    {
        private static readonly PackJson Fields = Data["parametricEq"].Object("profile", "direction", "index", "status", "frequencyBE", "gain", "q", "filter");
        private static readonly int Size = Command("peq").Size;
        internal static readonly int Profile = Fields["profile"].Integer(0, Size - 1), Direction = Fields["direction"].Integer(0, Size - 1),
            Index = Fields["index"].Integer(0, Size - 1), Status = Fields["status"].Integer(0, Size - 1),
            Frequency = Fields["frequencyBE"].Integer(0, Size - 2), Gain = Fields["gain"].Integer(0, Size - 1),
            Q = Fields["q"].Integer(0, Size - 1), Filter = Fields["filter"].Integer(0, Size - 1);

        static Eq()
        {
            if (Size != Command("set-peq").Size) throw Fields.Error("size-mismatch");
            CheckOffsets(Fields, Profile, Direction, Index, Status, Frequency, Frequency + 1, Gain, Q, Filter);
        }
    }

    internal static class Compressor
    {
        private static readonly PackJson Fields = Data["compressor"].Object("profile", "mode", "db", "ratioBE", "attackBE", "releaseBE");
        private static readonly int Size = Command("compressor").Size;
        internal static readonly int Profile = Fields["profile"].Integer(0, Size - 1), Mode = Fields["mode"].Integer(0, Size - 1),
            Db = Fields["db"].Integer(0, Size - 1), Ratio = Fields["ratioBE"].Integer(0, Size - 2),
            Attack = Fields["attackBE"].Integer(0, Size - 2), Release = Fields["releaseBE"].Integer(0, Size - 2);

        static Compressor()
        {
            if (Size != Command("set-compressor").Size) throw Fields.Error("size-mismatch");
            CheckOffsets(Fields, Profile, Mode, Db, Ratio, Ratio + 1, Attack, Attack + 1, Release, Release + 1);
        }
    }

    internal static class Io
    {
        private static readonly PackJson Fields = Data["io"].Object("shortLength", "headphone", "usb", "aux", "spdif", "bluetooth");
        internal static readonly int Full = Command("audio-io-status").Size, Compact = Fields["shortLength"].Integer(3, Full - 2),
            Headphone = Fields["headphone"].Integer(0, Compact - 1), Usb = Fields["usb"].Integer(0, Compact - 1),
            Aux = Fields["aux"].Integer(0, Compact - 1), Spdif = Fields["spdif"].Integer(Compact, Full - 1),
            Bluetooth = Fields["bluetooth"].Integer(Compact, Full - 1);

        static Io() => CheckOffsets(Fields, Headphone, Usb, Aux, Spdif, Bluetooth);
    }

    static RazerHeadsetAudioWire()
    {
        CheckOffsets(Identity, Major, Minor);
        if (First + RazerHeadsetAudioProtocol.ParametricEqStatusCount != Command("peq-status").Size ||
            Command("peq-status").Size != Command("set-peq-status").Size ||
            First + RazerHeadsetAudioProtocol.TenBandCount != Command("set-eq-10-band").Size ||
            First + RazerHeadsetAudioProtocol.EightBandCount != Command("set-eq-8-band").Size)
            throw ArrayHeader.Error("audio-array-size");
    }

    private static void CheckOffsets(PackJson fields, params int[] offsets)
    {
        if (offsets.Distinct().Count() != offsets.Length) throw fields.Error("overlap");
    }

    internal static byte[] ScalarRequest(byte transaction, string name, byte profile, byte? value = null, byte? extra = null)
    {
        var command = Command(name);
        Span<byte> payload = stackalloc byte[command.Size];
        payload.Clear();
        payload[Profile] = profile;
        if (value is { } v) payload[Value] = v;
        if (extra is { } e) payload[Extra] = e;
        return RazerFeatureReport.CreateRequest(transaction, command, payload);
    }

    internal static byte[] ArrayRequest(byte transaction, string name, byte profile, ReadOnlySpan<byte> values = default)
    {
        var command = Command(name);
        var bytes = new byte[command.Size];
        bytes[ArrayProfile] = profile;
        values.CopyTo(bytes.AsSpan(First));
        return RazerFeatureReport.CreateRequest(transaction, command, bytes);
    }
}
