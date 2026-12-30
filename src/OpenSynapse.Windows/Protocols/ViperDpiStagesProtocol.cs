namespace OpenSynapse.Windows.Protocols;

public sealed record ViperDpiStage(byte Number, int X, int Y);

public sealed record ViperDpiStagesState(
    byte ActiveStage,
    IReadOnlyList<ViperDpiStage> Stages);

/// <summary>
/// Parser for the source-backed Viper 00B8 persistent DPI-stage GET response.
/// </summary>
public static class ViperDpiStagesProtocol
{
    private const byte VariableStorage = 0x01;

    public static ViperDpiStagesState Parse(ReadOnlySpan<byte> response) =>
        Parse(response, ViperProduct184Protocol.CreateGetDpiStagesRequest());

    internal static ViperDpiStagesState Parse(
        ReadOnlySpan<byte> response,
        ReadOnlySpan<byte> request)
    {
        // 00B8 answers the 0x50-byte request with the 38 bytes it actually uses.
        if (!RazerFeatureReport.IsSuccessfulResponse(
                request,
                response,
                checked((byte)RazerHidMouseProtocol.StageLayout.Size(RazerHidMouseProtocol.StageLayout.MaxCount)),
                allowRemainingPacketsMismatch: true))
        {
            throw new InvalidOperationException("Viper DPI stages returned an invalid or out-of-order feature report.");
        }

        try
        {
            var (storage, active, rows) = RazerHidMouseProtocol.StageLayout.Read(response[RazerFeatureReport.ArgumentsOffset..]);
            if (storage != VariableStorage)
                throw new InvalidOperationException($"Viper DPI stages returned an incorrect storage ID: 0x{storage:X2}.");
            var stages = new ViperDpiStage[rows.Length];
            for (int i = 0; i < rows.Length; i++)
            {
                var row = rows[i];
                if (!IsValidDpi(row.X) || !IsValidDpi(row.Y))
                    throw new InvalidOperationException(
                        $"Viper DPI stage {row.Number} is outside 100..30000 with a step of 50: {row.X} x {row.Y}.");
                stages[i] = new(row.Number, row.X, row.Y);
            }
            return new(active, stages);
        }
        catch (InvalidDataException error) { throw new InvalidOperationException(error.Message, error); }
    }

    public static string Format(ViperDpiStagesState state) =>
        $"Active {state.ActiveStage}/{state.Stages.Count}: " +
        string.Join(", ", state.Stages.Select(stage => $"{stage.Number}={stage.X}x{stage.Y}"));

    private static bool IsValidDpi(int value) => value is >= 100 and <= 30000 && value % 50 == 0;
}
