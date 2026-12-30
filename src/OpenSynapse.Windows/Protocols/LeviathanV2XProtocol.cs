using OpenSynapse.Core.DevicePacks;
using OpenSynapse.Windows.Devices;
using Headset = OpenSynapse.Windows.Protocols.RazerHeadsetAudioProtocol;
using Fields = OpenSynapse.Windows.Protocols.RazerHeadsetAudioWire;
using Io = OpenSynapse.Windows.Protocols.RazerHeadsetAudioWire.Io;
using Chroma = OpenSynapse.Windows.Protocols.RazerChromaWire;

namespace OpenSynapse.Windows.Protocols;

public enum LeviathanV2XEqPreset : byte
{
    Default = 0x00,
    Game = 0x01,
    Music = 0x02,
    Movie = 0x03,
    Treble = 0x04,
    Custom = 0x10,
}

public enum LeviathanV2XInputSource : byte
{
    None = 0x00,
    Optical = 0x01,
    Aux = 0x02,
    Bluetooth = 0x03,
    Usb = 0x04,
}

public readonly record struct LeviathanV2XAudioIoStatus(
    bool Headphone,
    bool Usb,
    bool AuxIn,
    bool Optical,
    bool Bluetooth);

/// <summary>
/// Razer Leviathan V2 X / NoaT3 protocol 25. The command channel is report id 7 with a
/// 91-byte feature report; bytes 1..90 carry the same v25 envelope used by other Razer
/// feature-report devices.
/// </summary>
public static class LeviathanV2XProtocol
{
    public const ushort ProductId = 0x054A;
    private static readonly PackJson Wire = TrustedHidData.Load("razer-leviathan").Object(
        "reportId", "transactionPlaceholder", "lightingRegion", "wave", "edition", "effectId");
    private static readonly PackJson Wave = Wire["wave"].Object("forward", "reverse");
    private static readonly byte Forward = Wave["forward"].Byte(), Reverse = Wave["reverse"].Byte();
    private static readonly int EffectId = Wire["effectId"].Integer(Chroma.Address.Size, Chroma.GetLegacyEffect.Size - 1);
    private static readonly HidFeatureCommand Firmware = RazerHidStandardProtocol.Command("firmware"),
        Edition = RazerHidStandardProtocol.Command("edition");
    private static readonly PackJson Identity = Wire["edition"].Object("keyboardLayout", "firmwareId");
    private static readonly int KeyboardLayout = Identity["keyboardLayout"].Integer(0, Edition.Size - 1),
        FirmwareId = Identity["firmwareId"].Integer(0, Edition.Size - 1);
    public static byte ReportId { get; } = Wire["reportId"].Byte();
    public const int EqBandCount = Headset.TenBandCount;
    public const byte EqLevelMax = 10;
    public const int EqDecibelRange = 10;
    public static byte LightingRegionId { get; } = Wire["lightingRegion"].Byte();

    // NoaT3 reads state from profile 0 and writes presets to profile 0, but the
    // middleware writes live bass and custom-EQ levels to profile 1. Lighting and
    // brightness remain on profile 0.
    public const byte ReadProfile = 0x00;
    public const byte PresetWriteProfile = 0x00;
    public const byte AudioWriteProfile = 0x01;
    public const byte LightingProfile = 0x00;

    // The transport assigns the per-device 0..31 transaction sequence for 054A.
    private static readonly byte TransportTransactionId = Wire["transactionPlaceholder"].Byte();

    public static readonly IReadOnlyList<int> EqBandFrequencies = Headset.TenBandFrequencies;

    static LeviathanV2XProtocol()
    {
        if (Fields.Edition >= Edition.Size || KeyboardLayout == FirmwareId ||
            Fields.Edition == KeyboardLayout || Fields.Edition == FirmwareId)
            throw Identity.Error("invalid-edition-layout");
    }

    public static IReadOnlyList<int>? GetPresetEqDecibels(LeviathanV2XEqPreset preset) => preset switch
    {
        LeviathanV2XEqPreset.Default => [0, 0, 0, 0, 0, 0, 0, 0, 0, 0],
        LeviathanV2XEqPreset.Game => [-2, -2, 0, 0, 0, 0, 2, 2, 2, 0],
        LeviathanV2XEqPreset.Music => [2, 4, 2, -2, 0, 2, 2, 4, 4, 4],
        LeviathanV2XEqPreset.Movie => [2, 4, 2, 0, -2, -2, 0, 2, 4, 4],
        _ => null,
    };

    public static byte EqDecibelsToLevel(int decibels)
    {
        if (decibels is < -EqDecibelRange or > EqDecibelRange)
        {
            throw new ArgumentOutOfRangeException(nameof(decibels));
        }

        return (byte)((decibels + EqDecibelRange) / 2);
    }

    public static int EqLevelToDecibels(byte level) =>
        Math.Clamp(((int)level * 2) - EqDecibelRange, -EqDecibelRange, EqDecibelRange);

    public static byte[] CreateGetEqPreset(byte profileId = ReadProfile) =>
        Headset.GetEqPreset(TransportTransactionId, profileId);

