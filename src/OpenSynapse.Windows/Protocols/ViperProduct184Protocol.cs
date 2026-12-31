using OpenSynapse.Core.DevicePacks;
using OpenSynapse.Core.Devices;
using OpenSynapse.Windows.Devices;

namespace OpenSynapse.Windows.Protocols;

/// <summary>
/// Product 184 (Viper V3 HyperSpeed) Protocol 2.5 commands used by the local
/// Synapse product code and already admitted by the capability ledger.
/// </summary>
public static class ViperProduct184Protocol
{
    public const ushort ProductId = 0x00B8;
    public const byte TransactionId = 0x1F;

    private static readonly RazerDeviceManifest Manifest = RazerDeviceRegistry.BuiltIn.Find(0x1532, ProductId)
        ?? throw new InvalidOperationException("Missing built-in Viper 184 manifest.");
    internal static RazerRequestDescriptor Command(string capability) => Manifest.GetRequiredCapability(capability);
    private static byte DpiStorage => Command(CapabilityIds.CurrentDpiGet).Arguments.Span[0];
    internal static byte StageStorage => Command(CapabilityIds.DpiStagesGet).Arguments.Span[0];

    public static byte[] CreateGetBatteryRequest() =>
        Command(CapabilityIds.BatteryGet).CreateRequest();

    public static byte[] CreateGetPollingRateRequest() =>
        Command(CapabilityIds.PollingRateGet).CreateRequest();

    public static byte[] CreateSetPollingRateRequest(int hertz)
    {
        try { return Command(CapabilityIds.PollingRateSet).CreateRequest([RazerHidMouseProtocol.EncodeViper184PollingRate(hertz)]); }
        catch (ArgumentOutOfRangeException)
        {
            throw new ArgumentOutOfRangeException(nameof(hertz),
                "Viper polling rate supports 100, 125, 200, 250, 333, 500, or 1000 Hz.");
        }
    }

    public static byte[] CreateGetDpiRequest() =>
        Command(CapabilityIds.CurrentDpiGet).CreateRequest();

    public static byte[] CreateSetDpiRequest(int x, int y)
    {
        ValidateDpi(x, nameof(x));
        ValidateDpi(y, nameof(y));
        return Command(CapabilityIds.CurrentDpiSet).CreateRequest(
            RazerHidMouseProtocol.DpiLayout.WriteWords(DpiStorage, x, y, byteEncoding: false));
    }

    public static byte[] CreateGetIdleTimeoutRequest() =>
        Command(CapabilityIds.IdleTimeoutGet).CreateRequest();

    public static byte[] CreateSetIdleTimeoutRequest(int seconds)
    {
        if (seconds < MinIdle || seconds > MaxIdle)
        {
            throw new ArgumentOutOfRangeException(nameof(seconds), "Viper sleep timeout must be between 60 and 900 seconds.");
        }

        return Command(CapabilityIds.IdleTimeoutSet).CreateRequest([(byte)(seconds >> 8), (byte)(seconds & 0xFF)]);
    }

    public static byte[] CreateGetLowBatteryThresholdRequest() =>
        Command(CapabilityIds.LowBatteryThresholdGet).CreateRequest();

    public static byte[] CreateSetLowBatteryThresholdRequest(int percent) =>
        Command(CapabilityIds.LowBatteryThresholdSet).CreateRequest([ViperLowBatteryThresholdProtocol.ToRaw(percent)]);

    public static byte[] CreateGetDpiStagesRequest() =>
        Command(CapabilityIds.DpiStagesGet).CreateRequest();

    public static byte[] CreateSetDpiStagesRequest(ViperDpiStagesState state)
    {
        ArgumentNullException.ThrowIfNull(state);
        if (state.Stages is null || state.Stages.Count < 1 || state.Stages.Count > RazerHidMouseProtocol.StageLayout.MaxCount)
        {
            throw new ArgumentOutOfRangeException(nameof(state), "Viper DPI stage count must be between 1 and 5.");
        }
        if (state.ActiveStage is < 1 || state.ActiveStage > state.Stages.Count)
        {
            throw new ArgumentOutOfRangeException(nameof(state), "The active Viper DPI stage must be within the stage table.");
        }

        Span<PackDpiStage> rows = stackalloc PackDpiStage[state.Stages.Count];
        for (var index = 0; index < rows.Length; index++)
        {
            var stage = state.Stages[index];
            if (stage.Number != index + 1)
            {
                throw new ArgumentException("Viper DPI stage numbers must start at 1 and be contiguous.", nameof(state));
            }
            ValidateDpi(stage.X, nameof(state));
            ValidateDpi(stage.Y, nameof(state));
            rows[index] = new(stage.Number, stage.X, stage.Y);
        }
        var arguments = RazerHidMouseProtocol.StageLayout.Encode(ProductId, StageStorage, state.ActiveStage, rows);
        // 00B8 setDPIStages overrides the declared size with 7n+3 (GET remains 80).
        return Command(CapabilityIds.DpiStagesSet).CreateRequest(arguments, checked((byte)arguments.Length));
    }

    public static byte[] CreateSetBatteryChemistryRequest(ViperBatteryChemistry chemistry)
    {
        if (!Enum.IsDefined(chemistry))
        {
            throw new ArgumentOutOfRangeException(nameof(chemistry));
        }

        return Command(CapabilityIds.BatteryChemistrySet).CreateRequest([(byte)chemistry]);
    }

    public static byte[] CreateGetBatteryChemistryRequest() =>
        ViperBatteryChemistryProtocol.CreateGetRequest();

    public static ViperBatteryChemistry ParseBatteryChemistry(ReadOnlySpan<byte> response) =>
        ViperBatteryChemistryProtocol.ParseGetResponse(response);

