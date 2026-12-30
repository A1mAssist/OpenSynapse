using System.Buffers.Binary;
using OpenSynapse.Core.DevicePacks;
using Wire = OpenSynapse.Windows.Protocols.RazerMouseExtrasWire;

namespace OpenSynapse.Windows.Protocols;

public sealed record RazerHidDynamicSensitivity(
    bool Enabled,
    byte Mode,
    IReadOnlyList<float>? CustomCurve = null);

public static class RazerDynamicSensitivityProtocol
{
    // 00C0/6120.8edb169da43f3f616033.js: acceleration state/mode and curve-data builders;
    // taskRunner writes 250 Float32Array values in 32-byte chunks, with a 15 ms gap after full chunks.
    private static readonly PackJson Spec = Wire.Definition["curve"].Object("profile", "mode", "points", "successStatus", "packetDelayMs");
    public static byte CommandClass => Wire.Sensitivity["GetState"].Class;
    public static byte ProfileId { get; } = Spec["profile"].Byte();
    public const byte CustomMode = 3;
    public const int CustomCurvePointCount = 250;
    private static readonly byte CurveMode = (byte)Spec["mode"].Integer(CustomMode, CustomMode);
    private static readonly byte CurveCount = (byte)Spec["points"].Integer(CustomCurvePointCount, CustomCurvePointCount);
    private static readonly byte Success = Spec["successStatus"].Byte();
    internal static int PacketDelayMs { get; } = Spec["packetDelayMs"].Integer(1, 1000);
    public static byte CurveDataSize => Wire.Sensitivity["GetCurve"].Size;
    public static int PointsPerPacket { get; } = (CurveDataSize - Wire.Curve.Length) / sizeof(float);

    static RazerDynamicSensitivityProtocol()
    {
        if (PointsPerPacket < 1 || Wire.Curve.Length + PointsPerPacket * sizeof(float) != CurveDataSize ||
            CurveDataSize != Wire.Sensitivity["SetCurve"].Size)
            throw Spec.Error("invalid-curve-packet-size");
    }

    // The firmware stores float32 verbatim, but a mismatch smaller than this is
    // below anything the editor can express and must not fail an otherwise good write.
    public const float CurveComparisonTolerance = 1e-4f;
    // Synapse stores the editor's anchors (CustomUserGraphPoints) separately from
    // the 250-point sensor table. Its custom chart reaches a ratio of 6.0 (the
    // Classic preset only covers 1.0..1.6). 0.2 keeps sub-1.0 curves while the
    // lowest supported curve still peaks at 70 * 0.2 = 14, above the legacy-table
    // detection floor.
    public const float CurveMinimumRatio = 0.2f;
    public const float CurveMaximumRatio = 6.0f;
    public const float CurveNeutralRatio = 1.0f;
    // The device table is not the ratio drawn by the editor: it holds output speed
    // in counts/ms for 250 input speeds from 0 to 70 counts/ms. Writing the ratio
    // itself makes the firmware cap the pointer at roughly 1 count/ms.
    public const float CurveInputSpeedMaximum = 70f;
    // beta19 and earlier wrote the editor ratio into the output table; such a table
    // never reaches a usable speed and can be recognized without guessing.
    // Any supported curve (minimum ratio 0.2) reaches at least 14 at input speed 70.
    public const float SensorAccelerationMinimumPlausiblePeak = 10f;

    public static float[] CreateNeutralCurve()
    {
        var curve = new float[CustomCurvePointCount];
        Array.Fill(curve, CurveNeutralRatio);
        return curve;
    }

    public static float[] ToSensorAccelerations(ReadOnlySpan<float> ratios)
    {
        if (ratios.Length != CustomCurvePointCount)
            throw new ArgumentException("A dynamic sensitivity curve must contain 250 ratios.", nameof(ratios));
        _ = ValidatedRatio(ratios[0]);
        var table = new float[CustomCurvePointCount];
        for (var index = 1; index < table.Length; index++)
        {
            table[index] = CurveInputSpeedMaximum * index / (table.Length - 1) * ValidatedRatio(ratios[index]);
        }
        return table;
    }

