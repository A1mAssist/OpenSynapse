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
        RazerHidStandardProtocol.Arguments(response, 2)[1] != 0;

    /// <summary>
    /// The middleware reads the charge limiter level and the enabled flag out of one
    /// byte: `value = data[0] &amp; 0x7F` and `enabled = (data[0] &amp; 0x80) &gt;&gt; 7`.
    /// The flag therefore lives in the high bit, not the low bit.
    /// </summary>
    internal static (byte Level, bool Enabled) ParseBatteryChargeLimiter(ReadOnlySpan<byte> response)
    {
        var value = RazerHidStandardProtocol.Arguments(response, 1)[0];
        return ((byte)(value & 0x7F), (value & 0x80) != 0);
    }

    /// <summary>
    /// The middleware reads the profile debounce times back as five bytes:
    /// profile id, then the make/break debounce and mask times.
    /// </summary>
    internal static RazerHidProfileDebounce ParseProfileDebounceTime(ReadOnlySpan<byte> response)
    {
        var arguments = RazerHidStandardProtocol.Arguments(response, 5);
        return new RazerHidProfileDebounce(
            arguments[0], arguments[1], arguments[2], arguments[3], arguments[4]);
    }

    /// <summary>
    /// The middleware reads the macro storage summary back as fourteen bytes: the
    /// maximum id and the total, available and recyclable memory as four big-endian
    /// 16-bit values in between.
    /// </summary>
    internal static RazerHidMacroStorageInfo ParseMacroStorageInfo(ReadOnlySpan<byte> response)
    {
        var arguments = RazerHidStandardProtocol.Arguments(response, 14);
        return new RazerHidMacroStorageInfo(
            (arguments[0] << 8) | arguments[1],
            (arguments[2] << 8) | arguments[3],
            (arguments[4] << 8) | arguments[5],
            (arguments[6] << 8) | arguments[7],
            (arguments[8] << 8) | arguments[9],
            (arguments[10] << 8) | arguments[11],
            (arguments[12] << 8) | arguments[13]);
    }

    internal static int ParseBatteryPercent(ReadOnlySpan<byte> response)
    {
        var arguments = RazerHidStandardProtocol.Arguments(response, 2);
        return (int)Math.Floor(arguments[1] * 100d / 255d);
    }

    internal static bool ParseCharging(ReadOnlySpan<byte> response) =>
        RazerHidStandardProtocol.Arguments(response, 2)[1] != 0;

    internal static (int X, int Y) ParseDpi(ReadOnlySpan<byte> response, bool byteEncoding)
    {
        var arguments = RazerHidStandardProtocol.Arguments(response, byteEncoding ? (byte)2 : (byte)5);
        return byteEncoding
            ? (DecodeLegacyDpi(arguments[0]), DecodeLegacyDpi(arguments[1]))
            : ((arguments[1] << 8) | arguments[2], (arguments[3] << 8) | arguments[4]);
    }

    internal static int ParseIdleSeconds(ReadOnlySpan<byte> response)
    {
        var arguments = RazerHidStandardProtocol.Arguments(response, 2);
        return (arguments[0] << 8) | arguments[1];
    }

    internal static int ParseLowBatteryThreshold(ReadOnlySpan<byte> response) =>
        (int)Math.Floor(RazerHidStandardProtocol.Arguments(response, 1)[0] * 100d / 255d);

    internal static RazerHidTimeToDim ParseTimeToDim(ReadOnlySpan<byte> response)
    {
        var arguments = RazerHidStandardProtocol.Arguments(response, 5);
        return new RazerHidTimeToDim(
            arguments[1] != 0,
            (arguments[2] << 8) | arguments[3],
            arguments[4]);
    }

    internal static byte ParseIndicatorLedConfiguration(ReadOnlySpan<byte> response) =>
        RazerHidStandardProtocol.Arguments(response, 1)[0];

    internal static RazerHidGpuCardDetection ParseGpuCardDetection(ReadOnlySpan<byte> response)
    {
        var arguments = RazerHidStandardProtocol.Arguments(response, 3);
        return new RazerHidGpuCardDetection(arguments[0], arguments[1] != 0, arguments[2]);
    }

    /// <summary>
    /// The middleware reads the force-chroma state as two bytes: the profile id
    /// first and the enabled flag second.
    /// </summary>
    internal static bool ParseForceChromaCtrl(ReadOnlySpan<byte> response) =>
        RazerHidStandardProtocol.Arguments(response, 2)[1] != 0;

    internal static RazerHidChromaTap ParseChromaTap(ReadOnlySpan<byte> response)
    {
        var arguments = RazerHidStandardProtocol.Arguments(response, 4);
        return new RazerHidChromaTap(arguments[0], arguments[1], arguments[2], arguments[3]);
    }

    internal static byte ParseBatteryDischargeCurve(ReadOnlySpan<byte> response)
    {
        var chemistry = RazerHidStandardProtocol.Arguments(response, 1)[0];
        return chemistry <= 2
            ? chemistry
            : throw new InvalidDataException($"Unknown battery discharge curve: 0x{chemistry:X2}.");
    }

    internal static RazerHidLkScrollWheelMode ParseLkScrollWheelMode(ReadOnlySpan<byte> response)
    {
        var arguments = RazerHidStandardProtocol.Arguments(response, 2);
        return new RazerHidLkScrollWheelMode(arguments[0], arguments[1]);
    }

    internal static bool ParseBooleanSecondArgument(ReadOnlySpan<byte> response) =>
        RazerHidStandardProtocol.Arguments(response, 2)[1] != 0;

    internal static byte ParseSecondArgument(ReadOnlySpan<byte> response) =>
        RazerHidStandardProtocol.Arguments(response, 2)[1];

    private static int DecodeLegacyDpi(byte value) =>
        (int)Math.Round(value / 255d * 6750d, 2);
}