    public static byte[] CreateSetEqPreset(
        LeviathanV2XEqPreset preset,
        byte profileId = PresetWriteProfile)
    {
        if (!Enum.IsDefined(preset))
        {
            throw new ArgumentOutOfRangeException(nameof(preset));
        }

        return Headset.SetEqPreset(TransportTransactionId, (byte)preset, profileId);
    }

    public static byte[] CreateGetEqBands(byte profileId = ReadProfile) =>
        Headset.GetEqBands(TransportTransactionId, tenBand: true, profileId);

    public static byte[] CreateSetEqBands(
        ReadOnlySpan<byte> bands,
        byte profileId = AudioWriteProfile)
    {
        if (bands.Length != EqBandCount)
        {
            throw new ArgumentException($"Equalizer data must contain {EqBandCount} bands.", nameof(bands));
        }
        if (bands.ContainsAnyExceptInRange((byte)0, EqLevelMax))
        {
            throw new ArgumentOutOfRangeException(
                nameof(bands), $"Equalizer levels must be between 0 and {EqLevelMax}.");
        }

        return Headset.SetEqBands(TransportTransactionId, bands, profileId);
    }

    public static byte[] CreateGetBass(byte profileId = ReadProfile) =>
        Headset.GetBass(TransportTransactionId, profileId);

    public static byte[] CreateSetBass(byte level, byte profileId = AudioWriteProfile)
    {
        if (level is < 1 or > 7)
        {
            throw new ArgumentOutOfRangeException(nameof(level), "Bass level must be between 1 and 7.");
        }

        return Headset.SetBass(TransportTransactionId, level, profileId);
    }

    public static byte[] CreateGetInputSource(byte profileId = ReadProfile) =>
        Headset.GetAudioSource(TransportTransactionId, profileId);

    public static byte[] CreateGetAudioIoStatus() =>
        Headset.GetAudioIoStatus(TransportTransactionId);

    // NoaT3 uses the two-byte common sleep command, not Carol's three-byte variant.
    public static byte[] CreateGetAutoSleep() => CreateAutoSleep("get_auto_sleep", false);

    public static byte[] CreateSetAutoSleep(bool enabled) => CreateAutoSleep("set_auto_sleep", enabled);

    private static byte[] CreateAutoSleep(string name, bool enabled)
    {
        var command = RazerHidMouseProtocol.Misc[name];
        var payload = new byte[command.Size];
        payload[Fields.Profile] = ReadProfile;
        payload[Fields.Value] = enabled ? (byte)1 : (byte)0;
        return RazerFeatureReport.CreateRequest(TransportTransactionId, command, payload);
    }

    public static byte[] CreateGetRegionIds() => Chroma.Regions.Create(TransportTransactionId);

    public static byte[] CreateGetEffect(byte profileId, byte regionId) =>
        RazerFeatureReport.CreateRequest(TransportTransactionId, Chroma.GetLegacyEffect, Chroma.Address.Encode(profileId, regionId));

    public static byte[] CreateSetEffect(
        byte profileId,
        byte regionId,
        byte effectId,
        byte flags,
        byte rate,
        ReadOnlySpan<byte> colors)
    {
        if (colors.Length % 3 != 0)
        {
            throw new ArgumentException("Chroma effect colors must be RGB triples.", nameof(colors));
        }

        return RazerMatrixWire.Extended.Encode("regional-effect", new(Storage: profileId, Zone: regionId,
            Mode: flags, Speed: rate, Effect: effectId, Count: checked((byte)(colors.Length / 3))), colors)
            .Create(TransportTransactionId);
    }

    public static byte[] CreateSetCustomFrame(
        byte profileId,
        byte regionId,
        byte row,
        byte startColumn,
        ReadOnlySpan<byte> rgb)
    {
        if (rgb.Length < 3 || rgb.Length > Chroma.RowLimit * 3 || rgb.Length % 3 != 0)
        {
            throw new ArgumentException("A custom frame row must contain 1 to 25 RGB triples.", nameof(rgb));
        }
        if (startColumn + rgb.Length / 3 - 1 > byte.MaxValue)
        {
            throw new ArgumentOutOfRangeException(nameof(startColumn));
        }

        return RazerMatrixWire.ExtendedRow.Encode(true, row, startColumn, rgb, profileId, regionId)
            .Create(TransportTransactionId);
    }

    /// <summary>
    /// Quick-effect payload the 1354 middleware builds: effect id, flags (breathing color
    /// mode or wave direction), rate and one RGB triple per color. The soundbar reports
    /// every writable effect the same way, so one entry point covers the whole list.
    /// </summary>
    public static byte[] CreateEffect(
        byte regionId,
        RazerHidLightingEffect effect,
        byte direction,
        RazerHidColor primary,
        RazerHidColor secondary)
    {
        if (effect is not (RazerHidLightingEffect.Off or RazerHidLightingEffect.Static or
            RazerHidLightingEffect.BreathingDual or RazerHidLightingEffect.Spectrum or
            RazerHidLightingEffect.Wave or RazerHidLightingEffect.Custom))
            throw new NotSupportedException($"The Leviathan V2 X does not expose the {effect} lighting effect.");

        var fields = new RazerMatrixWire.Fields(Storage: LightingProfile, Zone: regionId,
            Direction: direction == 1 ? Forward : Reverse,
            Primary: new(primary.Red, primary.Green, primary.Blue),
            Secondary: new(secondary.Red, secondary.Green, secondary.Blue));
        return (effect == RazerHidLightingEffect.Custom
            ? RazerMatrixWire.Extended.Encode("custom-regional", fields)
            : RazerMatrixWire.Extended.Encode(effect, fields)).Create(TransportTransactionId);
    }

