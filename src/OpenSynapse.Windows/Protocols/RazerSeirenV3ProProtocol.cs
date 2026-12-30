using OpenSynapse.Core.DevicePacks;

namespace OpenSynapse.Windows.Protocols;

public enum RazerSeirenParametricEqPreset : byte
{
    Podcast = 6,
    Arena = 7,
    FpsCallout = 8,
    Studio = 9,
    Instrument = 10,
    Custom = 16,
}

public sealed record RazerSeirenParametricEqPresetDefinition(
    RazerSeirenParametricEqPreset Preset,
    string Name,
    byte ProfileId,
    IReadOnlyList<RazerParametricEqBand> Bands,
    bool HighPassEnabled,
    byte HighPassValue);

/// <summary>
/// Seiren V3 Pro (058E) parameter-EQ model. Only this PID has the MarieT1 parameter
/// EQ commands; the existing Feature91 single-band model remains separate.
/// Filter type names are not present in the bundle, so only the evidenced raw values
/// 3, 4 and 5 are accepted and displayed numerically.
/// </summary>
public static class RazerSeirenV3ProProtocol
{
    public const ushort ProductId = 0x058E;
    public const byte PresetProfile = 1;
    public const byte CustomProfile = 6;
    public const byte BandCount = 8;
    public const byte StatusCount = 10;
    public const ushort MinimumFrequency = 20;
    public const ushort MaximumFrequency = 20_000;
    public const sbyte MinimumGainTenths = -120;
    public const sbyte MaximumGainTenths = 120;
    public const byte MinimumQTenths = 1;
    public const byte MaximumQTenths = 255;
    public static readonly byte[] FilterTypes = [3, 4, 5];

    private static readonly Dictionary<byte, (byte Profile, RazerSeirenParametricEqPresetDefinition? Definition)> Presets = LoadPresets();

    public static bool IsPreset(byte presetId) => Presets.ContainsKey(presetId);

    public static bool IsParametricPreset(byte presetId) => IsPreset(presetId);

    public static RazerSeirenParametricEqPreset PresetFor(byte presetId) =>
        IsPreset(presetId)
            ? (RazerSeirenParametricEqPreset)presetId
            : throw new ArgumentOutOfRangeException(
                nameof(presetId),
                $"0x{presetId:X2} is not a Seiren V3 Pro parametric EQ preset.");

    public static byte ProfileIdFor(RazerSeirenParametricEqPreset preset) =>
        Presets.TryGetValue((byte)preset, out var item) ? item.Profile : throw new ArgumentOutOfRangeException(nameof(preset));

    public static byte ProfileIdForPresetId(byte presetId) =>
        IsPreset(presetId)
            ? ProfileIdFor((RazerSeirenParametricEqPreset)presetId)
            : CustomProfile;

    public static bool TryGetDefinition(
        RazerSeirenParametricEqPreset preset,
        out RazerSeirenParametricEqPresetDefinition definition)
    {
        if (Presets.TryGetValue((byte)preset, out var item) && item.Definition is { } found)
        {
            definition = found;
            return true;
        }

        definition = null!;
        return false;
    }

    public static IReadOnlyList<RazerParametricEqBand> ForProfile(
        IReadOnlyList<RazerParametricEqBand> bands,
        byte profile)
    {
        if (bands.Count != BandCount)
        {
            throw new ArgumentException("Seiren parametric EQ requires eight bands.", nameof(bands));
        }

        return bands.Select((band, index) => new RazerParametricEqBand(
            profile,
            0,
            (byte)index,
            band.BandStatus,
            band.Frequency,
            band.GainTenths,
            band.QFactorTenths,
            band.FilterType)).ToArray();
    }

    public static RazerParametricEqBand CreateBand(
        byte profile,
        byte index,
        bool enabled,
        double frequency,
        double gainDb,
        double qFactor,
        byte filterType)
    {
        if (!double.IsFinite(frequency) ||
            Math.Abs(frequency - Math.Round(frequency)) > 1e-6 ||
            frequency is < MinimumFrequency or > MaximumFrequency)
        {
            throw new ArgumentOutOfRangeException(
                nameof(frequency),
                $"Frequency must be a whole number between {MinimumFrequency} and {MaximumFrequency} Hz.");
        }

        if (!double.IsFinite(gainDb))
        {
            throw new ArgumentOutOfRangeException(nameof(gainDb), "Gain must be finite.");
        }

        var tenths = gainDb * 10;
        if (Math.Abs(tenths - Math.Round(tenths)) > 1e-4)
        {
            throw new ArgumentOutOfRangeException(
                nameof(gainDb), "Gain must be a multiple of 0.1 dB.");
        }

        var gainTenths = (int)Math.Round(tenths);
        if (gainTenths is < MinimumGainTenths or > MaximumGainTenths)
        {
            throw new ArgumentOutOfRangeException(
                nameof(gainDb), "Gain must be between -12.0 and 12.0 dB.");
        }

        if (!double.IsFinite(qFactor))
        {
            throw new ArgumentOutOfRangeException(nameof(qFactor), "Q factor must be finite.");
        }

        var qTenths = qFactor * 10;
        if (Math.Abs(qTenths - Math.Round(qTenths)) > 1e-4)
        {
            throw new ArgumentOutOfRangeException(
                nameof(qFactor), "Q factor must be a multiple of 0.1.");
        }

        var qValue = (int)Math.Round(qTenths);
        if (qValue is < MinimumQTenths or > MaximumQTenths)
        {
            throw new ArgumentOutOfRangeException(
                nameof(qFactor), "Q factor must be between 0.1 and 25.5.");
        }

        var band = new RazerParametricEqBand(
            profile,
            0,
            index,
            enabled ? (byte)1 : (byte)0,
            (ushort)Math.Round(frequency),
            (sbyte)gainTenths,
            (byte)qValue,
            filterType);
        ValidateBand(band);
        return band;
    }

