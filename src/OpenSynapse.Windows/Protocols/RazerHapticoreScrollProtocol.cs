using System.Buffers.Binary;
using OpenSynapse.Core.DevicePacks;
using Wire = OpenSynapse.Windows.Protocols.RazerMouseExtrasWire;

namespace OpenSynapse.Windows.Protocols;

public enum RazerHapticoreScrollTickMode : byte
{
    Mode2 = 1,
    Mode4 = 3,
}

public enum RazerHapticoreScrollTableClass : byte
{
    CwTable = 1,
    CcwTable = 2,
    VelocityFactorTable = 3,
}

public enum RazerHapticoreScrollStageType : byte
{
    Standard = 129,
    Distinct = 130,
    UltraFine = 131,
    Adaptive = 132,
    FreeScroll = 133,
    Custom = 134,
}

public readonly record struct RazerHapticoreScrollProfileStageState(
    byte ProfileId,
    byte Stage);

public readonly record struct RazerHapticoreScrollProfileMaxStageState(
    byte ProfileId,
    byte MaxStage);

public readonly record struct RazerHapticoreScrollTickSettingState(
    byte ProfileId,
    byte Stage,
    bool Enabled,
    RazerHapticoreScrollTickMode Mode,
    float TickAngle,
    float TickCurrent,
    float VelocityFactor,
    float IndexWindowAngle,
    float WindowAngle);

public readonly record struct RazerHapticoreScrollGeneratorSettingState(
    byte ProfileId,
    byte Stage,
    bool Enabled,
    byte AlternateCurrent,
    float ReductionAngleCw,
    float IndexCountAngleCw,
    float ReductionAngleCcw,
    float IndexCountAngleCcw,
    ushort CurrentTableSizeCw,
    ushort CurrentTableSizeCcw,
    ushort VelocityFactorTableSize);

public readonly record struct RazerHapticoreScrollGeneratorPoint(float X, float Y);

public sealed record RazerHapticoreScrollGeneratorTableState(
    byte ProfileId,
    byte Stage,
    RazerHapticoreScrollTableClass TableClass,
    ushort PointOffset,
    ushort PointSize,
    IReadOnlyList<RazerHapticoreScrollGeneratorPoint> Points);

public readonly record struct RazerHapticoreScrollTableMaxPointCountState(
    ushort CwTableMaxPoint,
    ushort CcwTableMaxPoint,
    ushort VelocityFactorTableMaxPoint);

public readonly record struct RazerHapticoreScrollLibraryVersionState(byte Major, byte Minor);

public sealed record RazerHapticoreScrollStageInformationState(
    byte ProfileId,
    byte ActiveStage,
    byte MaxStage,
    IReadOnlyList<RazerHapticoreScrollStageType> StageTypes);

public readonly record struct RazerHapticoreScrollBrowserModeState(bool Enabled);

public readonly record struct RazerHapticoreScrollControlPoint(byte X, byte Y);

public sealed record RazerHapticoreScrollDirection(
    IReadOnlyList<RazerHapticoreScrollControlPoint> ControlPoints);

public sealed record RazerHapticoreScrollGeneratorCustomMetaDataState(
    byte ProfileId,
    byte Size,
    byte Order,
    bool IsActive,
    bool IsLink,
    byte UpScrollSteps,
    byte UpScrollTension,
    byte DownScrollSteps,
    byte DownScrollTension,
    RazerHapticoreScrollDirection UpDirection,
    RazerHapticoreScrollDirection DownDirection);

