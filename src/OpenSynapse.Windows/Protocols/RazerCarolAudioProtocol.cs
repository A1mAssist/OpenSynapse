using System.Buffers.Binary;
using OpenSynapse.Core.DevicePacks;

namespace OpenSynapse.Windows.Protocols;

public readonly record struct RazerCarolPowerState(bool Enabled, ushort Seconds, byte Status);

/// <summary>0570/05A2 rzDevice25Carol overrides and inherited power commands.</summary>
public static class RazerCarolAudioProtocol
{
    private static readonly PackJson Layout = RazerProtocol25FeatureProtocol.Carol.Object("presets", "bandScale",
        "scalar", "autoSleep", "secondsBE", "charging", "batteryId", "chargingStates");
    private static readonly HashSet<byte> Presets = Layout["presets"].Array(1, 32).Select(x => x.Byte()).ToHashSet();
    private static readonly double BandScale = Layout["bandScale"].Integer(1, 100);
    private static readonly HidFieldLayout Scalar = new(Layout["scalar"], 1), AutoSleep = new(Layout["autoSleep"], 1, 1, 1),
        Seconds = new(Layout["secondsBE"], 2), Charging = new(Layout["charging"], 1, 1);
    private static readonly byte BatteryId = Layout["batteryId"].Byte();
    private static readonly HashSet<byte> ChargingStates = Layout["chargingStates"].Array(1, 32).Select(x => x.Byte()).ToHashSet();

    public static bool IsSupported(ushort productId) => RazerProtocol25FeatureProtocol.CarolPower(productId) is not null;
    public static bool HasBattery(ushort productId) => RazerProtocol25FeatureProtocol.CarolPower(productId) == "battery";
    internal static bool HasExternalPower(ushort productId) => RazerProtocol25FeatureProtocol.CarolPower(productId) == "external";
    public static bool IsPreset(byte preset) => Presets.Contains(preset);

    // Carol's JS uses Math.round(level * 10), including ties toward positive infinity.
    public static byte EncodeBand(double decibels)
    {
        if (!double.IsFinite(decibels) || decibels < sbyte.MinValue / BandScale || decibels > sbyte.MaxValue / BandScale)
            throw new ArgumentOutOfRangeException(nameof(decibels));
        return unchecked((byte)(sbyte)Math.Floor(decibels * BandScale + 0.5));
    }

    public static double DecodeBand(byte value) => unchecked((sbyte)value) / BandScale;

    public static byte[] GetLink(byte transaction) => Create(transaction, "carol-link");
    public static byte[] GetExternalPower(byte transaction) => Create(transaction, "carol-external-power");
    public static byte[] GetAutoSleep(byte transaction) => Create(transaction, "carol-auto-sleep", AutoSleep.Payload(BatteryId));
    public static byte[] SetAutoSleep(byte transaction, bool enabled) =>
        Create(transaction, "carol-set-auto-sleep", AutoSleep.Payload(BatteryId, enabled ? (byte)1 : (byte)0));
    public static byte[] GetSleepSeconds(byte transaction) => Create(transaction, "carol-sleep-seconds");
    public static byte[] SetSleepSeconds(byte transaction, ushort seconds)
    {
        var payload = new byte[Seconds.Length];
        BinaryPrimitives.WriteUInt16BigEndian(payload.AsSpan(Seconds[0]), seconds);
        return Create(transaction, "carol-set-sleep-seconds", payload);
    }
    public static byte[] KeepAwake(byte transaction) => Create(transaction, "carol-keep-awake");

    public static byte ReadLink(ReadOnlySpan<byte> response) => Data(response, Scalar.Length)[Scalar[0]];
    public static byte ReadExternalPower(ReadOnlySpan<byte> response) => Data(response, Scalar.Length)[Scalar[0]];

    public static (bool Enabled, byte Status) ReadAutoSleep(ReadOnlySpan<byte> response)
    {
        var data = Data(response, AutoSleep.Length);
        if (data[AutoSleep[0]] != BatteryId || data[AutoSleep[1]] > 1)
            throw new InvalidDataException("Invalid Carol auto-sleep state.");
        return (data[AutoSleep[1]] == 1, data[AutoSleep[2]]);
    }

    public static ushort ReadSleepSeconds(ReadOnlySpan<byte> response) =>
        BinaryPrimitives.ReadUInt16BigEndian(Data(response, Seconds.Length)[Seconds[0]..]);

    public static bool ReadCharging(ReadOnlySpan<byte> response)
    {
        var data = Data(response, Charging.Length);
        if (data[Charging[0]] != BatteryId) throw new InvalidDataException("Carol returned another battery ID.");
        return ChargingStates.Contains(data[Charging[1]]);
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
