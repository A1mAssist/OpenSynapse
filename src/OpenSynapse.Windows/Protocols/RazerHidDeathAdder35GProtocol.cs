using OpenSynapse.Core.DevicePacks;

namespace OpenSynapse.Windows.Protocols;

[Flags]
internal enum RazerHidDeathAdder35GLeds : byte
{
    None = 0,
    Logo = 0x01,
    ScrollWheel = 0x02,
}

internal readonly record struct RazerHidDeathAdder35GState(
    byte Poll,
    byte Dpi,
    byte Profile,
    RazerHidDeathAdder35GLeds Leds)
{
    internal static RazerHidDeathAdder35GState Default => RazerHidDeathAdder35GProtocol.Default;
    internal int PollingRate => RazerHidDeathAdder35GProtocol.PollingRate(Poll);
    internal int DpiValue => RazerHidDeathAdder35GProtocol.DpiValue(Dpi);
}

internal static class RazerHidDeathAdder35GProtocol
{
    private static readonly PackJson Layout = RazerLegacyMouseWire.Data["deathAdder35g"].Object("requestType", "request", "value",
        "index", "length", "profile", "leds", "default", "poll", "dpi", "fallbackPoll", "fallbackDpi");
    internal static readonly int ReportLength = Layout["length"].Integer(4, 4);
    internal static readonly byte RequestType = Layout["requestType"].Byte(), Request = Layout["request"].Byte();
    internal static readonly ushort Value = (ushort)Layout["value"].Integer(0, ushort.MaxValue),
        Index = (ushort)Layout["index"].Integer(0, ushort.MaxValue);
    private static readonly int Poll = Layout["poll"]["offset"].Integer(0, ReportLength - 1),
        Dpi = Layout["dpi"]["offset"].Integer(0, ReportLength - 1), Profile = Layout["profile"].Integer(0, ReportLength - 1),
        Leds = Layout["leds"].Integer(0, ReportLength - 1);
    private static readonly HidByteLookup Rates = HidByteLookup.Parse(Layout["poll"], ReportLength, 1, 1000),
        Resolutions = HidByteLookup.Parse(Layout["dpi"], ReportLength, 1, 3500);
    private static readonly Dictionary<int, byte> RateCodes = Encodings("poll", Rates), DpiCodes = Encodings("dpi", Resolutions);
    private static readonly byte DefaultRate = RateCodes[Layout["fallbackPoll"].Integer(1, 1000)],
        DefaultDpi = DpiCodes[Layout["fallbackDpi"].Integer(1, 3500)];
    internal static readonly RazerHidDeathAdder35GState Default = Decode(Layout["default"].Array(ReportLength, ReportLength).Select(x => x.Byte()).ToArray());

    static RazerHidDeathAdder35GProtocol()
    {
        if (new[] { Poll, Dpi, Profile, Leds }.Distinct().Count() != ReportLength || Default.PollingRate == 0 || Default.DpiValue == 0)
            throw Layout.Error("invalid-deathadder-state");
    }

    private static Dictionary<int, byte> Encodings(string name, HidByteLookup lookup) => Layout[name]["values"].Array(1, 16)
        .Select(entry => entry["value"].Integer(1, ushort.MaxValue)).ToDictionary(value => value, lookup.Encode);

    private static int Read(HidByteLookup lookup, int offset, byte code)
    {
        Span<byte> report = stackalloc byte[ReportLength];
        report[offset] = code;
        return lookup.Read(report) ?? 0;
    }

    internal static int PollingRate(byte code) => Read(Rates, Poll, code);
    internal static int DpiValue(byte code) => Read(Resolutions, Dpi, code);

    internal static byte[] Encode(RazerHidDeathAdder35GState state)
    {
        var report = new byte[ReportLength];
        report[Poll] = state.Poll;
        report[Dpi] = state.Dpi;
        report[Profile] = state.Profile;
        report[Leds] = (byte)state.Leds;
        return report;
    }

    internal static RazerHidDeathAdder35GState Decode(ReadOnlySpan<byte> report)
    {
        if (report.Length != ReportLength)
            throw new ArgumentException("DeathAdder 3.5G state must contain exactly four bytes.", nameof(report));
        return new(report[Poll], report[Dpi], report[Profile], (RazerHidDeathAdder35GLeds)report[Leds]);
    }

    internal static RazerHidDeathAdder35GState WithPollingRate(RazerHidDeathAdder35GState state, int pollingRate) =>
        state with { Poll = RateCodes.GetValueOrDefault(pollingRate, DefaultRate) };

    internal static RazerHidDeathAdder35GState WithDpi(RazerHidDeathAdder35GState state, int dpi) =>
        state with { Dpi = DpiCodes.GetValueOrDefault(dpi, DefaultDpi) };

    internal static RazerHidDeathAdder35GState WithLed(
        RazerHidDeathAdder35GState state,
        RazerHidDeathAdder35GLeds led,
        bool enabled)
    {
        if (led is not RazerHidDeathAdder35GLeds.Logo and not RazerHidDeathAdder35GLeds.ScrollWheel)
        {
            throw new ArgumentOutOfRangeException(nameof(led));
        }
        return state with { Leds = enabled ? state.Leds | led : state.Leds & ~led };
    }
}
