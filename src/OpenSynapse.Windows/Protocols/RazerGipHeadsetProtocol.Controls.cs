using OpenSynapse.Core.DevicePacks;

namespace OpenSynapse.Windows.Protocols;

public enum RazerGipSetting
{
    MicBoost, MicNoiseReduction, MicNormalizationEnabled, MicNormalizationLevel,
    SidetoneLevel, AutoShutdownMinutes, AutoSleepEnabled, SleepSeconds,
    DimLightingSeconds, OffLightingSeconds, LowLatency, IncomingCallAction,
    DongleIndicator, MicMutePrompt, AutoPause, GestureControl, TapSpeed,
    MicrophoneVolume, MicrophoneMuted,
}

public sealed record RazerGipControl(
    RazerGipSetting Setting, ushort ReadCommand, ushort WriteCommand,
    byte[] ReadPayload, int ValueOffset, int ValueSize, int Maximum,
    string Group, double DisplayDivisor = 1)
{
    public bool IsToggle => Maximum == 1;
}

public static partial class RazerGipHeadsetProtocol
{
    private sealed record ControlDefinition(RazerGipControl Control, HashSet<ushort>? Products,
        RazerGipHeadsetDialect[]? Dialects, Version? MinimumFirmware);

    private static class ControlCatalog
    {
        internal static readonly ControlDefinition[] Items = Definition["controls"].Array(1, 256).Select(json =>
        {
            json.Object("setting", "read", "write", "request", "offset", "size", "maximum", "group", "products", "dialects", "firmware", "divisor");
            var size = json["size"].Integer(1, 2);
            var divisor = json.Has("divisor") ? Number(json["divisor"]) : 1;
            if (divisor <= 0) throw json.Error("positive display divisor required");
            var setting = Enum.GetValues<RazerGipSetting>().Single(value => value.ToString() == json["setting"].Text());
            var control = new RazerGipControl(setting, json["read"].HexId(), json["write"].HexId(), Bytes(json["request"], FrameLength),
                json["offset"].Integer(0, FrameLength - size), size, json["maximum"].Integer(1, size == 2 ? ushort.MaxValue : byte.MaxValue),
                json["group"].Text(), divisor);
            return new ControlDefinition(control, json.Has("products") ? ProductSet(json["products"]) : null,
                json.Has("dialects") ? json["dialects"].Array(1, 6).Select(x => CommandTable[x.Text()].Dialect).ToArray() : null,
                json.Has("firmware") ? Version.Parse(json["firmware"].Text()) : null);
        }).ToArray();
    }

    public static IReadOnlyList<RazerGipControl> Controls(ushort productId, Version? firmware = null)
    {
        var dialect = ResolveDialect(productId);
        return ControlCatalog.Items.Where(item => (item.Products is null || item.Products.Contains(productId)) &&
                (item.Dialects is null || item.Dialects.Contains(dialect)) &&
                (firmware is null || item.MinimumFirmware is null || firmware >= item.MinimumFirmware))
            .Select(item => item.Control with { ReadPayload = item.Control.ReadPayload.ToArray() }).ToArray();
    }

    public static int ReadControl(RazerGipControl control, ReadOnlySpan<byte> payload)
    {
        if (payload.Length < control.ValueOffset + control.ValueSize)
            throw new InvalidDataException($"GIP {control.Setting} reply is incomplete.");
        return control.ValueSize == 2
            ? payload[control.ValueOffset] * 256 + payload[control.ValueOffset + 1]
            : payload[control.ValueOffset];
    }

    public static byte[] WriteControl(RazerGipControl control, int value, ReadOnlySpan<byte> previous)
    {
        if (value < 0 || value > control.Maximum) throw new ArgumentOutOfRangeException(nameof(value));
        _ = ReadControl(control, previous);
        var result = previous[..Math.Max(control.ReadPayload.Length, control.ValueOffset + control.ValueSize)].ToArray();
        result[control.ValueOffset] = (byte)(control.ValueSize == 2 ? value >> 8 : value);
        if (control.ValueSize == 2) result[control.ValueOffset + 1] = (byte)value;
        return result;
    }
}
