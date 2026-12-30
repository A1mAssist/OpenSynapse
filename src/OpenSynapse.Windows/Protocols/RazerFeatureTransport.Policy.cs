using System.Collections.Frozen;
using OpenSynapse.Core.DevicePacks;
using static OpenSynapse.Windows.Protocols.RazerFeatureReport;

namespace OpenSynapse.Windows.Protocols;

public sealed partial class RazerFeatureTransport
{
    private static readonly PackJson Policy = TrustedHidData.Load("razer-feature-transport")
        .Object("transactions", "status", "retry", "foreignLighting");

    private static class Routing
    {
        private static readonly PackJson Data = Policy["transactions"].Object("dualLinkPrefix", "linkerStatus", "linkers",
            "rollingKeyboards", "rollingPanels", "pinnedProducts", "pinnedBanks", "zeroBank", "wireless", "rollingMice", "dualLinkMice");
        private static readonly PackJson Dock = RazerAccessoryWire.Data["dock"];
        internal static readonly uint Count = (uint)Dock["transactionCount"].Integer(1, RazerAccessoryProtocol.TransactionMask);
        internal static readonly byte DockPrefix = Dock["transactionPrefix"].Byte(), DualPrefix = Data["dualLinkPrefix"].Byte();
        internal static readonly FrozenSet<ushort> Linkers = Products("linkers"), RollingKeyboards = Products("rollingKeyboards"),
            RollingPanels = Products("rollingPanels"), Pinned = Products("pinnedProducts");
        // Only product mains with a verified rzDevice25/Legacy counter in razer-mw-full-cdn/bundles/<PID>/.
        // Missing implementations (00BE/BF, B005/B007, B00A/B00B) keep their FF wildcard.
        internal static readonly FrozenSet<ushort> RollingMice = Products("rollingMice"), DualLinkMice = Products("dualLinkMice");
        internal static readonly FrozenSet<byte> PinnedBanks = Data["pinnedBanks"].Array(1, 16).Select(v => v.Byte()).ToFrozenSet();
        internal static readonly byte ZeroBank = Data["zeroBank"].Byte();
        internal static readonly FrozenDictionary<(ushort Product, byte Class, byte Id), byte> Wireless = Data["wireless"].Array(1, 32)
            .Select(item => item.Object("product", "command", "transaction")).ToFrozenDictionary(item =>
            {
                var command = RazerHidMouseProtocol.Misc[item["command"].Text()];
                return (item["product"].HexId(), command.Class, command.Id);
            }, item => item["transaction"].Byte());

        private static readonly PackJson Pairing = TrustedHidData.Load("razer-pairing");
        private static readonly PackJson LinkerStatus = Data["linkerStatus"].Object("class", "id");
        private static readonly FrozenSet<(byte, byte)> PairingCommands = new[] { Key("pair"), Key("scan") }.ToFrozenSet();
        private static readonly FrozenSet<(byte, byte)> LinkerCommands = new[] { Key("links"), Key("activeGet"), Key("activeSet"),
            (LinkerStatus["class"].Byte(), LinkerStatus["id"].Byte()) }.ToFrozenSet();

        static Routing()
        {
            if (((DockPrefix | DualPrefix) & RazerAccessoryProtocol.TransactionMask) != 0 ||
                !DualLinkMice.IsSubsetOf(RollingMice) || !PinnedBanks.Contains(ZeroBank) ||
                Wireless.Any(entry => !Pinned.Contains(entry.Key.Product) || !PinnedBanks.Contains(entry.Value)))
                throw Data.Error("invalid-transaction-banks");
        }

        private static FrozenSet<ushort> Products(string name) => Data[name].Array(1, 256).Select(id => id.HexId()).ToFrozenSet();
        private static (byte, byte) Key(string name) => (Pairing[name]["class"].Byte(), Pairing[name]["id"].Byte());
        internal static bool IsPairing(byte commandClass, byte id) => PairingCommands.Contains((commandClass, id));
        internal static bool IsLinker(byte commandClass, byte id) => LinkerCommands.Contains((commandClass, id));
    }

    private static class Reply
    {
        private static readonly PackJson Status = Policy["status"].Object("busy", "success", "rejected", "silent", "unsupported");
        internal static readonly byte Busy = Status["busy"].Byte(), Success = Status["success"].Byte(), Rejected = Status["rejected"].Byte(),
            Silent = Status["silent"].Byte(), Unsupported = Status["unsupported"].Byte();
        private static readonly PackJson Retry = Policy["retry"].Object("queryAttempts", "readAttempts", "foreignReads", "getMask",
            "readMs", "queryMs", "keyboardRowMs", "leviathanDrainMs");
        internal static readonly int Queries = Retry["queryAttempts"].Integer(1, 5), Reads = Retry["readAttempts"].Integer(1, 10),
            ForeignReads = Retry["foreignReads"].Integer(Reads, 16), LeviathanDrainMs = Retry["leviathanDrainMs"].Integer(1, 3000);
        internal static readonly TimeSpan ReadDelay = Delay("readMs"), QueryDelay = Delay("queryMs"), RowDelay = Delay("keyboardRowMs");
        private static readonly byte GetMask = (byte)Retry["getMask"].Integer(1, byte.MaxValue);
        private static TimeSpan Delay(string key) => TimeSpan.FromMilliseconds(Retry[key].Integer(1, 100));
        internal static bool IsGet(ReadOnlySpan<byte> report) => (report[CommandIdOffset] & GetMask) != 0;

        static Reply()
        {
            if (!IsAcceptedStatus(Busy) || !IsAcceptedStatus(Success) || (GetMask & (GetMask - 1)) != 0 ||
                new[] { Busy, Success, Rejected, Silent, Unsupported }.Distinct().Count() != 5)
                throw Status.Error("invalid-feature-status");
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