/// <summary>
/// Protocol 25 class 0x15 Hapticore scroll commands from module 20877 in the
/// shared 9601 bundle. Each tuple in that module is [dataSize, 0x15, commandId].
/// Floats are little-endian, 16-bit table values are big-endian, and every
/// request is zero-filled to its declared data size.
/// </summary>
public static class RazerHapticoreScrollProtocol
{
    public static byte CommandClass => Wire.Hapticore["GetActiveStage"].Class;
    public const int MaxProfileId = 5;
    public const int MaxStage = 6;
    private static readonly PackJson Wheel = Wire.Definition["wheel"].Object(
        "customStage", "nativeChunkPoints", "metadataLength", "directionPadding");
    public static int MaxGeneratorTablePoints { get; } =
        (Wire.Hapticore["SetGeneratorTable"].Size - Wire.Table.Length) / Wire.Point.Length;
    public static int NativeGeneratorTableChunkPoints { get; } = Wheel["nativeChunkPoints"].Integer(1, MaxGeneratorTablePoints);
    internal static byte CustomStage { get; } = (byte)Wheel["customStage"].Integer(1, MaxStage);
    internal static int MetadataProfileOffset => Wire.Metadata[0];
    internal static byte RequestedStageProfile(ReadOnlySpan<byte> request) =>
        request[RazerFeatureReport.ArgumentsOffset + Wire.Pair[0]];
    private static readonly byte StageInformationSize = Wire.Hapticore["GetStageInformation"].Size;
    private static readonly byte CustomMetaDataSize = (byte)Wheel["metadataLength"].Integer(
        Wire.Metadata.Length, Wire.Hapticore["SetGeneratorCustomMetaData"].Size);
    private static readonly byte[] DirectionPadding = Wheel["directionPadding"].Array(2, 2).Select(value => value.Byte()).ToArray();
    private const int DirectionControlPointCount = 5;
    private static readonly byte MinimumMetadata = checked((byte)(Math.Max(Wire.Metadata[9], Wire.Metadata[10]) +
        DirectionControlPointCount * Wire.Pair.Length));

    static RazerHapticoreScrollProtocol()
    {
        if (StageInformationSize != Wire.Stages.Length + MaxStage || StageInformationSize != Wire.Hapticore["SetStageInformation"].Size ||
            Wire.Pair.Length != 2 || CustomMetaDataSize != 40 || Wire.Hapticore["GetGeneratorTable"].Size != Wire.Hapticore["SetGeneratorTable"].Size)
            throw Wheel.Error("incompatible-scroll-layout");
    }

    public static byte[] CreateGetActiveStageRequest(byte transactionId, byte profileId)
    {
        ValidateProfile(profileId);
        return Wire.Hapticore.Request(transactionId, "GetActiveStage", Wire.Pair.Payload(profileId));
    }

    public static byte[] CreateSetActiveStageRequest(
        byte transactionId,
        byte profileId,
        byte stage)
    {
        ValidateProfile(profileId);
        ValidateStage(stage);
        return Wire.Hapticore.Request(transactionId, "SetActiveStage", Wire.Pair.Payload(profileId, stage));
    }

    public static byte[] CreateGetMaxStageRequest(byte transactionId, byte profileId)
    {
        ValidateProfile(profileId);
        return Wire.Hapticore.Request(transactionId, "GetMaxStage", Wire.Pair.Payload(profileId));
    }

    public static byte[] CreateSetMaxStageRequest(
        byte transactionId,
        byte profileId,
        byte maxStage)
    {
        ValidateProfile(profileId);
        return Wire.Hapticore.Request(transactionId, "SetMaxStage", Wire.Pair.Payload(profileId, maxStage));
    }

    public static byte[] CreateGetTickSettingRequest(
        byte transactionId,
        byte profileId,
        byte stage)
    {
        ValidateProfile(profileId);
        ValidateStage(stage);
        return Wire.Hapticore.Request(transactionId, "GetTickSetting", Wire.Tick.Payload(profileId, stage));
    }

    public static byte[] CreateSetTickSettingRequest(
        byte transactionId,
        byte profileId,
        byte stage,
        bool enabled,
        RazerHapticoreScrollTickMode mode,
        float tickAngle,
        float tickCurrent,
        float velocityFactor,
        float indexWindowAngle,
        float windowAngle)
    {
        ValidateProfile(profileId);
        ValidateStage(stage);

        var arguments = new byte[Wire.Tick.Length];
        arguments[Wire.Tick[0]] = profileId;
        arguments[Wire.Tick[1]] = stage;
        arguments[Wire.Tick[2]] = enabled ? (byte)0x01 : (byte)0x00;
        arguments[Wire.Tick[3]] = (byte)mode;
        BinaryPrimitives.WriteSingleLittleEndian(arguments.AsSpan(Wire.Tick[4]), tickAngle);
        BinaryPrimitives.WriteSingleLittleEndian(arguments.AsSpan(Wire.Tick[5]), tickCurrent);
        BinaryPrimitives.WriteSingleLittleEndian(arguments.AsSpan(Wire.Tick[6]), velocityFactor);
        BinaryPrimitives.WriteSingleLittleEndian(arguments.AsSpan(Wire.Tick[7]), indexWindowAngle);
        BinaryPrimitives.WriteSingleLittleEndian(arguments.AsSpan(Wire.Tick[8]), windowAngle);

        return Wire.Hapticore.Request(transactionId, "SetTickSetting", arguments);
    }

