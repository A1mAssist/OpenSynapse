using OpenSynapse.Core.DevicePacks;

namespace OpenSynapse.Windows.Protocols;

public enum BladeWaveDirection : byte
{
    Left = 0x01,
    Right = 0x02,
}

public readonly record struct RazerRgb(byte Red, byte Green, byte Blue);

/// <summary>
/// Source-backed request builders for the Blade matrix protocol.
/// The 7 x 16 logical canvas and 6 x 17 device frame in this file belong to the
/// 2025-family layout; 2024 16-column panels use <see cref="BladeLightingLayout16"/>.
/// </summary>
public static class BladeLightingProtocol
{
    public const int Rows = 6;
    public const int Columns = 17;

    private static byte TransactionId => BladeWire.Matrix.Transaction;

    public static byte[] CreateLightingEngineGateRequest(byte transactionId) =>
        RazerMatrixWire.Extended.Encode("custom-short").Create(transactionId);

    public static byte[] CreateCustomFrameEffectRequest(byte transactionId) =>
        RazerMatrixWire.Standard.Encode(RazerHidLightingEffect.Custom)
            .Create(ValidateMatrixTransactionId(transactionId));

    public static byte[][] CreateMatrixFrameRequests(IReadOnlyList<RazerRgb> frame) =>
        CreateMatrixFrameRequests(frame, Rows, Columns);

    public static byte[][] CreateMatrixFrameRequests(
        IReadOnlyList<RazerRgb> frame,
        int rows,
        int columns)
    {
        ArgumentNullException.ThrowIfNull(frame);
        ValidateMatrixDimensions(rows, columns);
        if (frame.Count != rows * columns)
        {
            throw new ArgumentException(
                $"A Blade lighting frame must contain exactly {rows} x {columns} colors.",
                nameof(frame));
        }

        var requests = new byte[rows + 1][];
        for (byte row = 0; row < rows; row++)
        {
            var offset = row * columns;
            requests[row] = CreateMatrixRowRequest(
                (byte)(row + 1),
                row,
                0,
                frame.Skip(offset).Take(columns).ToArray(),
                rows,
                columns);
        }
        requests[rows] = CreateCustomFrameEffectRequest(checked((byte)(rows + 1)));
        return requests;
    }

    public static byte[] CreateOffRequest() =>
        CreateEffectRequest(RazerHidLightingEffect.Off);

    public static byte[] CreateWaveRequest(BladeWaveDirection direction)
    {
        if (!Enum.IsDefined(direction))
        {
            throw new ArgumentOutOfRangeException(nameof(direction));
        }

        return CreateEffectRequest(RazerHidLightingEffect.Wave, new(Direction: (byte)direction));
    }

    public static byte[] CreateSpectrumRequest() =>
        CreateEffectRequest(RazerHidLightingEffect.Spectrum);

    public static byte[] CreateReactiveRequest(byte speed, RazerRgb color)
    {
        if (speed is < 1 or > 4)
        {
            throw new ArgumentOutOfRangeException(nameof(speed));
        }

        return RazerMatrixWire.Standard.Encode("blade-reactive", new(Speed: speed, Primary: color)).Create(TransactionId);
    }

    public static byte[] CreateStaticRequest(RazerRgb color) =>
        CreateEffectRequest(RazerHidLightingEffect.Static, new(Primary: color));

    public static byte[] CreateBreathingRandomRequest() =>
        CreateEffectRequest(RazerHidLightingEffect.BreathingRandom);

    public static byte[] CreateBreathingSingleRequest(RazerRgb color) =>
        CreateEffectRequest(RazerHidLightingEffect.BreathingSingle, new(Primary: color));

    public static byte[] CreateBreathingDualRequest(RazerRgb first, RazerRgb second) =>
        CreateEffectRequest(RazerHidLightingEffect.BreathingDual, new(Primary: first, Secondary: second));

    public static byte[] CreateStarlightRandomRequest(byte speed) =>
        CreateStarlightRequest(speed, 0x03, default, default);

    public static byte[] CreateStarlightSingleRequest(byte speed, RazerRgb color) =>
        CreateStarlightRequest(speed, 0x01, color, default);

    public static byte[] CreateStarlightDualRequest(
        byte speed,
        RazerRgb first,
        RazerRgb second) =>
        CreateStarlightRequest(speed, 0x02, first, second);