    public static void ValidateBands(IReadOnlyList<RazerParametricEqBand> bands)
    {
        if (bands.Count != BandCount)
        {
            throw new ArgumentException("Seiren parametric EQ requires eight bands.", nameof(bands));
        }

        var seen = new HashSet<byte>();
        foreach (var band in bands)
        {
            ValidateBand(band);
            if (!seen.Add(band.Index))
            {
                throw new ArgumentException($"Duplicate parametric EQ band {band.Index}.", nameof(bands));
            }
        }

        if (seen.Count != BandCount)
        {
            throw new ArgumentException("Seiren parametric EQ bands must cover 0..7.", nameof(bands));
        }
    }

    public static void ValidateBand(RazerParametricEqBand band)
    {
        if (band.Profile is < 1 or > CustomProfile)
        {
            throw new ArgumentOutOfRangeException(
                nameof(band), $"Parametric EQ profile must be 1..{CustomProfile}.");
        }

        if (band.Direction != 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(band), "Seiren parametric EQ only accepts direction 0.");
        }

        if (band.Index >= BandCount)
        {
            throw new ArgumentOutOfRangeException(
                nameof(band), $"Parametric EQ band index must be 0..{BandCount - 1}.");
        }

        if (band.BandStatus is not (0 or 1))
        {
            throw new ArgumentOutOfRangeException(
                nameof(band), "Parametric EQ band status must be 0 or 1.");
        }

        if (band.Frequency is < MinimumFrequency or > MaximumFrequency)
        {
            throw new ArgumentOutOfRangeException(
                nameof(band),
                $"Frequency must be between {MinimumFrequency} and {MaximumFrequency} Hz.");
        }

        if (band.GainTenths is < MinimumGainTenths or > MaximumGainTenths)
        {
            throw new ArgumentOutOfRangeException(
                nameof(band), "Gain must be between -12.0 and 12.0 dB.");
        }

        if (band.QFactorTenths is < MinimumQTenths or > MaximumQTenths)
        {
            throw new ArgumentOutOfRangeException(
                nameof(band), "Q factor must be between 0.1 and 25.5.");
        }

        if (Array.IndexOf(FilterTypes, band.FilterType) < 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(band),
                "Seiren parametric EQ filter type must be one of the evidenced values 3, 4 or 5.");
        }
    }

    public static void ValidateHighPass(bool enabled, byte value)
    {
        if (value > 5)
        {
            throw new ArgumentOutOfRangeException(
                nameof(value), "Seiren HPF state must be 0..5.");
        }

        if (enabled && value == 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(value), "Enabled HPF requires a value 1..5.");
        }
    }

    public static byte HighPassDeviceState(bool enabled, byte value)
    {
        ValidateHighPass(enabled, value);
        return enabled ? value : (byte)0;
    }

    private static Dictionary<byte, (byte, RazerSeirenParametricEqPresetDefinition?)> LoadPresets()
    {
        var source = TrustedHidData.Load("razer-seiren-v3").Object("presets")["presets"];
        var entries = new Dictionary<byte, (byte, RazerSeirenParametricEqPresetDefinition?)>();
        var profiles = new HashSet<byte>();
        foreach (var row in source.Array(CustomProfile, CustomProfile))
        {
            row.Object("id", "profile", "name", "bands", "highPass", "highPassValue");
            var id = row["id"].Byte();
            var preset = (RazerSeirenParametricEqPreset)id;
            var profile = (byte)row["profile"].Integer(PresetProfile, CustomProfile);
            if (!Enum.IsDefined(preset) || !profiles.Add(profile) || (preset == RazerSeirenParametricEqPreset.Custom) != (profile == CustomProfile))
                throw row.Error("invalid-preset-profile");

            // Instrument has a firmware profile but no factory curve; read it from hardware.
            RazerSeirenParametricEqPresetDefinition? definition = null;
            if (row.Has("bands"))
            {
                var bands = row["bands"].Array(BandCount, BandCount).Select((band, index) =>
                {
                    band.Object("enabled", "hz", "gainTenths", "qTenths", "filter");
                    return new RazerParametricEqBand(0, 0, (byte)index, band["enabled"].Boolean() ? (byte)1 : (byte)0,
                        (ushort)band["hz"].Integer(MinimumFrequency, MaximumFrequency),
                        (sbyte)band["gainTenths"].Integer(MinimumGainTenths, MaximumGainTenths),
                        band["qTenths"].Byte(), band["filter"].Byte());
                }).ToArray();
                ValidateBands(ForProfile(bands, profile));
                var enabled = row["highPass"].Boolean();
                var value = row["highPassValue"].Byte();
                ValidateHighPass(enabled, value);
                definition = new(preset, row["name"].Identifier(), profile, bands, enabled, value);
            }
            entries.Add(id, (profile, definition));
        }
        return entries;
    }
}