    /// <summary>
    /// Converts a stored output-speed table back to the editor's ratio curve.
    /// Returns null when the table cannot be a real acceleration table (for
    /// example ratio values written by beta19 and earlier).
    /// </summary>
    public static float[]? FromSensorAccelerations(ReadOnlySpan<float> table)
    {
        if (table.Length != CustomCurvePointCount) return null;
        var peak = 0f;
        foreach (var value in table)
        {
            if (!float.IsFinite(value)) return null;
            peak = Math.Max(peak, value);
        }
        if (peak < SensorAccelerationMinimumPlausiblePeak) return null;

        var ratios = new float[CustomCurvePointCount];
        for (var index = 1; index < ratios.Length; index++)
        {
            var inputSpeed = CurveInputSpeedMaximum * index / (ratios.Length - 1);
            ratios[index] = Math.Clamp(table[index] / inputSpeed, CurveMinimumRatio, CurveMaximumRatio);
        }
        // table[0] is always 0 and carries no ratio; continue from the first
        // measured sample so a loaded curve stays continuous at zero speed.
        ratios[0] = ratios[1];
        return ratios;
    }

    public static byte[] CreateGetStateRequest(byte transactionId) =>
        Wire.Sensitivity.Request(transactionId, "GetState", Wire.Pair.Payload(ProfileId));

    public static byte[] CreateSetStateRequest(byte transactionId, bool enabled) =>
        Wire.Sensitivity.Request(transactionId, "SetState", Wire.Pair.Payload(ProfileId, enabled ? (byte)1 : (byte)0));

    public static byte[] CreateGetModeRequest(byte transactionId) =>
        Wire.Sensitivity.Request(transactionId, "GetMode", Wire.Pair.Payload(ProfileId));

    public static byte[] CreateSetModeRequest(byte transactionId, byte mode)
    {
        ArgumentOutOfRangeException.ThrowIfGreaterThan(mode, CustomMode);
        return Wire.Sensitivity.Request(transactionId, "SetMode", Wire.Pair.Payload(ProfileId, mode));
    }

    private static byte[] CurveHeader(int pointOffset, int count)
    {
        ValidateChunk(pointOffset, count);
        return Wire.Curve.Payload(ProfileId, CurveMode, CurveCount, (byte)pointOffset, (byte)count);
    }

    public static byte[] CreateGetCurveDataRequest(byte transactionId, int pointOffset, int pointCount) =>
        Wire.Sensitivity.Request(transactionId, "GetCurve", CurveHeader(pointOffset, pointCount));

    public static byte[] CreateSetCurveDataRequest(byte transactionId, int pointOffset, ReadOnlySpan<float> points)
    {
        var arguments = new byte[CurveDataSize];
        CurveHeader(pointOffset, points.Length).CopyTo(arguments, 0);
        for (var index = 0; index < points.Length; index++)
        {
            if (!float.IsFinite(points[index]))
                throw new ArgumentException("Dynamic sensitivity curve points must be finite.", nameof(points));
            BinaryPrimitives.WriteSingleLittleEndian(arguments.AsSpan(Wire.Curve.Length + index * sizeof(float)), points[index]);
        }
        return Wire.Sensitivity.Request(transactionId, "SetCurve", arguments);
    }

    public static bool ParseEnabled(ReadOnlySpan<byte> response, ReadOnlySpan<byte> request)
    {
        var value = Payload(response, request, Wire.Pair.Length, Wire.Pair[0])[Wire.Pair[1]];
        if (value > 1) throw new InvalidDataException("Dynamic sensitivity returned an unknown enabled state.");
        return value == 1;
    }

    public static byte ParseMode(ReadOnlySpan<byte> response, ReadOnlySpan<byte> request)
    {
        var value = Payload(response, request, Wire.Pair.Length, Wire.Pair[0])[Wire.Pair[1]];
        if (value > CustomMode) throw new InvalidDataException("Dynamic sensitivity returned an unknown mode.");
        return value;
    }