    public static byte[] CreateGetGeneratorSettingRequest(
        byte transactionId,
        byte profileId,
        byte stage)
    {
        ValidateProfile(profileId);
        ValidateStage(stage);
        return Wire.Hapticore.Request(transactionId, "GetGeneratorSetting", Wire.Generator.Payload(profileId, stage));
    }

    public static byte[] CreateSetGeneratorSettingRequest(
        byte transactionId,
        byte profileId,
        byte stage,
        bool enabled,
        byte alternateCurrent,
        float reductionAngleCw,
        float indexCountAngleCw,
        float reductionAngleCcw,
        float indexCountAngleCcw,
        ushort currentTableSizeCw,
        ushort currentTableSizeCcw,
        ushort velocityFactorTableSize)
    {
        ValidateProfile(profileId);
        ValidateStage(stage);

        var arguments = new byte[Wire.Generator.Length];
        arguments[Wire.Generator[0]] = profileId;
        arguments[Wire.Generator[1]] = stage;
        arguments[Wire.Generator[2]] = enabled ? (byte)0x01 : (byte)0x00;
        arguments[Wire.Generator[3]] = alternateCurrent;
        BinaryPrimitives.WriteSingleLittleEndian(arguments.AsSpan(Wire.Generator[4]), reductionAngleCw);
        BinaryPrimitives.WriteSingleLittleEndian(arguments.AsSpan(Wire.Generator[5]), indexCountAngleCw);
        BinaryPrimitives.WriteSingleLittleEndian(arguments.AsSpan(Wire.Generator[6]), reductionAngleCcw);
        BinaryPrimitives.WriteSingleLittleEndian(arguments.AsSpan(Wire.Generator[7]), indexCountAngleCcw);
        BinaryPrimitives.WriteUInt16BigEndian(arguments.AsSpan(Wire.Generator[8]), currentTableSizeCw);
        BinaryPrimitives.WriteUInt16BigEndian(arguments.AsSpan(Wire.Generator[9]), currentTableSizeCcw);
        BinaryPrimitives.WriteUInt16BigEndian(arguments.AsSpan(Wire.Generator[10]), velocityFactorTableSize);

        return Wire.Hapticore.Request(transactionId, "SetGeneratorSetting", arguments);
    }

    public static byte[] CreateGetGeneratorTableRequest(
        byte transactionId,
        byte profileId,
        byte stage,
        RazerHapticoreScrollTableClass tableClass,
        ushort pointOffset,
        ushort pointSize)
    {
        ValidateProfile(profileId);
        ValidateStage(stage);
        ValidateTableClass(tableClass);

        var arguments = new byte[Wire.Table.Length];
        arguments[Wire.Table[0]] = profileId;
        arguments[Wire.Table[1]] = stage;
        arguments[Wire.Table[2]] = (byte)tableClass;
        BinaryPrimitives.WriteUInt16BigEndian(arguments.AsSpan(Wire.Table[3]), pointOffset);
        BinaryPrimitives.WriteUInt16BigEndian(arguments.AsSpan(Wire.Table[4]), pointSize);

        return Wire.Hapticore.Request(transactionId, "GetGeneratorTable", arguments);
    }

