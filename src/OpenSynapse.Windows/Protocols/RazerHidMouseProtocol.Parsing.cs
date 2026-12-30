using System.Buffers.Binary;
using Wire = OpenSynapse.Windows.Protocols.RazerMouseExtrasWire;
using OpenSynapse.Windows.Devices;

namespace OpenSynapse.Windows.Protocols;

internal static partial class RazerHidMouseProtocol
{
    internal static RazerHidDpiStages ParseDpiStages(
        RazerHidDeviceDefinition device,
        ReadOnlySpan<byte> response)
    {
        var arguments = RazerHidStandardProtocol.Arguments(response, checked((byte)StageLayout.Size(1)));
        var (_, active, rows) = StageLayout.Read(arguments);
        var stages = new RazerHidDpiStage[rows.Length];
        for (var i = 0; i < stages.Length; i++)
        {
            var row = rows[i];
            ValidateDpi(device, row.X, nameof(response));
            ValidateDpi(device, row.Y, nameof(response));
            stages[i] = new(row.Number, row.X, row.Y, row.Z);
        }
        return new(active, stages);
    }

    internal static bool ParseAutoSleepEnabled(ReadOnlySpan<byte> response) =>
        ParseBooleanSecondArgument(response);

    /// <summary>
    /// The middleware reads the charge limiter level and the enabled flag out of one
    /// byte: `value = data[0] &amp; 0x7F` and `enabled = (data[0] &amp; 0x80) &gt;&gt; 7`.
    /// The flag therefore lives in the high bit, not the low bit.
    /// </summary>
    internal static (byte Level, bool Enabled) ParseBatteryChargeLimiter(ReadOnlySpan<byte> response) =>
        Wire.ReadCharge(RazerHidStandardProtocol.Arguments(response, Wire.Single.Length));

    /// <summary>
    /// The middleware reads the profile debounce times back as five bytes:
    /// profile id, then the make/break debounce and mask times.
    /// </summary>
    internal static RazerHidProfileDebounce ParseProfileDebounceTime(ReadOnlySpan<byte> response)
    {
        var layout = Wire.Debounce;
        var arguments = RazerHidStandardProtocol.Arguments(response, layout.Length);
        return new RazerHidProfileDebounce(
            arguments[layout[0]], arguments[layout[1]], arguments[layout[2]], arguments[layout[3]], arguments[layout[4]]);
    }

    /// <summary>
    /// The middleware reads the macro storage summary back as fourteen bytes: the
    /// maximum id and three low/high memory pairs, all big-endian 16-bit words.
    /// </summary>
    internal static RazerHidMacroStorageInfo ParseMacroStorageInfo(ReadOnlySpan<byte> response)
    {
        var layout = Wire.Storage;
        var data = RazerHidStandardProtocol.Arguments(response, layout.Length);
        return new(BinaryPrimitives.ReadUInt16BigEndian(data[layout[0]..]),
            BinaryPrimitives.ReadUInt16BigEndian(data[layout[1]..]),
            BinaryPrimitives.ReadUInt16BigEndian(data[layout[2]..]),
            BinaryPrimitives.ReadUInt16BigEndian(data[layout[3]..]),
            BinaryPrimitives.ReadUInt16BigEndian(data[layout[4]..]),
            BinaryPrimitives.ReadUInt16BigEndian(data[layout[5]..]),
            BinaryPrimitives.ReadUInt16BigEndian(data[layout[6]..]));
    }

    internal static int ParseBatteryPercent(ReadOnlySpan<byte> response)
    {
        return (int)Math.Floor(ParseSecondArgument(response) * 100d / 255d);
    }

    internal static bool ParseCharging(ReadOnlySpan<byte> response) =>
        ParseBooleanSecondArgument(response);

    internal static (int X, int Y) ParseDpi(ReadOnlySpan<byte> response, bool byteEncoding)
    {
        var arguments = RazerHidStandardProtocol.Arguments(response, byteEncoding ? (byte)2 : (byte)5);
        return DpiLayout.ReadWords(arguments, byteEncoding);
    }

    internal static int ParseIdleSeconds(ReadOnlySpan<byte> response)
    {
        var arguments = RazerHidStandardProtocol.Arguments(response, Wire.Idle.Length);
        return BinaryPrimitives.ReadUInt16BigEndian(arguments[Wire.Idle[0]..]);
    }

    internal static int ParseLowBatteryThreshold(ReadOnlySpan<byte> response) =>
        (int)Math.Floor(ParseSingle(response) * 100d / 255d);

    internal static RazerHidTimeToDim ParseTimeToDim(ReadOnlySpan<byte> response)
    {
        var layout = Wire.Dim;
        var arguments = RazerHidStandardProtocol.Arguments(response, layout.Length);
        return new RazerHidTimeToDim(
            arguments[layout[1]] != 0,
            BinaryPrimitives.ReadUInt16BigEndian(arguments[layout[2]..]),
            arguments[layout[3]]);
    }

    internal static byte ParseIndicatorLedConfiguration(ReadOnlySpan<byte> response) =>
        ParseSingle(response);

    internal static RazerHidGpuCardDetection ParseGpuCardDetection(ReadOnlySpan<byte> response)
    {
        var layout = Wire.Gpu;
        var arguments = RazerHidStandardProtocol.Arguments(response, layout.Length);
        return new RazerHidGpuCardDetection(arguments[layout[0]], arguments[layout[1]] != 0, arguments[layout[2]]);
    }

    /// <summary>
    /// The middleware reads the force-chroma state as two bytes: the profile id
    /// first and the enabled flag second.
    /// </summary>
    internal static bool ParseForceChromaCtrl(ReadOnlySpan<byte> response) =>
        ParseBooleanSecondArgument(response);

    internal static RazerHidChromaTap ParseChromaTap(ReadOnlySpan<byte> response)
    {
        var layout = Wire.Tap;
        var arguments = RazerHidStandardProtocol.Arguments(response, layout.Length);
        return new RazerHidChromaTap(arguments[layout[0]], arguments[layout[1]], arguments[layout[2]], arguments[layout[3]]);
    }

    internal static byte ParseBatteryDischargeCurve(ReadOnlySpan<byte> response)
    {
        var chemistry = ParseSingle(response);
        return chemistry <= 2
            ? chemistry
            : throw new InvalidDataException($"Unknown battery discharge curve: 0x{chemistry:X2}.");
    }

    internal static RazerHidLkScrollWheelMode ParseLkScrollWheelMode(ReadOnlySpan<byte> response)
    {
        var layout = Wire.Pair;
        var arguments = RazerHidStandardProtocol.Arguments(response, layout.Length);
        return new RazerHidLkScrollWheelMode(arguments[layout[0]], arguments[layout[1]]);
    }

    private static byte ParseSingle(ReadOnlySpan<byte> response) =>
        RazerHidStandardProtocol.Arguments(response, Wire.Single.Length)[Wire.Single[0]];

    internal static bool ParseBooleanSecondArgument(ReadOnlySpan<byte> response) => ParseSecondArgument(response) != 0;

    internal static byte ParseSecondArgument(ReadOnlySpan<byte> response) =>
        RazerHidStandardProtocol.Arguments(response, Wire.Pair.Length)[Wire.Pair[1]];
}