    public static float[] ParseCurveData(ReadOnlySpan<byte> response, ReadOnlySpan<byte> request)
    {
        var fields = Wire.Curve;
        var arguments = Payload(response, request, CurveDataSize, fields[0]);
        var requested = request.Slice(RazerFeatureReport.ArgumentsOffset, fields.Length);
        ValidateChunk(requested[fields[3]], requested[fields[4]]);
        if (requested[fields[1]] != CurveMode || requested[fields[2]] != CurveCount ||
            !arguments[..fields.Length].SequenceEqual(requested))
            throw new InvalidDataException("Dynamic sensitivity returned a different curve chunk.");

        var points = new float[requested[fields[4]]];
        for (var index = 0; index < points.Length; index++)
        {
            points[index] = BinaryPrimitives.ReadSingleLittleEndian(arguments[(fields.Length + index * sizeof(float))..]);
            if (!float.IsFinite(points[index]))
                throw new InvalidDataException("Dynamic sensitivity returned a non-finite curve point.");
        }
        return points;
    }

    public static void Validate(RazerHidDynamicSensitivity state)
    {
        ArgumentNullException.ThrowIfNull(state);
        if (!state.Enabled) return;
        ArgumentOutOfRangeException.ThrowIfGreaterThan(state.Mode, CustomMode);
        if (state.Mode != CustomMode) return;
        if (state.CustomCurve is not { Count: CustomCurvePointCount } curve)
            throw new ArgumentException("Custom dynamic sensitivity requires exactly 250 ratios.", nameof(state));
        foreach (var ratio in curve) _ = ValidatedRatio(ratio);
    }

    public static bool SameDynamicSensitivity(RazerHidDynamicSensitivity expected, RazerHidDynamicSensitivity actual)
    {
        ArgumentNullException.ThrowIfNull(expected);
        ArgumentNullException.ThrowIfNull(actual);
        if (expected.Enabled != actual.Enabled) return false;
        if (!expected.Enabled) return true;
        if (expected.Mode != actual.Mode || expected.Mode > CustomMode) return false;
        return expected.Mode != CustomMode ||
            (expected.CustomCurve is { Count: CustomCurvePointCount } expectedCurve &&
             actual.CustomCurve is { Count: CustomCurvePointCount } actualCurve &&
             expectedCurve.All(float.IsFinite) &&
             // The firmware table has no separate ratio at zero input speed.
             expectedCurve.Skip(1).Zip(actualCurve.Skip(1)).All(pair =>
                 Math.Abs(pair.First - pair.Second) <= CurveComparisonTolerance));
    }

    private static void ValidateChunk(int pointOffset, int pointCount)
    {
        if (pointOffset < 0 || pointOffset >= CustomCurvePointCount ||
            pointCount < 1 || pointCount > PointsPerPacket || pointOffset + pointCount > CustomCurvePointCount)
            throw new ArgumentOutOfRangeException(nameof(pointOffset), $"A curve chunk must contain 1..{PointsPerPacket} points within the {CustomCurvePointCount}-point curve.");
    }

    private static float ValidatedRatio(float ratio)
    {
        if (!float.IsFinite(ratio) || ratio < CurveMinimumRatio || ratio > CurveMaximumRatio)
            throw new ArgumentOutOfRangeException(nameof(ratio),
                FormattableString.Invariant(
                    $"Dynamic sensitivity ratios must stay between {CurveMinimumRatio:0.0#} and {CurveMaximumRatio:0.0#}."));
        return ratio;
    }

    private static ReadOnlySpan<byte> Payload(ReadOnlySpan<byte> response, ReadOnlySpan<byte> request, byte size, int profile)
    {
        if (!RazerFeatureReport.MatchesCommand(request, response) ||
            request[RazerFeatureReport.CommandClassOffset] != CommandClass || response[1] != Success ||
            response[RazerFeatureReport.DataSizeOffset] != size || response[RazerFeatureReport.ArgumentsOffset + profile] != ProfileId)
            throw new InvalidDataException("Dynamic sensitivity returned an invalid or unsuccessful feature report.");
        return response.Slice(RazerFeatureReport.ArgumentsOffset, size);
    }
}
