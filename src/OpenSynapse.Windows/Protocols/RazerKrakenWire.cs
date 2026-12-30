using OpenSynapse.Core.DevicePacks;

namespace OpenSynapse.Windows.Protocols;

internal static class RazerKrakenWire
{
    internal static readonly PackJson Data = TrustedHidData.Load("razer-kraken").Object("addressed", "base", "lighting40", "v4");

    internal static byte[] Bytes(PackJson field, int min, int max) => field.Array(min, max).Select(value => value.Byte()).ToArray();

    internal static byte[] Frame(int length, ReadOnlySpan<byte> head, ReadOnlySpan<byte> payload = default)
    {
        var report = new byte[length];
        head.CopyTo(report);
        payload.CopyTo(report.AsSpan(head.Length));
        return report;
    }

    internal static HashSet<ushort> Products(PackJson field) => field.Array(1, 64).Select(item => item.HexId()).ToHashSet();

    internal static class V4
    {
        private static readonly PackJson Source = Data["v4"].Object("length", "reportId", "transaction", "transactionOffset", "size",
            "class", "id", "direction", "payload", "general", "wired", "dongle", "donglePids", "checksum", "checksumOffset",
            "connect", "force", "mabel", "brightness", "effect", "effectLength", "command", "responseId", "reply", "status", "success",
            "effects", "row", "intervalMs", "connectMs", "takeoverMs");
        private static readonly int Length = Source["length"].Integer(RazerHidKrakenV4Protocol.ReportLength, RazerHidKrakenV4Protocol.ReportLength),
            Payload = Source["payload"].Integer(8, Length - 8), TransactionOffset = Field("transactionOffset"),
            Size = Field("size"), Class = Field("class"), Id = Field("id"), Direction = Field("direction"),
            ChecksumOffset = Source["checksumOffset"].Integer(Payload + 7, Length - 1),
            Command = Source["command"].Integer(Payload, Payload + 2), ResponseId = Source["responseId"].Integer(Payload, Payload + 2);
        internal static readonly int Status = Field("status"), EffectLength = Source["effectLength"].Integer(0, 2);
        internal static readonly byte Success = Source["success"].Byte();
        private static readonly byte ReportId = Source["reportId"].Byte(), Transaction = Source["transaction"].Byte(),
            Wired = Source["wired"].Byte(), Dongle = Source["dongle"].Byte(), Reply = Source["reply"].Byte();
        internal static readonly byte[] Connect = Bytes(Source["connect"], 3, 3), Force = Bytes(Source["force"], 3, 3),
            Mabel = Bytes(Source["mabel"], 3, 3), Brightness = Bytes(Source["brightness"], 3, 3), Effect = Bytes(Source["effect"], 3, 3);
        private static readonly byte[] General = Bytes(Source["general"], 2, 2);
        private static readonly HidReportChecksum Checksum = HidReportChecksum.ParseXor(Source["checksum"], ChecksumOffset);
        private static readonly HashSet<ushort> Dongles = Products(Source["donglePids"]);
        private static readonly PackJson Codes = Source["effects"].Object("Static", "Breathing", "Spectrum", "Wave", "Starlight", "Fire", "AudioMeter", "Wheel");
        private static readonly Dictionary<RazerChromaEffect, byte> Effects = Codes.Element.EnumerateObject()
            .ToDictionary(entry => Enum.Parse<RazerChromaEffect>(entry.Name), entry => Codes[entry.Name].Byte());
        private static readonly int Colors = Source["row"]["headers"].Array(2, 2)[0].Array(Payload + 1, Length - 3).Length;
        internal static readonly int MaxLeds = (Length - Colors) / 3;
        private static readonly HidRgbRowFrame Row = new(Source["row"], MaxLeds);
        internal static readonly TimeSpan Interval = Delay("intervalMs"), ConnectDelay = Delay("connectMs"), Takeover = Delay("takeoverMs");

        static V4()
        {
            if (new[] { TransactionOffset, Status, Size, Class, Id, Direction }.Distinct().Count() != 6 ||
                Command == ResponseId || Row.Length != Length || Row.PortCount != 2 || Direction != Payload - 1)
                throw Source.Error("invalid-kraken-v4-layout");
            for (var port = 0; port < 2; port++)
            {
                var header = Bytes(Source["row"]["headers"].Array(2, 2)[port], Colors, Colors);
                if (header[0] != ReportId || header[TransactionOffset] != Transaction || header[Direction] != (port == 0 ? Wired : Dongle) ||
                    (header[Class] == General[0] && header[Id] == General[1])) throw Source.Error("invalid-kraken-v4-frame");
            }
        }

        private static int Field(string key) => Source[key].Integer(1, Payload - 1);
        private static TimeSpan Delay(string key) => TimeSpan.FromMilliseconds(Source[key].Integer(1, 5000));
        internal static bool IsDongle(ushort productId) => Dongles.Contains(productId);
        internal static byte Code(RazerChromaEffect effect) => Effects[effect];
        internal static bool ExpectsResponse(ReadOnlySpan<byte> report) =>
            report.Length == Length && report[Class] == General[0] && report[Id] == General[1];
        internal static bool IsConnect(ReadOnlySpan<byte> report) =>
            ExpectsResponse(report) && report.Slice(Payload, Connect.Length).SequenceEqual(Connect);
        internal static bool Matches(ReadOnlySpan<byte> request, ReadOnlySpan<byte> response) =>
            request.Length == Length && response.Length == Length && response[0] == ReportId &&
            response[TransactionOffset] == Transaction && response[Command] == request[Command] && response[ResponseId] == Reply;

        internal static byte[] Encode(ReadOnlySpan<byte> command, ReadOnlySpan<byte> data, bool dongle)
        {
            var report = new byte[Length];
            report[0] = ReportId;
            report[TransactionOffset] = Transaction;
            report[Size] = checked((byte)(command.Length + data.Length + 1));
            report[Class] = General[0];
            report[Id] = General[1];
            report[Direction] = dongle ? Dongle : Wired;
            command.CopyTo(report.AsSpan(Payload));
            data.CopyTo(report.AsSpan(Payload + command.Length));
            report[ChecksumOffset] = Checksum.Calculate(report);
            return report;
        }

        internal static byte[] Frame(RazerHidColor color, int count, bool dongle)
        {
            // The ring buffer is an unchecksummed row. Its last pixels may occupy the normal checksum slot.
            var report = Row.Encode(dongle ? 1 : 0, Enumerable.Repeat(color, count).ToArray(), static c => (c.Red, c.Green, c.Blue));
            report[Size] = checked((byte)(Colors - Direction + count * 3));
            return report;
        }
    }
}