    public static byte[] CreateSetGeneratorTableRequest(
        byte transactionId,
        byte profileId,
        byte stage,
        RazerHapticoreScrollTableClass tableClass,
        ushort pointOffset,
        IReadOnlyList<RazerHapticoreScrollGeneratorPoint> points)
    {
        ArgumentNullException.ThrowIfNull(points);
        ValidateProfile(profileId);
        ValidateStage(stage);
        ValidateTableClass(tableClass);
        if (points.Count > MaxGeneratorTablePoints)
        {
            throw new ArgumentOutOfRangeException(
                nameof(points),
                points.Count,
                $"At most {MaxGeneratorTablePoints} generator table points fit.");
        }

        var arguments = new byte[Wire.Table.Length + points.Count * Wire.Point.Length];
        arguments[Wire.Table[0]] = profileId;
        arguments[Wire.Table[1]] = stage;
        arguments[Wire.Table[2]] = (byte)tableClass;
        BinaryPrimitives.WriteUInt16BigEndian(arguments.AsSpan(Wire.Table[3]), pointOffset);
        BinaryPrimitives.WriteUInt16BigEndian(arguments.AsSpan(Wire.Table[4]), (ushort)points.Count);
        for (var index = 0; index < points.Count; index++)
        {
            var point = points[index];
            var offset = Wire.Table.Length + index * Wire.Point.Length;
            BinaryPrimitives.WriteSingleLittleEndian(arguments.AsSpan(offset + Wire.Point[0]), point.X);
            BinaryPrimitives.WriteSingleLittleEndian(arguments.AsSpan(offset + Wire.Point[1]), point.Y);
        }

        return Wire.Hapticore.Request(transactionId, "SetGeneratorTable", arguments);
    }

    public static byte[] CreateGetGeneratorTableMaxPointCountRequest(byte transactionId) =>
        Wire.Hapticore.Request(transactionId, "GetGeneratorTableMaxPointCount");

    public static byte[] CreateGetLibraryVersionRequest(byte transactionId) =>
        Wire.Hapticore.Request(transactionId, "GetLibraryVersion");

    public static byte[] CreateGetStageInformationRequest(byte transactionId, byte profileId)
    {
        ValidateProfile(profileId);
        return Wire.Hapticore.Request(transactionId, "GetStageInformation", Wire.Stages.Payload(profileId));
    }

    public static byte[] CreateSetStageInformationRequest(
        byte transactionId,
        byte profileId,
        byte activeStage,
        byte maxStage,
        IReadOnlyList<RazerHapticoreScrollStageType> stageTypes)
    {
        ArgumentNullException.ThrowIfNull(stageTypes);
        ValidateProfile(profileId);
        ValidateStage(activeStage);
        if (stageTypes.Count > MaxStage)
        {
            throw new ArgumentOutOfRangeException(
                nameof(stageTypes),
                stageTypes.Count,
                $"At most {MaxStage} stage types fit.");
        }

        var arguments = new byte[StageInformationSize];
        arguments[Wire.Stages[0]] = profileId;
        arguments[Wire.Stages[1]] = activeStage;
        arguments[Wire.Stages[2]] = maxStage;
        for (var index = 0; index < stageTypes.Count; index++)
        {
            arguments[Wire.Stages.Length + index] = (byte)stageTypes[index];
        }

        return Wire.Hapticore.Request(transactionId, "SetStageInformation", arguments);
    }

    // The bundle omits the payload for this getter; the tuple still declares one byte.
    public static byte[] CreateGetBrowserModeRequest(byte transactionId) =>
        Wire.Hapticore.Request(transactionId, "GetBrowserMode");

    public static byte[] CreateSetBrowserModeRequest(byte transactionId, bool enabled) =>
        Wire.Hapticore.Request(transactionId, "SetBrowserMode", Wire.Single.Payload(enabled ? (byte)0x01 : (byte)0x00));

    public static byte[] CreateGetGeneratorCustomMetaDataRequest(
        byte transactionId,
        byte profileId)
    {
        ValidateProfile(profileId);
        return Wire.Hapticore.Request(transactionId, "GetGeneratorCustomMetaData", Wire.Metadata.Payload(profileId));
    }

    public static byte[] CreateSetGeneratorCustomMetaDataRawRequest(byte transactionId, byte profileId, byte[] metadata)
    {
        ValidateProfile(profileId);
        if (metadata is null || metadata.Length != CustomMetaDataSize)
            throw new ArgumentException("Hapticore metadata must contain 40 bytes.", nameof(metadata));
        var arguments = (byte[])metadata.Clone();
        arguments[Wire.Metadata[0]] = profileId;
        return Wire.Hapticore.Request(transactionId, "SetGeneratorCustomMetaData", arguments);
    }

    public static byte[] ParseGeneratorCustomMetaDataRaw(ReadOnlySpan<byte> response, ReadOnlySpan<byte> request) =>
        Arguments(response, request, CustomMetaDataSize, "Hapticore scroll custom metadata")[..CustomMetaDataSize].ToArray();

