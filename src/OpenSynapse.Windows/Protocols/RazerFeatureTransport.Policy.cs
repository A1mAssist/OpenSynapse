using OpenSynapse.Core.DevicePacks;
using static OpenSynapse.Windows.Protocols.RazerFeatureReport;

namespace OpenSynapse.Windows.Protocols;

public sealed partial class RazerFeatureTransport
{
    private static readonly PackJson Policy = TrustedHidData.Load("razer-feature-transport")
        .Object("transactions", "replies", "retry", "foreignLighting");

    private static readonly HidTransactionRules Routing = new(Policy["transactions"],
        Enum.GetValues<CatalogFact>().ToDictionary(fact => fact.ToString().ToLowerInvariant(), fact => (ulong)fact));

    private static readonly HidFeatureReplyRules Replies = new(Frame, Policy["replies"]);

    private static class Reply
    {
        private static readonly PackJson Retry = Policy["retry"].Object("queryAttempts", "readAttempts", "foreignReads", "getMask",
            "readMs", "queryMs", "keyboardRowMs");
        internal static readonly int Queries = Retry["queryAttempts"].Integer(1, 5), Reads = Retry["readAttempts"].Integer(1, 10),
            ForeignReads = Retry["foreignReads"].Integer(Reads, 16);
        internal static readonly TimeSpan ReadDelay = Delay("readMs"), QueryDelay = Delay("queryMs"), RowDelay = Delay("keyboardRowMs");
        private static readonly byte GetMask = (byte)Retry["getMask"].Integer(1, byte.MaxValue);
        private static TimeSpan Delay(string key) => TimeSpan.FromMilliseconds(Retry[key].Integer(1, 100));
        internal static bool IsGet(ReadOnlySpan<byte> report) => (report[CommandIdOffset] & GetMask) != 0;

        static Reply()
        {
            if ((GetMask & (GetMask - 1)) != 0) throw Retry.Error("invalid-read-mask");
        }
    }

    private static class Lighting
    {
        private static readonly PackJson Data = Policy["foreignLighting"].Object("latched", "fixedBanks", "statuses", "effectSize",
            "rowSize", "classicLatch", "classicRow", "extendedRow");
        private static readonly PackJson Matrix = TrustedHidData.Load("razer-matrix");
        private static readonly HidFeatureCommand ClassicEffect = Command("effects", "standard"), ClassicRow = Command("rows", "standard"),
            ExtendedEffect = Command("effects", "extended"), ExtendedRow = Command("rows", "extended"),
            Brightness = HidFeatureCommand.Parse(Matrix["controls"]["set-brightness"]["command"]);
        internal static readonly byte Latched = Data["latched"].Byte();
        internal static byte ExtendedClass => ExtendedRow.Class;
        internal static readonly byte[] FixedBanks = Bytes("fixedBanks"), Statuses = Bytes("statuses");
        private static readonly byte[] LatchPrefix = Bytes("classicLatch"), ClassicPrefix = Bytes("classicRow"), ExtendedPrefix = Bytes("extendedRow");
        private static readonly (byte Min, byte Max) EffectSize = Range("effectSize"), RowSize = Range("rowSize");

        private static byte[] Bytes(string key) => Data[key].Array(1, 16).Select(v => v.Byte()).ToArray();
        private static HidFeatureCommand Command(string family, string name) => HidFeatureCommand.Parse(Matrix[family][name]["command"]);
        private static (byte, byte) Range(string key)
        {
            var values = Data[key].Array(2, 2);
            var min = (byte)values[0].Integer(1, 80);
            return (min, (byte)values[1].Integer(min, 80));
        }
        internal static bool Classic(ReadOnlySpan<byte> report) => IsCommand(report, ClassicEffect) || IsCommand(report, ClassicRow);
        internal static bool Row(ReadOnlySpan<byte> report) => IsCommand(report, ExtendedRow);
        internal static bool Retryable(ReadOnlySpan<byte> report) => Classic(report) || IsCommand(report, ExtendedEffect);
        internal static bool FixedSize(ReadOnlySpan<byte> report)
        {
            var size = report[DataSizeOffset];
            return IsCommand(report, ExtendedEffect) ? size >= EffectSize.Min && size <= EffectSize.Max :
                Row(report) ? size >= RowSize.Min && size <= RowSize.Max : IsCommand(report, Brightness) && size == Brightness.Size;
        }
        internal static bool RollingPrefix(ReadOnlySpan<byte> report)
        {
            var prefix = IsCommand(report, ClassicEffect) ? LatchPrefix : IsCommand(report, ClassicRow) ? ClassicPrefix : ExtendedPrefix;
            return report[DataSizeOffset] == prefix[0] && report[ArgumentsOffset..].StartsWith(prefix.AsSpan(1));
        }
    }

    private static bool IsCommand(ReadOnlySpan<byte> report, HidFeatureCommand command) =>
        report[CommandClassOffset] == command.Class && report[CommandIdOffset] == command.Id;
}
