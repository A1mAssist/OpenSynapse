namespace OpenSynapse.Windows.Protocols;

/// <summary>
/// Effect reports used by the older rzDevice25LedMatrixBlade generations (023A and
/// the 2024 Blade2 family). The middleware sends 03:0A with the effect id first;
/// unlike the 2026 protocol there is no store/region prefix.
/// </summary>
public static class BladeLightingLedMatrixBladeProtocol
{
    public const int Rows = 6;
    public const int Columns = 16;

    public static byte[] CreateOffRequest(byte transactionId) =>
        CreateEffectRequest(transactionId, RazerHidLightingEffect.Off);

    public static byte[] CreateSpectrumRequest(byte transactionId) =>
        CreateEffectRequest(transactionId, RazerHidLightingEffect.Spectrum);

    public static byte[] CreateStaticRequest(byte transactionId, RazerRgb color) =>
        CreateEffectRequest(transactionId, RazerHidLightingEffect.Static, new(Primary: color));

    public static byte[] CreateBreathingSingleRequest(byte transactionId, RazerRgb color) =>
        CreateEffectRequest(transactionId, RazerHidLightingEffect.BreathingSingle, new(Primary: color));

    public static byte[] CreateWaveRequest(byte transactionId, BladeWaveDirection direction)
    {
        if (!Enum.IsDefined(direction))
        {
            throw new ArgumentOutOfRangeException(nameof(direction));
        }

        return CreateEffectRequest(transactionId, RazerHidLightingEffect.Wave, new(Direction: (byte)direction));
    }

    public static byte[] CreateReactiveRequest(byte transactionId, byte speed, RazerRgb color)
    {
        if (speed is < 1 or > 4)
        {
            throw new ArgumentOutOfRangeException(nameof(speed));
        }

        return RazerMatrixWire.Standard.Encode("blade-reactive", new(Speed: speed, Primary: color)).Create(transactionId);
    }

    public static byte[][] CreateMatrixFrameRequests(IReadOnlyList<RazerRgb> frame)
    {
        int sequence = -1;
        return CreateMatrixFrameRequests(frame, Rows, Columns, () => RazerFeatureTransport.Routing.NextSession(ref sequence));
    }

    public static byte[][] CreateMatrixFrameRequests(
        IReadOnlyList<RazerRgb> frame,
        int rows,
        int columns,
        Func<byte> nextTransactionId)
    {
        ArgumentNullException.ThrowIfNull(frame);
        ArgumentNullException.ThrowIfNull(nextTransactionId);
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
            requests[row] = BladeLightingProtocol.CreateMatrixRowRequest(
                nextTransactionId(),
                row,
                0,
                frame.Skip(offset).Take(columns).ToArray(),
                rows,
                columns);
        }

        requests[rows] = BladeLightingProtocol.CreateCustomFrameEffectRequest(nextTransactionId());
        return requests;
    }

    private static byte[] CreateEffectRequest(byte transactionId, RazerHidLightingEffect effect, RazerMatrixWire.Fields fields = default) =>
        RazerMatrixWire.Standard.Encode(effect, fields).Create(transactionId);
}
