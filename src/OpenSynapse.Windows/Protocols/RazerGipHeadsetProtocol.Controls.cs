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
    // Only controls exposed for this product in devicefactory.js and its device pages.
    public static IReadOnlyList<RazerGipControl> Controls(ushort productId, Version? firmware = null)
    {
        var dialect = ResolveDialect(productId);
        var result = new List<RazerGipControl>();
        void Add(RazerGipSetting setting, ushort read, ushort write, byte[] request,
            int offset, int size, int maximum, string group, double divisor = 1) =>
            result.Add(new(setting, read, write, request, offset, size, maximum, group, divisor));

        if (dialect == RazerGipHeadsetDialect.Simone)
        {
            Add(RazerGipSetting.MicBoost, 0x088C, 0x080C, [0, 0], 1, 1, 1, "Microphone");
            Add(RazerGipSetting.MicNoiseReduction, 0x088D, 0x080D, [0, 0], 1, 1, 1, "Microphone");
            Add(RazerGipSetting.MicNormalizationEnabled, 0x088E, 0x080E, [0, 0, 0], 1, 1, 1, "Microphone");
            Add(RazerGipSetting.MicNormalizationLevel, 0x088E, 0x080E, [0, 0, 0], 2, 1, 100, "Microphone");
        }
        if (productId == 0x0A25)
        {
            Add(RazerGipSetting.DimLightingSeconds, 0x078B, 0x070B, [1, 0, 0, 33, 0], 1, 2, 3600, "Lighting", 60);
            Add(RazerGipSetting.OffLightingSeconds, 0x078A, 0x070A, [0, 0], 0, 2, 3600, "Lighting", 60);
        }
        if (productId is 0x0A30 or 0x0A41 or 0x0A4D or 0x0A50)
            Add(RazerGipSetting.SidetoneLevel, 0x1900, 0x9900, [], 0, 1, 255, "Microphone", 2.55);
        if (dialect is RazerGipHeadsetDialect.SimoneX or RazerGipHeadsetDialect.OdessaT1R or RazerGipHeadsetDialect.ValkyrieT1T2)
            Add(RazerGipSetting.AutoShutdownMinutes, 0x2C00, 0xAC00, [], 0, 1, 60, "Power");
        if (dialect is RazerGipHeadsetDialect.ValkyrieT3 or RazerGipHeadsetDialect.Protocol40)
        {
            Add(RazerGipSetting.SleepSeconds, 0x0783, 0x0703,
                dialect == RazerGipHeadsetDialect.ValkyrieT3 ? [0, 0] : [], 0, 2, 3600, "Power", 60);
            Add(RazerGipSetting.AutoSleepEnabled, 0x0788, 0x0708,
                dialect == RazerGipHeadsetDialect.ValkyrieT3 ? [1, 0] : [1], 1, 1, 1, "Power");
        }
        if (dialect == RazerGipHeadsetDialect.ValkyrieT3)
        {
            Add(RazerGipSetting.SidetoneLevel, 0x1883, 0x1803, [1, 3, 0], 2, 1, 255, "Microphone", 2.55);
            Add(RazerGipSetting.MicNoiseReduction, 0x188F, 0x180F, [0, 0], 1, 1, 1, "Microphone");
            if (firmware is null || firmware >= new Version(1, 5, 0))
                Add(RazerGipSetting.MicMutePrompt, 0x1890, 0x1810, [1, 0, 0], 2, 1, 1, "Other");
        }
        if (dialect == RazerGipHeadsetDialect.ValkyrieT1T2)
        {
            Add(RazerGipSetting.LowLatency, 0x5F00, 0xDF00, [], 0, 1, 1, "Audio");
            Add(RazerGipSetting.IncomingCallAction, 0x5D00, 0xDD00, [], 0, 1, 2, "Audio");
            Add(RazerGipSetting.DongleIndicator, 0x6600, 0xE600, [], 0, 1, 1, "Other");
            Add(RazerGipSetting.MicMutePrompt, 0x6500, 0xE500, [], 1, 1, 1, "Other");
        }
        if (dialect == RazerGipHeadsetDialect.Protocol40)
        {
            Add(RazerGipSetting.MicrophoneMuted, 0x1884, 0x1804, [1, 2], 2, 1, 1, "Microphone");
            Add(RazerGipSetting.AutoPause, 0x189E, 0x181E, [1], 1, 1, 1, "Audio");
            Add(RazerGipSetting.GestureControl, 0x18A2, 0x1822, [1], 1, 1, 1, "Other");
            Add(RazerGipSetting.MicMutePrompt, 0x1890, 0x1810, [1, 0xFF], 2, 1, 1, "Other");
            if (firmware is null || firmware >= new Version(1, 3, 2))
                Add(RazerGipSetting.TapSpeed, 0x18A7, 0x1827, [1, 1], 2, 2, 120, "Other", 30);
        }
        return result;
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
