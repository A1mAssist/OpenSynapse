namespace OpenSynapse.Windows.Protocols;

internal sealed record RazerHapticsState(
    int Mode,
    bool IntensityEnabled,
    int Intensity,
    int Gain,
    int Perception,
    int Transient,
    int SignalGain,
    string? Error,
    IReadOnlyList<RazerHapticsRegionState>? Regions = null,
    string? GlobalError = null);

internal sealed record RazerHapticsRegionState(
    int RegionId,
    bool Enabled,
    int Percentage,
    string? Error = null);

internal sealed record RazerHapticsRegionSetting(
    int RegionId,
    bool Enabled,
    int Percentage);

internal sealed record RazerHapticsDesiredState(
    int Mode,
    bool IntensityEnabled,
    int Intensity,
    int Gain,
    int Perception,
    int Transient,
    int SignalGain,
    IReadOnlyList<RazerHapticsRegionSetting> Regions);

internal sealed record RazerHapticsGlobalState(
    int Mode,
    bool IntensityEnabled,
    int Intensity,
    int Gain,
    int Perception,
    int Transient,
    int SignalGain);

/// <summary>
/// Sensa HD haptics on Freyja (0F45) and Soma Sensa HD (0F6D). The commands come from
/// the bundle's Interhaptics class 0x16 table; scalar body/value fields are big-endian.
/// </summary>
internal static class RazerHapticsAccessoryProtocol
{
    internal const byte CommandClass = 0x16;
    internal const byte GetMode = 0x87;
    internal const byte SetMode = 0x07;
    internal const byte GetGain = 0x88;
    internal const byte SetGain = 0x08;
    internal const byte GetIntensity = 0xA5;
    internal const byte SetIntensity = 0x25;
    internal const byte GetPerception = 0x89;
    internal const byte SetPerception = 0x09;
    internal const byte GetTransient = 0x8A;
    internal const byte SetTransient = 0x0A;
    internal const byte GetSignalGain = 0x8B;
    internal const byte SetSignalGain = 0x0B;
    internal const byte GetBandVolume = 0x8C;
    internal const byte SetBandVolume = 0x0C;
    internal const byte GetEqualization = 0x8D;
    internal const byte SetEqualization = 0x0D;
    internal const byte PreviewCommand = 0x0E;
    internal const int PreviewFrameLength = 51;

    internal const int ChestRegionId = 340;
    internal const int WaistRegionId = 325;
    internal const int RightLegRegionId = 126;
    internal const int LeftLegRegionId = 226;
    internal static readonly int[] RegionIds =
        [ChestRegionId, WaistRegionId, RightLegRegionId, LeftLegRegionId];

    private static readonly byte[] ChestPreviewFrame =
    [
        1, 61, 255, 255, 255, 207, 255, 255, 254, 64, 0, 0, 2, 0, 0, 0,
        16, 0, 0, 0, 128, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0,
        0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0,
        0, 0, 0,
    ];

    private static readonly byte[] WaistPreviewFrame =
    [
        1, 61, 0, 0, 0, 8, 0, 0, 0, 127, 255, 255, 243, 255, 255, 255,
        144, 0, 0, 0, 128, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0,
        0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0,
        0, 0, 0,
    ];

    private static readonly byte[] RightLegPreviewFrame =
    [
        1, 61, 0, 0, 0, 8, 0, 0, 0, 64, 0, 0, 2, 0, 0, 0,
        31, 255, 255, 252, 128, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0,
        0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0,
        0, 0, 0,
    ];

    private static readonly byte[] LeftLegPreviewFrame =
    [
        1, 61, 0, 0, 0, 8, 0, 0, 0, 64, 0, 0, 2, 0, 0, 0,
        16, 0, 0, 0, 255, 255, 255, 28, 0, 0, 0, 0, 0, 0, 0, 0,
        0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0,
        0, 0, 0,
    ];

    internal static byte[] CreateGetMode() => Request(GetMode, 0, []);
    internal static byte[] CreateSetMode(int mode) => Request(SetMode, 1, [checked((byte)mode)]);
    internal static byte[] CreateGetIntensity() => Request(GetIntensity, 0, []);
    internal static byte[] CreateSetIntensity(bool enabled, int intensity) =>
        Request(SetIntensity, 2, [enabled ? (byte)1 : (byte)0, checked((byte)intensity)]);
    internal static byte[] CreateGetScalar(byte commandId, int bodyPartId = 0) =>
        Request(commandId, 3, [0, checked((byte)(bodyPartId >> 8)), (byte)(bodyPartId & 0xFF)]);
    internal static byte[] CreateSetScalar(byte commandId, int value, int bodyPartId = 0) =>
        Request(
            commandId,
            5,
            [
                0,
                checked((byte)(bodyPartId >> 8)),
                checked((byte)(bodyPartId & 0xFF)),
                checked((byte)(value >> 8)),
                checked((byte)(value & 0xFF)),
            ]);
    internal static byte[] CreateGetRegionPerception(int regionId) =>
        CreateGetScalar(GetPerception, ValidateRegionId(regionId));
    internal static byte[] CreateSetRegionPerception(int regionId, int percentage) =>
        CreateSetScalar(SetPerception, ValidatePercentage(percentage), ValidateRegionId(regionId));
    internal static byte[] CreatePreviewFrame(int regionId)
    {
        var frame = regionId switch
        {
            ChestRegionId => ChestPreviewFrame,
            WaistRegionId => WaistPreviewFrame,
            RightLegRegionId => RightLegPreviewFrame,
            LeftLegRegionId => LeftLegPreviewFrame,
            _ => throw new ArgumentOutOfRangeException(
                nameof(regionId), regionId, "Unknown Sensa haptics body region."),
        };
        return (byte[])frame.Clone();
    }