    public static byte[] CreateSetGeneratorCustomMetaDataRequest(
        byte transactionId,
        byte profileId,
        byte order,
        bool isActive,
        bool isLink,
        byte upScrollSteps,
        byte upScrollTension,
        byte downScrollSteps,
        byte downScrollTension,
        RazerHapticoreScrollDirection upDirection,
        RazerHapticoreScrollDirection downDirection)
    {
        ValidateProfile(profileId);
        ValidateDirection(upDirection, nameof(upDirection));
        ValidateDirection(downDirection, nameof(downDirection));

        var arguments = new byte[CustomMetaDataSize];
        arguments[Wire.Metadata[0]] = profileId;
        arguments[Wire.Metadata[1]] = CustomMetaDataSize;
        arguments[Wire.Metadata[2]] = order;
        arguments[Wire.Metadata[3]] = isActive ? (byte)0x01 : (byte)0x00;
        arguments[Wire.Metadata[4]] = isLink ? (byte)0x01 : (byte)0x00;
        arguments[Wire.Metadata[5]] = upScrollSteps;
        arguments[Wire.Metadata[6]] = upScrollTension;
        arguments[Wire.Metadata[7]] = downScrollSteps;
        arguments[Wire.Metadata[8]] = downScrollTension;
        WriteDirection(arguments, Wire.Metadata[9], upDirection);
        WriteDirection(arguments, Wire.Metadata[10], downDirection);

        return Wire.Hapticore.Request(transactionId, "SetGeneratorCustomMetaData", arguments);
    }

    public static byte[] CreateSetStageResetRequest(
        byte transactionId,
        byte profileId,
        byte activeStage) =>
        Wire.Hapticore.Request(transactionId, "SetStageReset", Wire.Pair.Payload(profileId, activeStage));

    public static RazerHapticoreScrollProfileStageState ParseActiveStage(
        ReadOnlySpan<byte> response,
        ReadOnlySpan<byte> request)
    {
        var arguments = Arguments(response, request, Wire.Pair.Length, "Hapticore scroll active stage");
        return new RazerHapticoreScrollProfileStageState(arguments[Wire.Pair[0]], arguments[Wire.Pair[1]]);
    }

    public static RazerHapticoreScrollProfileMaxStageState ParseMaxStage(
        ReadOnlySpan<byte> response,
        ReadOnlySpan<byte> request)
    {
        var arguments = Arguments(response, request, Wire.Pair.Length, "Hapticore scroll max stage");
        return new RazerHapticoreScrollProfileMaxStageState(arguments[Wire.Pair[0]], arguments[Wire.Pair[1]]);
    }

    public static RazerHapticoreScrollTickSettingState ParseTickSetting(
        ReadOnlySpan<byte> response,
        ReadOnlySpan<byte> request)
    {
        var arguments = Arguments(response, request, Wire.Tick.Length, "Hapticore scroll tick setting");
        return new RazerHapticoreScrollTickSettingState(
            arguments[Wire.Tick[0]],
            arguments[Wire.Tick[1]],
            arguments[Wire.Tick[2]] != 0,
            (RazerHapticoreScrollTickMode)arguments[Wire.Tick[3]],
            ReadSingle(arguments, Wire.Tick[4]),
            ReadSingle(arguments, Wire.Tick[5]),
            ReadSingle(arguments, Wire.Tick[6]),
            ReadSingle(arguments, Wire.Tick[7]),
            ReadSingle(arguments, Wire.Tick[8]));
    }

    public static RazerHapticoreScrollGeneratorSettingState ParseGeneratorSetting(
        ReadOnlySpan<byte> response,
        ReadOnlySpan<byte> request)
    {
        var arguments = Arguments(response, request, Wire.Generator.Length, "Hapticore scroll generator setting");
        return new RazerHapticoreScrollGeneratorSettingState(
            arguments[Wire.Generator[0]],
            arguments[Wire.Generator[1]],
            arguments[Wire.Generator[2]] != 0,
            arguments[Wire.Generator[3]],
            ReadSingle(arguments, Wire.Generator[4]),
            ReadSingle(arguments, Wire.Generator[5]),
            ReadSingle(arguments, Wire.Generator[6]),
            ReadSingle(arguments, Wire.Generator[7]),
            ReadUInt16BigEndian(arguments, Wire.Generator[8]),
            ReadUInt16BigEndian(arguments, Wire.Generator[9]),
            ReadUInt16BigEndian(arguments, Wire.Generator[10]));
    }

