namespace OpenSynapse.Windows.Protocols;

public readonly record struct RazerCarolPowerState(bool Enabled, ushort Seconds, byte Status);

/// <summary>0570/05A2 rzDevice25Carol overrides and inherited power commands.</summary>
public static class RazerCarolAudioProtocol
{
    public static bool IsSupported(ushort productId) => productId is 0x0570 or 0x05A2;
    public static bool HasBattery(ushort productId) => productId == 0x0570;
    public static bool IsPreset(byte preset) => preset is 1 or 2 or 3 or 16;

    // Carol's JS uses Math.round(level * 10), including ties toward positive infinity.
    public static byte EncodeBand(double decibels)
    {
        if (!double.IsFinite(decibels) || decibels is < -12.8 or > 12.7)
            throw new ArgumentOutOfRangeException(nameof(decibels));
        return unchecked((byte)(sbyte)Math.Floor(decibels * 10 + 0.5));
    }

    public static double DecodeBand(byte value) => unchecked((sbyte)value) / 10d;

    public static byte[] GetLink(byte transaction) => Create(transaction, "carol-link");
    public static byte[] GetExternalPower(byte transaction) => Create(transaction, "carol-external-power");
    public static byte[] GetAutoSleep(byte transaction) => Create(transaction, "carol-auto-sleep");
    public static byte[] SetAutoSleep(byte transaction, bool enabled) =>
        Create(transaction, "carol-set-auto-sleep", 0, enabled ? (byte)1 : (byte)0, 0);
    public static byte[] GetSleepSeconds(byte transaction) => Create(transaction, "carol-sleep-seconds");
    public static byte[] SetSleepSeconds(byte transaction, ushort seconds) =>
        Create(transaction, "carol-set-sleep-seconds", (byte)(seconds >> 8), (byte)seconds);
    public static byte[] KeepAwake(byte transaction) => Create(transaction, "carol-keep-awake");

    public static byte ReadLink(ReadOnlySpan<byte> response) => Data(response, 1)[0];
    public static byte ReadExternalPower(ReadOnlySpan<byte> response) => Data(response, 1)[0];

    public static (bool Enabled, byte Status) ReadAutoSleep(ReadOnlySpan<byte> response)
    {
        var data = Data(response, 3);
        if (data[0] != 0 || data[1] > 1) throw new InvalidDataException("Invalid Carol auto-sleep state.");
        return (data[1] == 1, data[2]);
    }

    public static ushort ReadSleepSeconds(ReadOnlySpan<byte> response)
    {
        var data = Data(response, 2);
        return (ushort)(data[0] * 256 + data[1]);
    }

    public static bool ReadCharging(ReadOnlySpan<byte> response)
    {
        var data = Data(response, 2);
        if (data[0] != 0) throw new InvalidDataException("Carol returned another battery ID.");
        return data[1] is 1 or 4 or 5;
    }

    internal static void ValidateResponse(byte[] request, byte[] response)
    {
        if (!RazerProtocol25FeatureProtocol.Matches(request, response) ||
            RazerProtocol25FeatureProtocol.Disposition(response) != FeatureReplyDisposition.Success)
            throw new InvalidDataException("Carol returned an unrelated or unsuccessful response.");
        // EQ and battery/power selectors are profile/battery 0 in the actual middleware calls.
        if (!RazerProtocol25FeatureProtocol.MatchesCarolSelector(request, response))
            throw new InvalidDataException("Carol returned another profile or battery ID.");
    }

    private static ReadOnlySpan<byte> Data(ReadOnlySpan<byte> response, byte size)
    {
        if (!RazerProtocol25FeatureProtocol.IsStandardReport(response) ||
            RazerProtocol25FeatureProtocol.Disposition(response) != FeatureReplyDisposition.Success ||
            !RazerProtocol25FeatureProtocol.TryReadPayload(response, out var payload) || payload.Length != size)
            throw new InvalidDataException("Incomplete Carol response.");
        return payload;
    }

    private static byte[] Create(byte transaction, string command, params byte[] data) =>
        RazerProtocol25FeatureProtocol.CreateCommand(transaction, command, data);
}