    public static byte[] CreateGetFirmware() => RazerFeatureReport.CreateRequest(TransportTransactionId, Firmware);

    public static byte[] CreateGetEditionInfo() => RazerFeatureReport.CreateRequest(TransportTransactionId, Edition);

    internal static byte[] CreateGetEditionInfo(RazerHidDeviceDefinition definition) =>
        RazerFeatureReport.CreateRequest(definition.GetRequiredTransaction("razer_standard_get_edition_info"), Edition);

    public static byte ReadEqPreset(ReadOnlySpan<byte> response, out byte profileId)
    {
        var value = ReadValue(response, out profileId);
        if (!Enum.IsDefined((LeviathanV2XEqPreset)value))
            throw new InvalidDataException($"Unknown Leviathan EQ preset 0x{value:X2}.");
        return value;
    }

    public static byte[] ReadEqBands(ReadOnlySpan<byte> response, out byte profileId)
    {
        var arguments = Arguments(response, Fields.First + EqBandCount);
        profileId = arguments[Fields.ArrayProfile];
        return arguments.Slice(Fields.First, EqBandCount).ToArray();
    }

    public static byte ReadBass(ReadOnlySpan<byte> response, out byte profileId) => ReadValue(response, out profileId);

    public static bool ReadAutoSleepEnabled(ReadOnlySpan<byte> response)
    {
        var value = ReadValue(response, out _);
        if (value > 1) throw new InvalidDataException($"Invalid Leviathan auto-sleep value 0x{value:X2}.");
        return value == 1;
    }

    public static LeviathanV2XInputSource ReadInputSource(ReadOnlySpan<byte> response, out byte profileId)
    {
        var value = ReadValue(response, out profileId);
        if (!Enum.IsDefined((LeviathanV2XInputSource)value))
            throw new InvalidDataException($"Unknown Leviathan input source 0x{value:X2}.");
        return (LeviathanV2XInputSource)value;
    }

    private static byte ReadValue(ReadOnlySpan<byte> response, out byte profileId)
    {
        var arguments = Arguments(response, Fields.Value + 1);
        profileId = arguments[Fields.Profile];
        return arguments[Fields.Value];
    }

    public static LeviathanV2XAudioIoStatus ReadAudioIoStatus(ReadOnlySpan<byte> response)
    {
        var arguments = Arguments(response, Io.Compact);
        var full = arguments.Length >= Io.Full;
        return new(arguments[Io.Headphone] != 0, arguments[Io.Usb] != 0, arguments[Io.Aux] != 0,
            full && arguments[Io.Spdif] != 0, full && arguments[Io.Bluetooth] != 0);
    }

    public static Version ReadFirmware(ReadOnlySpan<byte> response)
    {
        var arguments = Arguments(response, Math.Max(Fields.Major, Fields.Minor) + 1);
        return new Version(arguments[Fields.Major], arguments[Fields.Minor]);
    }

    public static (byte KeyboardLayout, byte Edition, byte FirmwareId) ReadEditionInfo(ReadOnlySpan<byte> response)
    {
        var arguments = Arguments(response, Edition.Size);
        return (arguments[KeyboardLayout], arguments[Fields.Edition], arguments[FirmwareId]);
    }

    public static string GetEditionDisplayName(byte edition) => edition switch
    {
        128 => "Razer | Pokémon Pikachu Edition Soundbar",
        129 => "Razer Leviathan V2 X Pokémon AP Edition",
        131 => "Razer | Kuromi Limited Edition Soundbar",
        132 => "Razer Leviathan V2 X Kuromi Edition",
        _ => "Razer Leviathan V2 X",
    };

    public static byte ReadFirstRegion(ReadOnlySpan<byte> response) =>
        Arguments(response, Chroma.RegionId + 1)[Chroma.RegionId];

    public static byte ReadEffect(ReadOnlySpan<byte> response, out byte profileId, out byte regionId)
    {
        var arguments = Arguments(response, EffectId + 1);
        profileId = arguments[Chroma.Address[0]];
        regionId = arguments[Chroma.Address[1]];
        return arguments[EffectId];
    }

    // 054A transport checks the command and transaction. Firmware variants disagree on reply checksum.
    private static ReadOnlySpan<byte> Arguments(ReadOnlySpan<byte> response, int minimumLength)
    {
        if (response.Length != RazerFeatureReport.Length || !RazerFeatureReport.IsAcceptedStatus(response[1]))
            throw new InvalidDataException("Leviathan response is invalid or unsuccessful.");
        return Chroma.Arguments(response, minimumLength);
    }
}