    public static int ParseBatteryPercent(ReadOnlySpan<byte> response) =>
        ParseBatteryPercent(response, CreateGetBatteryRequest());

    internal static int ParseBatteryPercent(ReadOnlySpan<byte> response, ReadOnlySpan<byte> request)
    {
        ValidateResponse(response, request, 2);
        return (int)Math.Floor(response[RazerFeatureReport.ArgumentsOffset + 1] * 100d / 255d);
    }

    public static int ParsePollingRateHertz(ReadOnlySpan<byte> response) =>
        ParsePollingRateHertz(response, CreateGetPollingRateRequest());

    internal static int ParsePollingRateHertz(ReadOnlySpan<byte> response, ReadOnlySpan<byte> request)
    {
        ValidateResponse(response, request, 1);
        try { return RazerHidMouseProtocol.ParseViper184PollingRate(response[RazerFeatureReport.ArgumentsOffset]); }
        catch (InvalidDataException error) { throw new InvalidOperationException($"Viper {error.Message}", error); }
    }

    public static (int X, int Y) ParseDpi(ReadOnlySpan<byte> response) =>
        ParseDpi(response, CreateGetDpiRequest());

    internal static (int X, int Y) ParseDpi(ReadOnlySpan<byte> response, ReadOnlySpan<byte> request)
    {
        ValidateResponse(response, request, 5);
        if (response[RazerFeatureReport.ArgumentsOffset] != DpiStorage)
        {
            throw new InvalidOperationException("Viper DPI returned an incorrect profile.");
        }

        var (x, y) = RazerHidMouseProtocol.DpiLayout.ReadWords(response[RazerFeatureReport.ArgumentsOffset..], false);
        if (!IsValidDpi(x) || !IsValidDpi(y))
        {
            throw new InvalidOperationException($"Viper returned invalid DPI: {x} x {y}.");
        }
        return (x, y);
    }

    public static int ParseIdleSeconds(ReadOnlySpan<byte> response) =>
        ParseIdleSeconds(response, CreateGetIdleTimeoutRequest());

    internal static int ParseIdleSeconds(ReadOnlySpan<byte> response, ReadOnlySpan<byte> request)
    {
        ValidateResponse(response, request, 2);
        var seconds = (response[RazerFeatureReport.ArgumentsOffset] << 8) |
            response[RazerFeatureReport.ArgumentsOffset + 1];
        if (seconds < MinIdle || seconds > MaxIdle || seconds % IdleReadStep != 0)
        {
            throw new InvalidOperationException($"Viper returned an invalid sleep timeout: {seconds} seconds.");
        }

        return seconds;
    }

    private static void ValidateDpi(int value, string parameterName)
    {
        if (!IsValidDpi(value))
        {
            throw new ArgumentOutOfRangeException(parameterName, "Viper DPI must be between 100 and 30000 and divisible by 50.");
        }
    }

    internal static bool IsValidDpi(int value) => value >= MinDpi && value <= MaxDpi && value % DpiStep == 0;

    internal static readonly PackJson Model = TrustedHidData.Load("razer-viper-184").Object(
        "minDpi", "maxDpi", "dpiStep", "idleSeconds", "profile", "buttons", "buttonCodes");
    private static readonly int MinDpi = Model["minDpi"].Integer(100, 30000);
    private static readonly int MaxDpi = Model["maxDpi"].Integer(MinDpi, 30000);
    private static readonly int DpiStep = Model["dpiStep"].Integer(1, MaxDpi);
    private static readonly PackJson Idle = Model["idleSeconds"].Object("min", "max", "readStep");
    private static readonly int MinIdle = Idle["min"].Integer(60, 900), MaxIdle = Idle["max"].Integer(MinIdle, 900),
        IdleReadStep = Idle["readStep"].Integer(1, MaxIdle);

    internal static class Mapping
    {
        internal static readonly byte ProfileId = (byte)Model["profile"].Integer(1, 255);
        internal static readonly IReadOnlyList<byte> ButtonIds = ReadIds(Model["buttons"], 8);
        internal static readonly IReadOnlyList<byte> MouseButtonCodes = ReadIds(Model["buttonCodes"], 7, ButtonIds);

        private static IReadOnlyList<byte> ReadIds(PackJson field, int count, IReadOnlyList<byte>? allowed = null)
        {
            var ids = field.Array(count, count).Select(value => (byte)value.Integer(1, 255)).ToArray();
            if (!ids.SequenceEqual(ids.Distinct().Order()) || allowed is not null && ids.Except(allowed).Any())
                throw field.Error("invalid button IDs");
            return Array.AsReadOnly(ids);
        }

        internal static void ValidateMetadata(byte maximumProfiles, byte profileCount, byte[] profileIds, byte[] buttonIds)
        {
            if (maximumProfiles != 1 || profileCount != 1 ||
                profileIds.Length != 1 || profileIds[0] != ProfileId ||
                !buttonIds.Order().SequenceEqual(ButtonIds))
            {
                throw new InvalidOperationException(
                    "Product 184 onboard metadata does not match the verified scope; mapping writes were rejected: " +
                    $"max={maximumProfiles},count={profileCount}," +
                    $"profiles={Convert.ToHexString(profileIds)},buttons={Convert.ToHexString(buttonIds)}.");
            }
        }
    }

    private static void ValidateResponse(
        ReadOnlySpan<byte> response,
        ReadOnlySpan<byte> request,
        byte minimumArguments)
    {
        if (!RazerFeatureReport.IsSuccessfulResponse(request, response, minimumArguments))
        {
            throw new InvalidOperationException("Viper Product 184 returned an invalid or out-of-order feature report.");
        }
    }
}
