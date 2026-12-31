using System.Buffers.Binary;
using OpenSynapse.Core.DevicePacks;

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
    private static readonly PackJson Spec = RazerHapticsProtocol.Definition["interhaptics"].Object(
        "reportId", "transaction", "class", "getMode", "setMode", "getIntensity", "setIntensity", "getGain", "setGain",
        "getPerception", "setPerception", "getTransient", "setTransient", "getSignalGain", "setSignalGain",
        "getBandVolume", "setBandVolume", "getEqualization", "setEqualization", "preview", "previewLength",
        "mode", "enable", "intensity", "bodyBE", "scalarBE", "bandProfile", "bandCount", "maxBands", "previews");
    private static readonly byte ReportId = Spec["reportId"].Byte();
    private static readonly byte Transaction = Spec["transaction"].Byte();
    internal static readonly byte CommandClass = Spec["class"].Byte();
    internal static readonly byte GetMode = Spec["getMode"].Byte();
    internal static readonly byte SetMode = Spec["setMode"].Byte();
    internal static readonly byte GetGain = Spec["getGain"].Byte();
    internal static readonly byte SetGain = Spec["setGain"].Byte();
    internal static readonly byte GetIntensity = Spec["getIntensity"].Byte();
    internal static readonly byte SetIntensity = Spec["setIntensity"].Byte();
    internal static readonly byte GetPerception = Spec["getPerception"].Byte();
    internal static readonly byte SetPerception = Spec["setPerception"].Byte();
    internal static readonly byte GetTransient = Spec["getTransient"].Byte();
    internal static readonly byte SetTransient = Spec["setTransient"].Byte();
    internal static readonly byte GetSignalGain = Spec["getSignalGain"].Byte();
    internal static readonly byte SetSignalGain = Spec["setSignalGain"].Byte();
    internal static readonly byte GetBandVolume = Spec["getBandVolume"].Byte();
    internal static readonly byte SetBandVolume = Spec["setBandVolume"].Byte();
    internal static readonly byte GetEqualization = Spec["getEqualization"].Byte();
    internal static readonly byte SetEqualization = Spec["setEqualization"].Byte();
    internal static readonly byte PreviewCommand = Spec["preview"].Byte();
    internal static readonly int PreviewFrameLength = Spec["previewLength"].Integer(1, 80);
    private static readonly int Mode = Spec["mode"].Integer(0, 79);
    private static readonly int Enable = Spec["enable"].Integer(0, 78);
    private static readonly int Intensity = Spec["intensity"].Integer(Enable + 1, 79);
    private static readonly int Body = Spec["bodyBE"].Integer(0, 76);
    private static readonly int Scalar = Spec["scalarBE"].Integer(Body + 2, 78);
    private static readonly int BandProfile = Spec["bandProfile"].Integer(0, 76);
    private static readonly int BandCount = Spec["bandCount"].Integer(BandProfile + 1, 77);
    private static readonly int MaxBands = Spec["maxBands"].Integer(1, Math.Min(25, (79 - BandCount) / 2));

    internal const int ChestRegionId = 340;
    internal const int WaistRegionId = 325;
    internal const int RightLegRegionId = 126;
    internal const int LeftLegRegionId = 226;
    internal static readonly int[] RegionIds =
        [ChestRegionId, WaistRegionId, RightLegRegionId, LeftLegRegionId];

    private static readonly Dictionary<int, HidReportRequest> Previews = LoadPreviews();

    private static Dictionary<int, HidReportRequest> LoadPreviews()
    {
        var result = new Dictionary<int, HidReportRequest>();
        foreach (var entry in Spec["previews"].Array(RegionIds.Length, RegionIds.Length))
        {
            entry.Object("region", "frame");
            var id = ValidateRegionId(entry["region"].Integer(1, ushort.MaxValue));
            var frame = HidReportRequest.Parse(entry["frame"], PreviewFrameLength, null, null);
            if (frame.Length != PreviewFrameLength || !result.TryAdd(id, frame))
                throw entry.Error("invalid-region-frame");
        }
        return result;
    }

    internal static byte[] CreateGetMode(byte? transaction = null) => Request(GetMode, [], transaction);
    internal static byte[] CreateSetMode(int mode, byte? transaction = null)
    {
        var payload = new byte[Mode + 1];
        payload[Mode] = checked((byte)mode);
        return Request(SetMode, payload, transaction);
    }

    internal static byte[] CreateGetIntensity(byte? transaction = null) => Request(GetIntensity, [], transaction);
    internal static byte[] CreateSetIntensity(bool enabled, int intensity, byte? transaction = null)
    {
        var payload = new byte[Intensity + 1];
        payload[Enable] = enabled ? (byte)1 : (byte)0;
        payload[Intensity] = checked((byte)intensity);
        return Request(SetIntensity, payload, transaction);
    }

    internal static byte[] CreateGetScalar(byte commandId, int bodyPartId = 0, byte? transaction = null)
    {
        var payload = new byte[Body + 2];
        BinaryPrimitives.WriteUInt16BigEndian(payload.AsSpan(Body), checked((ushort)bodyPartId));
        return Request(commandId, payload, transaction);
    }

    internal static byte[] CreateSetScalar(byte commandId, int value, int bodyPartId = 0, byte? transaction = null)
    {
        var payload = new byte[Scalar + 2];
        BinaryPrimitives.WriteUInt16BigEndian(payload.AsSpan(Body), checked((ushort)bodyPartId));
        BinaryPrimitives.WriteUInt16BigEndian(payload.AsSpan(Scalar), checked((ushort)value));
        return Request(commandId, payload, transaction);
    }

    internal static byte[] CreateGetRegionPerception(int regionId) =>
        CreateGetScalar(GetPerception, ValidateRegionId(regionId));
    internal static byte[] CreateSetRegionPerception(int regionId, int percentage) =>
        CreateSetScalar(SetPerception, ValidatePercentage(percentage), ValidateRegionId(regionId));

    internal static byte[] CreatePreviewFrame(int regionId) => Previews[ValidateRegionId(regionId)].Encode();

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

    internal static byte[] CreateGetBandVolume(int profileId = 0)
    {
        var payload = new byte[BandProfile + 1];
        payload[BandProfile] = checked((byte)profileId);
        return Request(GetBandVolume, payload);
    }

    // The middleware writes little-endian band values but reads big-endian replies.
    internal static byte[] CreateSetBandVolume(IReadOnlyList<int> values, int profileId = 0)
    {
        if (values.Count > MaxBands) throw new ArgumentOutOfRangeException(nameof(values));
        var payload = new byte[BandCount + 1 + values.Count * 2];
        payload[BandProfile] = checked((byte)profileId);
        payload[BandCount] = checked((byte)values.Count);
        for (var index = 0; index < values.Count; index++)
            BinaryPrimitives.WriteUInt16LittleEndian(payload.AsSpan(BandCount + 1 + index * 2), checked((ushort)values[index]));
        return Request(SetBandVolume, payload);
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
    internal static int ReadMode(ReadOnlySpan<byte> response) => Data(response, Mode + 1)[Mode];
    internal static (bool Enabled, int Value) ReadIntensity(byte[] response) => ReadIntensity(response.AsSpan());
    internal static (bool Enabled, int Value) ReadIntensity(ReadOnlySpan<byte> response)
    {
        var data = Data(response, Intensity + 1);
        return (data[Enable] != 0, data[Intensity]);
    }

    internal static int ReadBigEndianScalar(byte[] response, int? offset = null) =>
        ReadBigEndianScalar(response.AsSpan(), offset);
    internal static int ReadBigEndianScalar(ReadOnlySpan<byte> response, int? offset = null)
    {
        var start = offset ?? Scalar;
        var data = RazerAccessoryProtocol.Arguments(response);
        if (start < 0 || start > data.Length - 2) throw new InvalidDataException("Sensa scalar response is too short.");
        return BinaryPrimitives.ReadUInt16BigEndian(data[start..]);
    }

    internal static IReadOnlyList<int> ReadBandVolumes(byte[] response) => ReadBandVolumes(response.AsSpan());
    internal static IReadOnlyList<int> ReadBandVolumes(ReadOnlySpan<byte> response)
    {
        var data = RazerAccessoryProtocol.Arguments(response);
        if (data.Length <= BandCount) return [];
        var count = data[BandCount];
        if (data.Length < BandCount + 1 + count * 2) throw new InvalidDataException("Sensa band response is truncated.");
        var values = new int[count];
        for (var index = 0; index < count; index++)
            values[index] = BinaryPrimitives.ReadUInt16BigEndian(data[(BandCount + 1 + index * 2)..]);
        return values;
    }

    private static byte[] Request(byte commandId, ReadOnlySpan<byte> arguments, byte? transaction = null) =>
        RazerAccessoryProtocol.CreateRequest(RazerAccessoryProtocol.ReportLength91, ReportId, transaction ?? Transaction,
            checked((byte)arguments.Length), CommandClass, commandId, arguments);

    private static ReadOnlySpan<byte> Data(ReadOnlySpan<byte> response, int minimum)
    {
        var data = RazerAccessoryProtocol.Arguments(response);
        if (data.Length < minimum) throw new InvalidDataException("Sensa response is truncated.");
        return data;
    }
}