    public static RazerHapticoreScrollGeneratorTableState ParseGeneratorTable(
        ReadOnlySpan<byte> response,
        ReadOnlySpan<byte> request)
    {
        var arguments = Arguments(response, request, Wire.Table.Length, "Hapticore scroll generator table");
        var pointSize = ReadUInt16BigEndian(arguments, Wire.Table[4]);
        var requiredSize = Wire.Table.Length + pointSize * Wire.Point.Length;
        if (requiredSize > arguments.Length)
        {
            throw new InvalidOperationException(
                $"Hapticore scroll generator table declares {pointSize} points but only {arguments.Length} data bytes.");
        }

        var points = new RazerHapticoreScrollGeneratorPoint[pointSize];
        for (var index = 0; index < points.Length; index++)
        {
            var offset = Wire.Table.Length + index * Wire.Point.Length;
            points[index] = new RazerHapticoreScrollGeneratorPoint(
                ReadSingle(arguments, offset + Wire.Point[0]),
                ReadSingle(arguments, offset + Wire.Point[1]));
        }

        return new RazerHapticoreScrollGeneratorTableState(
            arguments[Wire.Table[0]],
            arguments[Wire.Table[1]],
            (RazerHapticoreScrollTableClass)arguments[Wire.Table[2]],
            ReadUInt16BigEndian(arguments, Wire.Table[3]),
            pointSize,
            points);
    }

    public static RazerHapticoreScrollTableMaxPointCountState ParseGeneratorTableMaxPointCount(
        ReadOnlySpan<byte> response,
        ReadOnlySpan<byte> request)
    {
        var arguments = Arguments(response, request, Wire.Limits.Length, "Hapticore scroll table max point count");
        return new RazerHapticoreScrollTableMaxPointCountState(
            ReadUInt16BigEndian(arguments, Wire.Limits[0]),
            ReadUInt16BigEndian(arguments, Wire.Limits[1]),
            ReadUInt16BigEndian(arguments, Wire.Limits[2]));
    }

    public static RazerHapticoreScrollLibraryVersionState ParseLibraryVersion(
        ReadOnlySpan<byte> response,
        ReadOnlySpan<byte> request)
    {
        var arguments = Arguments(response, request, Wire.Pair.Length, "Hapticore scroll library version");
        return new RazerHapticoreScrollLibraryVersionState(arguments[Wire.Pair[0]], arguments[Wire.Pair[1]]);
    }

    public static RazerHapticoreScrollStageInformationState ParseStageInformation(
        ReadOnlySpan<byte> response,
        ReadOnlySpan<byte> request)
    {
        var arguments = Arguments(response, request, StageInformationSize, "Hapticore scroll stage information");
        var stageTypes = new RazerHapticoreScrollStageType[MaxStage];
        for (var index = 0; index < stageTypes.Length; index++)
        {
            stageTypes[index] = (RazerHapticoreScrollStageType)arguments[Wire.Stages.Length + index];
        }

        return new RazerHapticoreScrollStageInformationState(
            arguments[Wire.Stages[0]],
            arguments[Wire.Stages[1]],
            arguments[Wire.Stages[2]],
            stageTypes);
    }

    public static RazerHapticoreScrollBrowserModeState ParseBrowserMode(
        ReadOnlySpan<byte> response,
        ReadOnlySpan<byte> request)
    {
        var arguments = Arguments(response, request, Wire.Single.Length, "Hapticore scroll browser mode");
        return new RazerHapticoreScrollBrowserModeState(arguments[Wire.Single[0]] != 0);
    }

    public static RazerHapticoreScrollGeneratorCustomMetaDataState ParseGeneratorCustomMetaData(
        ReadOnlySpan<byte> response,
        ReadOnlySpan<byte> request)
    {
        var arguments = Arguments(response, request, MinimumMetadata, "Hapticore scroll generator custom metadata");
        return new RazerHapticoreScrollGeneratorCustomMetaDataState(
            arguments[Wire.Metadata[0]],
            arguments[Wire.Metadata[1]],
            arguments[Wire.Metadata[2]],
            arguments[Wire.Metadata[3]] != 0,
            arguments[Wire.Metadata[4]] != 0,
            arguments[Wire.Metadata[5]],
            arguments[Wire.Metadata[6]],
            arguments[Wire.Metadata[7]],
            arguments[Wire.Metadata[8]],
            ReadDirection(arguments, Wire.Metadata[9]),
            ReadDirection(arguments, Wire.Metadata[10]));
    }

