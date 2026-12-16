namespace OpenSynapse.Windows.Lighting;

public enum RazerASRockBoardEdition
{
    B550TaichiRazerEdition = 0,
    X570TaichiRazerEdition = 128,
    Z690TaichiRazerEdition = 129,
}

public enum RazerASRockChannel
{
    Channel12V1 = 0,
    Channel12V2 = 1,
    Channel5V1 = 2,
    Channel5V2 = 3,
    Pch = 4,
    IoCover = 5,
    Side = 6,
}

/// <summary>
/// Native ASRock static/pattern ids from the official 68560 module.
/// </summary>
public enum RazerASRockEffect
{
    Off = 0,
    Static = 1,
    Breathing = 2,
    Strobe = 3,
    Cycling = 4,
    Random = 5,
    Music = 6,
    Wave = 7,
    Spring = 8,
    Stack = 9,
    Cram = 10,
    Scan = 11,
    Neon = 12,
    Water = 13,
    Rainbow = 14,
}

public readonly record struct RazerASRockColor(byte Red, byte Green, byte Blue)
{
    public static readonly RazerASRockColor DefaultRed = new(255, 0, 0);
}

public enum RazerASRockStatus
{
    NotInitialized,
    Ready,
    UnsupportedMainboard,
    BoardQueryFailed,
    NativeMissing,
    NativeLoadFailed,
    ServiceUnavailable,
    InitializeFailed,
    DeviceInitFailed,
    UnsupportedEdition,
    NativeFailure,
}

public sealed record RazerASRockAvailability(
    RazerASRockStatus Status,
    string? Message = null,
    string? BoardProduct = null,
    RazerASRockBoardEdition? Edition = null,
    string? DllPath = null,
    string? DllVersion = null)
{
    public bool IsReady => Status == RazerASRockStatus.Ready;

    public static readonly RazerASRockAvailability NotInitialized = new(RazerASRockStatus.NotInitialized);
}

public sealed class RazerASRockException : Exception
{
    public RazerASRockException(
        string message,
        Exception? innerException = null,
        bool rollbackAttempted = false,
        bool rollbackSucceeded = false)
        : base(message, innerException)
    {
        RollbackAttempted = rollbackAttempted;
        RollbackSucceeded = rollbackSucceeded;
    }

    public bool RollbackAttempted { get; }

    public bool RollbackSucceeded { get; }
}

public static class RazerASRockBoardCatalog
{
    public const ushort ProductId = 0x030A;

    private static readonly IReadOnlyDictionary<string, RazerASRockBoardEdition> Boards =
        new Dictionary<string, RazerASRockBoardEdition>(StringComparer.OrdinalIgnoreCase)
        {
            ["ASRock B550 Taichi Razer Edition"] = RazerASRockBoardEdition.B550TaichiRazerEdition,
            ["ASRock X570 Taichi Razer Edition"] = RazerASRockBoardEdition.X570TaichiRazerEdition,
            ["ASRock Z690 Taichi Razer Edition"] = RazerASRockBoardEdition.Z690TaichiRazerEdition,
        };

    public static IReadOnlyCollection<string> SupportedProducts =>
        (IReadOnlyCollection<string>)Boards.Keys;

    /// <summary>
    /// Win32_BaseBoard.Product on these boards omits the "ASRock " prefix; the
    /// official ASROCK_EDITION_TO_NAME_MAP has the same three names without it.
    /// </summary>
    public static bool TryResolve(string? product, out RazerASRockBoardEdition edition)
    {
        edition = default;
        var normalized = Normalize(product);
        if (normalized is null)
        {
            return false;
        }

        if (Boards.TryGetValue(normalized, out edition))
        {
            return true;
        }

        // WMI is expected to return the bare product name. Accept the common
        // ASRock-prefixed spelling only for these exact three board names.
        return Boards.TryGetValue("ASRock " + normalized, out edition);
    }

    private static string? Normalize(string? product)
    {
        if (string.IsNullOrWhiteSpace(product))
        {
            return null;
        }

        return string.Join(' ', product.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
    }
}

public static class RazerASRockProtocol
{
    private static readonly int[] MaxLedsByChannel = [1, 1, 80, 80, 43, 7, 11];

    public static int MaxLedCount(RazerASRockChannel channel)
    {
        var value = (int)channel;
        if (value < 0 || value >= MaxLedsByChannel.Length)
        {
            throw new ArgumentOutOfRangeException(nameof(channel));
        }

        return MaxLedsByChannel[value];
    }

    public static RazerASRockChannel ValidateChannel(RazerASRockChannel channel)
    {
        var value = (int)channel;
        if (value is < 0 or > 6)
        {
            throw new ArgumentOutOfRangeException(nameof(channel));
        }

        return channel;
    }

    /// <summary>
    /// Exact rzASRock convertChromaEffectIdToASRockEffectId mapping. Unmapped ids
    /// pass through unchanged, as they do in the middleware, but ids outside the
    /// verified 0..14 Chroma range are rejected.
    /// </summary>
    public static RazerASRockEffect MapChromaEffectId(int chromaEffectId)
    {
        if (chromaEffectId is < 0 or > 14)
        {
            throw new ArgumentOutOfRangeException(
                nameof(chromaEffectId),
                chromaEffectId,
                "Chroma effect id must be between 0 and 14.");
        }

        return chromaEffectId switch
        {
            0 => RazerASRockEffect.Off,
            1 => RazerASRockEffect.Static,
            2 => RazerASRockEffect.Breathing,
            10 => RazerASRockEffect.Music,
            4 => RazerASRockEffect.Wave,
            6 => RazerASRockEffect.Water,
            12 => RazerASRockEffect.Cycling,
            _ => (RazerASRockEffect)chromaEffectId,
        };
    }
}