    internal static int ValidateRegionId(int regionId)
    {
        if (regionId is not (ChestRegionId or WaistRegionId or RightLegRegionId or LeftLegRegionId))
        {
            throw new ArgumentOutOfRangeException(
                nameof(regionId), regionId, "Unknown Sensa haptics body region.");
        }

        return regionId;
    }

    internal static int ValidatePercentage(int percentage)
    {
        if (percentage is < 0 or > 100)
        {
            throw new ArgumentOutOfRangeException(
                nameof(percentage), percentage, "Sensa haptics percentage must be 0..100.");
        }

        return percentage;
    }
    internal static byte[] CreateGetBandVolume(int profileId = 0) =>
        Request(GetBandVolume, 1, [checked((byte)profileId)]);
    internal static byte[] CreateSetBandVolume(IReadOnlyList<int> values, int profileId = 0)
    {
        if (values.Count > 25)
        {
            throw new ArgumentOutOfRangeException(nameof(values));
        }

        var payload = new byte[2 + (values.Count * 2)];
        payload[0] = checked((byte)profileId);
        payload[1] = checked((byte)values.Count);
        for (var index = 0; index < values.Count; index++)
        {
            payload[2 + (index * 2)] = checked((byte)(values[index] & 0xFF));
            payload[3 + (index * 2)] = checked((byte)(values[index] >> 8));
        }

        return Request(SetBandVolume, checked((byte)payload.Length), payload);
    }

    internal static RazerHapticsState ParseState(
        int mode,
        bool intensityEnabled,
        int intensity,
        int gain,
        int perception,
        int transient,
        int signal,
        string? error,
        IReadOnlyList<RazerHapticsRegionState>? regions = null,
        string? globalError = null) =>
        new(mode, intensityEnabled, intensity, gain, perception, transient, signal, error, regions, globalError);

    internal static int ReadMode(byte[] response) => ReadMode(response.AsSpan());
    internal static int ReadMode(ReadOnlySpan<byte> response) => Data(response)[0];
    internal static (bool Enabled, int Value) ReadIntensity(byte[] response) =>
        ReadIntensity(response.AsSpan());
    internal static (bool Enabled, int Value) ReadIntensity(ReadOnlySpan<byte> response)
    {
        var data = Data(response);
        return (data[0] != 0, data[1]);
    }

    internal static int ReadBigEndianScalar(byte[] response, int offset = 3) =>
        ReadBigEndianScalar(response.AsSpan(), offset);
    internal static int ReadBigEndianScalar(ReadOnlySpan<byte> response, int offset = 3)
    {
        var data = Data(response);
        return data.Length < offset + 2
            ? throw new InvalidDataException("Sensa scalar response is too short.")
            : (data[offset] << 8) | data[offset + 1];
    }

    internal static IReadOnlyList<int> ReadBandVolumes(byte[] response) =>
        ReadBandVolumes(response.AsSpan());
    internal static IReadOnlyList<int> ReadBandVolumes(ReadOnlySpan<byte> response)
    {
        var data = Data(response);
        if (data.Length < 2)
        {
            return [];
        }

        var count = data[1];
        if (data.Length < 2 + (count * 2))
        {
            throw new InvalidDataException("Sensa band response is truncated.");
        }

        var values = new int[count];
        for (var index = 0; index < count; index++)
        {
            values[index] = (data[2 + (index * 2)] << 8) | data[3 + (index * 2)];
        }

        return values;
    }

    private static byte[] Request(byte commandId, byte dataSize, ReadOnlySpan<byte> arguments) =>
        RazerAccessoryProtocol.CreateRequest(
            RazerAccessoryProtocol.ReportLength91,
            0,
            0x1F,
            dataSize,
            CommandClass,
            commandId,
            arguments);

    private static ReadOnlySpan<byte> Data(ReadOnlySpan<byte> response) =>
        RazerAccessoryProtocol.Arguments(response);
}
