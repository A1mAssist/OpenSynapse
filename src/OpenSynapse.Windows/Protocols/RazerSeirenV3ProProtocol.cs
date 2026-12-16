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

    private static readonly IReadOnlyDictionary<byte, RazerSeirenParametricEqPresetDefinition>
        DefaultDefinitions = CreateDefaultDefinitions();

    public static bool IsPreset(byte presetId) =>
        presetId is 6 or 7 or 8 or 9 or 10 or 16;

    public static bool IsParametricPreset(byte presetId) => IsPreset(presetId);

    public static RazerSeirenParametricEqPreset PresetFor(byte presetId) =>
        IsPreset(presetId)
            ? (RazerSeirenParametricEqPreset)presetId
            : throw new ArgumentOutOfRangeException(
                nameof(presetId),
                $"0x{presetId:X2} is not a Seiren V3 Pro parametric EQ preset.");

    public static byte ProfileIdFor(RazerSeirenParametricEqPreset preset) => preset switch
    {
        RazerSeirenParametricEqPreset.Podcast => 1,
        RazerSeirenParametricEqPreset.Arena => 2,
        RazerSeirenParametricEqPreset.FpsCallout => 3,
        RazerSeirenParametricEqPreset.Studio => 4,
        RazerSeirenParametricEqPreset.Instrument => 5,
        RazerSeirenParametricEqPreset.Custom => CustomProfile,
        _ => throw new ArgumentOutOfRangeException(nameof(preset)),
    };

    public static byte ProfileIdForPresetId(byte presetId) =>
        IsPreset(presetId)
            ? ProfileIdFor((RazerSeirenParametricEqPreset)presetId)
            : CustomProfile;

    public static bool TryGetDefinition(
        RazerSeirenParametricEqPreset preset,
        out RazerSeirenParametricEqPresetDefinition definition)
    {
        if (DefaultDefinitions.TryGetValue((byte)preset, out var found))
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

    private static IReadOnlyDictionary<byte, RazerSeirenParametricEqPresetDefinition>
        CreateDefaultDefinitions()
    {
        static RazerParametricEqBand Band(
            byte index,
            bool enabled,
            ushort frequency,
            sbyte gainTenths,
            byte qTenths,
            byte filterType) =>
            new(0, 0, index, enabled ? (byte)1 : (byte)0,
                frequency, gainTenths, qTenths, filterType);

        static RazerSeirenParametricEqPresetDefinition Definition(
            RazerSeirenParametricEqPreset preset,
            string name,
            RazerParametricEqBand[] bands,
            bool hpfEnabled,
            byte hpfValue) =>
            new(preset, name, ProfileIdFor(preset), bands, hpfEnabled, hpfValue);

        // The vendor default profile contains five complete curves. Instrument is a
        // recognized firmware preset/profile pair, but the bundle supplies no
        // default curve for it, so it is left to be read back from hardware rather
        // than synthesized here.
        return new Dictionary<byte, RazerSeirenParametricEqPresetDefinition>
        {
            [(byte)RazerSeirenParametricEqPreset.Podcast] = Definition(
                RazerSeirenParametricEqPreset.Podcast,
                "podcast",
                [
                    Band(0, true, 200, 20, 10, 3),
                    Band(1, true, 350, -40, 20, 5),
                    Band(2, true, 600, -30, 30, 5),
                    Band(3, true, 1500, -20, 20, 5),
                    Band(4, true, 3500, 30, 10, 5),
                    Band(5, true, 7000, -30, 40, 5),
                    Band(6, true, 12000, 20, 10, 4),
                    Band(7, false, 20000, 0, 10, 5),
                ],
                hpfEnabled: true,
                hpfValue: 3),
            [(byte)RazerSeirenParametricEqPreset.Arena] = Definition(
                RazerSeirenParametricEqPreset.Arena,
                "arena",
                [
                    Band(0, true, 220, 10, 10, 3),
                    Band(1, true, 400, -50, 20, 5),
                    Band(2, true, 900, -20, 20, 5),
                    Band(3, true, 2500, 40, 15, 5),
                    Band(4, true, 4500, 30, 15, 5),
                    Band(5, true, 7500, -40, 40, 5),
                    Band(6, true, 10000, 10, 10, 4),
                    Band(7, false, 20000, 0, 10, 5),
                ],
                hpfEnabled: true,
                hpfValue: 5),
            [(byte)RazerSeirenParametricEqPreset.FpsCallout] = Definition(
                RazerSeirenParametricEqPreset.FpsCallout,
                "fpscallout",
                [
                    Band(0, true, 200, -20, 10, 3),
                    Band(1, true, 450, -20, 20, 5),
                    Band(2, true, 800, -40, 30, 5),
                    Band(3, true, 2500, 40, 15, 5),
                    Band(4, true, 4500, -30, 40, 5),
                    Band(5, true, 7500, -30, 30, 5),
                    Band(6, true, 10000, 10, 10, 4),
                    Band(7, false, 20000, 0, 10, 5),
                ],
                hpfEnabled: true,
                hpfValue: 5),
            [(byte)RazerSeirenParametricEqPreset.Studio] = Definition(
                RazerSeirenParametricEqPreset.Studio,
                "studio",
                [
                    Band(0, true, 250, -30, 20, 5),
                    Band(1, true, 600, -30, 20, 5),
                    Band(2, true, 1200, -20, 30, 5),
                    Band(3, true, 3000, 20, 10, 5),
                    Band(4, true, 5000, 20, 10, 5),
                    Band(5, true, 8000, -30, 40, 5),
                    Band(6, true, 12000, 40, 10, 4),
                    Band(7, false, 20000, 0, 10, 5),
                ],
                hpfEnabled: true,
                hpfValue: 3),
            [(byte)RazerSeirenParametricEqPreset.Custom] = Definition(
                RazerSeirenParametricEqPreset.Custom,
                "custom",
                [
                    Band(0, true, 80, 0, 10, 3),
                    Band(1, true, 200, 0, 10, 5),
                    Band(2, true, 400, 0, 10, 5),
                    Band(3, true, 2000, 0, 10, 5),
                    Band(4, true, 4000, 0, 10, 5),
                    Band(5, true, 6000, 0, 10, 5),
                    Band(6, true, 9000, 0, 10, 5),
                    Band(7, false, 20000, 0, 10, 5),
                ],
                hpfEnabled: false,
                hpfValue: 3),
        };
    }
}