    // The middleware reports the request's profile and stage, not response bytes.
    public static RazerHapticoreScrollProfileStageState ParseStageReset(
        ReadOnlySpan<byte> response,
        ReadOnlySpan<byte> request)
    {
        Arguments(response, request, Wire.Pair.Length, "Hapticore scroll stage reset");
        var requestArguments = request[RazerFeatureReport.ArgumentsOffset..];
        return new RazerHapticoreScrollProfileStageState(requestArguments[Wire.Pair[0]], requestArguments[Wire.Pair[1]]);
    }

    private static ReadOnlySpan<byte> Arguments(
        ReadOnlySpan<byte> response,
        ReadOnlySpan<byte> request,
        byte minimumArguments,
        string feature)
    {
        if (!RazerFeatureReport.IsSuccessfulResponse(request, response, minimumArguments))
        {
            throw new InvalidOperationException(
                $"{feature} returned an invalid or out-of-order feature report.");
        }

        return response.Slice(
            RazerFeatureReport.ArgumentsOffset,
            response[RazerFeatureReport.DataSizeOffset]);
    }

    private static float ReadSingle(ReadOnlySpan<byte> arguments, int offset) =>
        BinaryPrimitives.ReadSingleLittleEndian(arguments.Slice(offset, 4));

    private static ushort ReadUInt16BigEndian(ReadOnlySpan<byte> arguments, int offset) =>
        BinaryPrimitives.ReadUInt16BigEndian(arguments.Slice(offset, 2));

    private static void ValidateProfile(byte profileId)
    {
        if (profileId is < 1 or > MaxProfileId)
        {
            throw new ArgumentOutOfRangeException(
                nameof(profileId),
                profileId,
                $"Hapticore scroll profile ids are 1 through {MaxProfileId}.");
        }
    }

    private static void ValidateStage(byte stage)
    {
        if (stage is < 1 or > MaxStage)
        {
            throw new ArgumentOutOfRangeException(
                nameof(stage),
                stage,
                $"Hapticore scroll stages are 1 through {MaxStage}.");
        }
    }

    private static void ValidateTableClass(RazerHapticoreScrollTableClass tableClass)
    {
        if (!Enum.IsDefined(tableClass))
        {
            throw new ArgumentOutOfRangeException(nameof(tableClass), tableClass, "Unknown generator table class.");
        }
    }

    private static void ValidateDirection(
        RazerHapticoreScrollDirection direction,
        string parameterName)
    {
        ArgumentNullException.ThrowIfNull(direction, parameterName);
        if (direction.ControlPoints is null ||
            direction.ControlPoints.Count != DirectionControlPointCount)
        {
            throw new ArgumentException(
                $"A Hapticore scroll direction needs {DirectionControlPointCount} control points.",
                parameterName);
        }
    }

    private static void WriteDirection(
        Span<byte> arguments,
        int offset,
        RazerHapticoreScrollDirection direction)
    {
        for (var index = 0; index < DirectionControlPointCount; index++)
        {
            var point = direction.ControlPoints[index];
            arguments[offset + index * Wire.Pair.Length + Wire.Pair[0]] = point.X;
            arguments[offset + index * Wire.Pair.Length + Wire.Pair[1]] = point.Y;
        }

        DirectionPadding.CopyTo(arguments[(offset + DirectionControlPointCount * Wire.Pair.Length)..]);
    }

    private static RazerHapticoreScrollDirection ReadDirection(
        ReadOnlySpan<byte> arguments,
        int offset)
    {
        var points = new RazerHapticoreScrollControlPoint[DirectionControlPointCount];
        for (var index = 0; index < points.Length; index++)
        {
            points[index] = new RazerHapticoreScrollControlPoint(
                arguments[offset + index * Wire.Pair.Length + Wire.Pair[0]],
                arguments[offset + index * Wire.Pair.Length + Wire.Pair[1]]);
        }

        return new RazerHapticoreScrollDirection(points);
    }
}
