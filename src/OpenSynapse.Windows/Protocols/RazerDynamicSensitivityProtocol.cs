using System.Buffers.Binary;

namespace OpenSynapse.Windows.Protocols;

public sealed record RazerHidDynamicSensitivity(
    bool Enabled,
    byte Mode,
    IReadOnlyList<float>? CustomCurve = null);

public static class RazerDynamicSensitivityProtocol
{
    // 00C0/6120.8edb169da43f3f616033.js: acceleration state/mode and curve-data builders;
    // taskRunner writes 250 Float32Array values in 32-byte chunks, with a 15 ms gap after full chunks.
    public const byte CommandClass = 0x0B;
    public const byte ProfileId = 1;
    public const byte CustomMode = 3;
    public const int CustomCurvePointCount = 250;
    public const int PointsPerPacket = 8;
    public const byte CurveDataSize = 37;
    // The firmware stores float32 verbatim, but a mismatch smaller than this is
    // below anything the editor can express and must not fail an otherwise good write.
    public const float CurveComparisonTolerance = 1e-4f;
    public const float CurveMinimumRatio = 1.0f;
    public const float CurveMaximumRatio = 1.6f;

    /// <summary>
    /// A visual approximation of Synapse's natural curve, measured from its editor
    /// screenshot (rises from 1.0 to about 1.5 over the first 20 counts/ms, then
    /// flat). The exact template values are not exposed by the audited bundles;
    /// this is only a starting point, never written as a built-in mode.
    /// </summary>
    public static float[] CreateDefaultCurve()
    {
        var curve = new float[CustomCurvePointCount];
        for (var index = 0; index < curve.Length; index++)
        {
            var speed = 70.0 * index / (curve.Length - 1);
            curve[index] = (float)(CurveMinimumRatio + 0.5 * (1 - Math.Exp(-speed / 5.0)));
        }
        return curve;
    }

    public static byte[] CreateGetStateRequest(byte transactionId) =>
        RazerFeatureReport.CreateRequest(transactionId, 2, CommandClass, 0x90, [ProfileId, 0]);

    public static byte[] CreateSetStateRequest(byte transactionId, bool enabled) =>
        RazerFeatureReport.CreateRequest(transactionId, 2, CommandClass, 0x10,
            [ProfileId, enabled ? (byte)1 : (byte)0]);

    public static byte[] CreateGetModeRequest(byte transactionId) =>
        RazerFeatureReport.CreateRequest(transactionId, 2, CommandClass, 0x91, [ProfileId, 0]);

    public static byte[] CreateSetModeRequest(byte transactionId, byte mode)
    {
        ArgumentOutOfRangeException.ThrowIfGreaterThan(mode, CustomMode);
        return RazerFeatureReport.CreateRequest(transactionId, 2, CommandClass, 0x11, [ProfileId, mode]);
    }

    public static byte[] CreateGetCurveDataRequest(byte transactionId, int pointOffset, int pointCount)
    {
        ValidateChunk(pointOffset, pointCount);
        return RazerFeatureReport.CreateRequest(transactionId, CurveDataSize, CommandClass, 0x93,
            [ProfileId, CustomMode, CustomCurvePointCount, (byte)pointOffset, (byte)pointCount]);
    }

    public static byte[] CreateSetCurveDataRequest(byte transactionId, int pointOffset, ReadOnlySpan<float> points)
    {
        ValidateChunk(pointOffset, points.Length);
        var arguments = new byte[CurveDataSize];
        arguments[0] = ProfileId;
        arguments[1] = CustomMode;
        arguments[2] = CustomCurvePointCount;
        arguments[3] = (byte)pointOffset;
        arguments[4] = (byte)points.Length;
        for (var index = 0; index < points.Length; index++)
        {
            if (!float.IsFinite(points[index]))
                throw new ArgumentException("Dynamic sensitivity curve points must be finite.", nameof(points));
            // The middleware copies Float32Array bytes into Uint8Array on Windows.
            BinaryPrimitives.WriteSingleLittleEndian(arguments.AsSpan(5 + index * sizeof(float)), points[index]);
        }
        return RazerFeatureReport.CreateRequest(transactionId, CurveDataSize, CommandClass, 0x13, arguments);
    }

    public static bool ParseEnabled(ReadOnlySpan<byte> response, ReadOnlySpan<byte> request)
    {
        var arguments = Payload(response, request, 2);
        if (arguments[1] > 1)
            throw new InvalidDataException("Dynamic sensitivity returned an unknown enabled state.");
        return arguments[1] == 1;
    }

    public static byte ParseMode(ReadOnlySpan<byte> response, ReadOnlySpan<byte> request)
    {
        var arguments = Payload(response, request, 2);
        if (arguments[1] > CustomMode)
            throw new InvalidDataException("Dynamic sensitivity returned an unknown mode.");
        return arguments[1];
    }

    public static float[] ParseCurveData(ReadOnlySpan<byte> response, ReadOnlySpan<byte> request)
    {
        var arguments = Payload(response, request, CurveDataSize);
        var requested = request.Slice(RazerFeatureReport.ArgumentsOffset, 5);
        ValidateChunk(requested[3], requested[4]);
        if (requested[1] != CustomMode || requested[2] != CustomCurvePointCount ||
            !arguments[..5].SequenceEqual(requested))
            throw new InvalidDataException("Dynamic sensitivity returned a different curve chunk.");

        var points = new float[requested[4]];
        for (var index = 0; index < points.Length; index++)
        {
            points[index] = BinaryPrimitives.ReadSingleLittleEndian(arguments.Slice(5 + index * sizeof(float), sizeof(float)));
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
        if (state.CustomCurve is not { Count: CustomCurvePointCount } curve || curve.Any(point => !float.IsFinite(point)))
            throw new ArgumentException("Custom dynamic sensitivity requires exactly 250 finite float32 points.", nameof(state));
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
             expectedCurve.Zip(actualCurve).All(pair =>
                 Math.Abs(pair.First - pair.Second) <= CurveComparisonTolerance));
    }

    private static void ValidateChunk(int pointOffset, int pointCount)
    {
        if (pointOffset < 0 || pointOffset >= CustomCurvePointCount ||
            pointCount is < 1 or > PointsPerPacket || pointOffset + pointCount > CustomCurvePointCount)
            throw new ArgumentOutOfRangeException(nameof(pointOffset), "A curve chunk must contain 1..8 points within the 250-point curve.");
    }

    private static ReadOnlySpan<byte> Payload(ReadOnlySpan<byte> response, ReadOnlySpan<byte> request, byte size)
    {
        if (!RazerFeatureReport.MatchesCommand(request, response) || request[7] != CommandClass || response[1] != 2 ||
            response[6] != size || response[RazerFeatureReport.ArgumentsOffset] != ProfileId)
            throw new InvalidDataException("Dynamic sensitivity returned an invalid or unsuccessful feature report.");
        return response.Slice(RazerFeatureReport.ArgumentsOffset, size);
    }
}
