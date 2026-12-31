using System.Buffers.Binary;
using OpenSynapse.Core.DevicePacks;

namespace OpenSynapse.Windows.Protocols;

internal enum RazerHidKrakenLayout
{
    Rainie,
    Kylie,
}

internal static class RazerHidKrakenProtocol
{
    internal const int ReportLength = 37;

    private static readonly PackJson Layout = RazerKrakenWire.Data["addressed"].Object("length", "reportId", "destination", "size",
        "addressBE", "payload", "write", "byteDelayMs", "custom", "stride", "rainie", "kylie", "off", "static", "spectrum", "breathing");
    private static readonly int Length = Layout["length"].Integer(ReportLength, ReportLength), Payload = Layout["payload"].Integer(5, Length - 4),
        Destination = Layout["destination"].Integer(1, Payload - 1), Size = Layout["size"].Integer(1, Payload - 1),
        Address = Layout["addressBE"].Integer(1, Payload - 2), Stride = Layout["stride"].Integer(3, Length),
        ByteDelay = Layout["byteDelayMs"].Integer(1, 100);
    private static readonly byte ReportId = Layout["reportId"].Byte(), Write = Layout["write"].Byte(),
        Off = Layout["off"].Byte(), Static = Layout["static"].Byte(), Spectrum = Layout["spectrum"].Byte();
    private static readonly ushort CustomAddress = Layout["custom"].HexId();
    private static readonly byte[] Breathing = RazerKrakenWire.Bytes(Layout["breathing"], 3, 3);
    private static readonly Bank Rainie = ReadBank("rainie", 1), Kylie = ReadBank("kylie", 3);
    private sealed record Bank(ushort Effect, ushort[] Colors);

    static RazerHidKrakenProtocol()
    {
        if (new[] { Destination, Size, Address, Address + 1 }.Distinct().Count() != 4)
            throw Layout.Error("invalid-kraken-address-header");
    }

    private static Bank ReadBank(string name, int count)
    {
        var bank = Layout[name].Object("effect", "colors");
        return new(bank["effect"].HexId(), bank["colors"].Array(count, count).Select(value => value.HexId()).ToArray());
    }

    internal static TimeSpan Delay(ReadOnlySpan<byte> report) => TimeSpan.FromMilliseconds(report[Size] * ByteDelay);

    internal static byte[] CreateRequest(
        byte destination,
        ushort address,
        ReadOnlySpan<byte> arguments)
    {
        if (arguments.Length > Length - Payload)
        {
            throw new ArgumentOutOfRangeException(nameof(arguments), "Kraken requests support at most 32 argument bytes.");
        }

        var report = new byte[Length];
        report[0] = ReportId;
        report[Destination] = destination;
        report[Size] = checked((byte)arguments.Length);
        BinaryPrimitives.WriteUInt16BigEndian(report.AsSpan(Address), address);
        arguments.CopyTo(report.AsSpan(Payload));
        return report;
    }

    internal static IReadOnlyList<byte[]> CreateOff(RazerHidKrakenLayout layout) =>
        [CreateWrite(GetEffectAddress(layout), [Off])];

    internal static IReadOnlyList<byte[]> CreateStatic(
        RazerHidKrakenLayout layout,
        RazerHidColor color,
        byte? intensity = null,
        bool writeColor = true)
    {
        var reports = new List<byte[]>(2);
        if (writeColor)
        {
            reports.Add(CreateWrite(GetBreathingAddress(layout, 1), ColorArguments(color, intensity)));
        }
        reports.Add(CreateWrite(GetEffectAddress(layout), [Static]));
        return reports;
    }

    internal static IReadOnlyList<byte[]> CreateCustom(
        RazerHidKrakenLayout layout,
        RazerHidColor color,
        byte? intensity = null) =>
        [CreateWrite(CustomAddress, ColorArguments(color, intensity)),
            CreateWrite(GetEffectAddress(layout), [Static])];

    internal static IReadOnlyList<byte[]> CreateSpectrum(RazerHidKrakenLayout layout) =>
        [CreateWrite(GetEffectAddress(layout), [Spectrum])];

    internal static IReadOnlyList<byte[]> CreateBreathing(
        RazerHidKrakenLayout layout,
        IReadOnlyList<RazerHidColor> colors)
    {
        ArgumentNullException.ThrowIfNull(colors);
        if (colors.Count is < 1 or > 3)
        {
            throw new ArgumentOutOfRangeException(nameof(colors), "Kraken breathing requires between one and three colors.");
        }
        if (layout == RazerHidKrakenLayout.Rainie && colors.Count != 1)
        {
            throw new NotSupportedException("The Rainie layout supports only single-color breathing.");
        }

        var baseAddress = GetBreathingAddress(layout, colors.Count);
        var reports = new List<byte[]>(colors.Count + 1);
        for (var index = 0; index < colors.Count; index++)
        {
            var color = colors[index];
            reports.Add(CreateWrite(
                checked((ushort)(baseAddress + (index * Stride))),
                [color.Red, color.Green, color.Blue]));
        }

        reports.Add(CreateWrite(GetEffectAddress(layout), [Breathing[colors.Count - 1]]));
        return reports;
    }

    private static byte[] CreateWrite(ushort address, ReadOnlySpan<byte> arguments) =>
        CreateRequest(Write, address, arguments);

    private static byte[] ColorArguments(RazerHidColor color, byte? intensity) =>
        intensity is { } value
            ? [color.Red, color.Green, color.Blue, value]
            : [color.Red, color.Green, color.Blue];

    private static ushort GetEffectAddress(RazerHidKrakenLayout layout) => layout switch
    {
        RazerHidKrakenLayout.Rainie => Rainie.Effect,
        RazerHidKrakenLayout.Kylie => Kylie.Effect,
        _ => throw new ArgumentOutOfRangeException(nameof(layout)),
    };

    private static ushort GetBreathingAddress(RazerHidKrakenLayout layout, int colorCount) => layout switch
    {
        RazerHidKrakenLayout.Rainie when colorCount == 1 => Rainie.Colors[0],
        RazerHidKrakenLayout.Kylie when colorCount is >= 1 and <= 3 => Kylie.Colors[colorCount - 1],
        _ => throw new ArgumentOutOfRangeException(nameof(colorCount)),
    };
}