    public static byte[] CreateMatrixRowRequest(
        byte transactionId,
        byte row,
        byte startColumn,
        IReadOnlyList<RazerRgb> colors) =>
        CreateMatrixRowRequest(transactionId, row, startColumn, colors, Rows, Columns);

    public static byte[] CreateMatrixRowRequest(
        byte transactionId,
        byte row,
        byte startColumn,
        IReadOnlyList<RazerRgb> colors,
        int rows,
        int columns)
    {
        ArgumentNullException.ThrowIfNull(colors);
        ValidateMatrixTransactionId(transactionId);
        ValidateMatrixDimensions(rows, columns);
        if (row >= rows)
        {
            throw new ArgumentOutOfRangeException(nameof(row));
        }
        if (colors.Count == 0 || startColumn >= columns || startColumn + colors.Count > columns)
        {
            throw new ArgumentOutOfRangeException(nameof(colors));
        }

        return RazerMatrixWire.StandardRow.Encode(true, row, startColumn, colors, static color => color)
            .Create(transactionId);
    }

    private static byte[] CreateEffectRequest(RazerHidLightingEffect effect, RazerMatrixWire.Fields fields = default) =>
        RazerMatrixWire.Standard.Encode(effect, fields).Create(TransactionId);

    private static byte ValidateMatrixTransactionId(byte transactionId) =>
        RazerFeatureTransport.Routing.IsSessionValue(transactionId)
            ? transactionId
            : throw new ArgumentOutOfRangeException(nameof(transactionId));

    private static void ValidateMatrixDimensions(int rows, int columns)
    {
        if (rows is < 1 or > 7 || columns is < 1 or > 22)
        {
            throw new ArgumentOutOfRangeException(nameof(rows), "Blade matrix dimensions must be 1..7 rows and 1..22 columns.");
        }
    }

    private static class Starlight
    {
        private static readonly PackJson[] Layout = TrustedHidData.Load("razer-matrix")["effects"]["standard"]
            ["payloads"][BladeWire.Matrix.Starlight].Array(1, 80);
        internal static readonly int Mode = Offset("mode"), Speed = Offset("speed");
        private static readonly int R1 = Offset("r1"), G1 = Offset("g1"), B1 = Offset("b1"),
            R2 = Offset("r2"), G2 = Offset("g2"), B2 = Offset("b2");

        private static int Offset(string field)
        {
            var offset = Array.FindIndex(Layout, slot => slot.Element.ValueKind == System.Text.Json.JsonValueKind.String && slot.Text() == field);
            return offset >= 0 ? offset : throw Layout[0].Error($"missing-starlight-{field}");
        }

        internal static RazerRgb First(ReadOnlySpan<byte> data) => new(data[R1], data[G1], data[B1]);
        internal static RazerRgb Second(ReadOnlySpan<byte> data) => new(data[R2], data[G2], data[B2]);
    }

    internal static void ValidatePreparedStarlightRequest(ReadOnlySpan<byte> report)
    {
        RazerFeatureReport.ValidatePreparedRequest(report);
        // Rebuild with the production matrix template. Report ID belongs to the caller;
        // the full remaining frame (including unused colors and padding) must match.
        var data = report[RazerFeatureReport.ArgumentsOffset..];
        var speed = data[Starlight.Speed];
        if (speed is < 1 or > 3)
            throw new ArgumentException("The prebuilt Starlight report is invalid.", nameof(report));
        var expected = data[Starlight.Mode] switch
        {
            1 => CreateStarlightSingleRequest(speed, Starlight.First(data)),
            2 => CreateStarlightDualRequest(speed, Starlight.First(data), Starlight.Second(data)),
            3 => CreateStarlightRandomRequest(speed),
            _ => throw new ArgumentException("The prebuilt Starlight report has an invalid color mode.", nameof(report)),
        };
        if (!report[1..].SequenceEqual(expected.AsSpan(1)))
            throw new ArgumentException("The prebuilt Starlight report is invalid.", nameof(report));
    }

    private static byte[] CreateStarlightRequest(
        byte speed,
        byte colorMode,
        RazerRgb first,
        RazerRgb second)
    {
        if (speed is < 1 or > 3)
        {
            throw new ArgumentOutOfRangeException(nameof(speed));
        }

        // 0233/02C6 rzDevice25 03:0A StarlightField declares nine data bytes.
        return RazerMatrixWire.Standard.Encode(BladeWire.Matrix.Starlight,
            new(Mode: colorMode, Speed: speed, Primary: first, Secondary: second)).Create(TransactionId);
    }
}
