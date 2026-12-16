namespace OpenSynapse.Core.Profiles;

public sealed class HeadsetProfileSettings
{
    public int? VolumePercent { get; set; }
    public bool? SpeakerMute { get; set; }
    public int? SideTone { get; set; }
    public bool? GameModeEnabled { get; set; }
    public bool? MultipointEnabled { get; set; }
    public int? GameChatBalance { get; set; }
    public bool? AncEnabled { get; set; }
    public int? AncModeIndex { get; set; }
    public int? AncLevel { get; set; }
    public bool? ThxEnabled { get; set; }
    public bool? ThxSpatialEnabled { get; set; }
    public bool? ThxEqualizerEnabled { get; set; }
    public string? ThxPreset { get; set; }
    public Dictionary<string, double>? ThxBands { get; set; }
    public Dictionary<string, Dictionary<string, double>>? ThxBandsByPreset { get; set; }
    public bool? ThxNormalizationEnabled { get; set; }
    public int? ThxNormalizationLevel { get; set; }
    public bool? ThxVoiceClarityEnabled { get; set; }
    public int? ThxVoiceClarityLevel { get; set; }
    public bool? ThxBassBoostEnabled { get; set; }
    public int? ThxBassBoostLevel { get; set; }
    public bool? ThxSidetoneEnabled { get; set; }
    public int? ThxSidetoneLevel { get; set; }
    public bool? ThxCaptureNormalizationEnabled { get; set; }
    public int? ThxCaptureNormalizationLevel { get; set; }
    public bool? ThxCaptureVocalClarityEnabled { get; set; }
    public int? ThxCaptureVocalClarityLevel { get; set; }
    public bool? ThxCaptureNoiseReductionEnabled { get; set; }
    public int? ThxCaptureNoiseReductionLevel { get; set; }
    public bool? ThxCaptureVoiceGateEnabled { get; set; }
    public int? ThxCaptureVoiceGateLevel { get; set; }
    public string? EqPreset { get; set; }
    public BlackSharkEqualizerSettings? BlackSharkEq { get; set; }
    public BlackSharkMicEqualizerSettings? BlackSharkMicEq { get; set; }
    public int? HyperSpeedMode { get; set; }
    public int? AudioOutputSource { get; set; }
    public int? TapSpeed { get; set; }
    public Dictionary<string, int>? EqBands { get; set; }
    public Dictionary<string, int>? EqBandsTenths { get; set; }
    public Dictionary<string, Dictionary<string, double>>? EqBandsByPreset { get; set; }
    public string? MicEqPreset { get; set; }
    public Dictionary<string, int>? MicEqBands { get; set; }
    public Dictionary<string, int>? MicEqBandsTenths { get; set; }
    public Dictionary<string, int>? XboxControls { get; set; }
    public int? Bass { get; set; }
    public int? MicrophoneVolumePercent { get; set; }
    public bool? MicrophoneMute { get; set; }
    public int? MicrophoneSampleRate { get; set; }
    public bool? NoiseSuppression { get; set; }
    public int? AudioSourceIndex { get; set; }
    public int? SpatialMode { get; set; }
    public bool? Dolby { get; set; }
    public bool? NightMode { get; set; }
    public bool? VoicePrompts { get; set; }
    public int? MicDeEsser { get; set; }
    public int? MicLimiterDb { get; set; }
    public int? MicReverbIndex { get; set; }
    public int? MicReverbIntensity { get; set; }
    public bool? MicCompressorEnabled { get; set; }
    public int? MicCompressorProfile { get; set; }
    public int? MicCompressorDb { get; set; }
    public int? MicCompressorRatio { get; set; }
    public int? MicCompressorAttack { get; set; }
    public int? MicCompressorRelease { get; set; }
    public bool? MicMonitoringEnabled { get; set; }
    public bool? ParametricEqEnabled { get; set; }
    public int? ParametricEqBandIndex { get; set; }
    public int? ParametricEqFrequency { get; set; }
    public int? ParametricEqGain { get; set; }
    public int? ParametricEqQ { get; set; }
    public int? ParametricEqProfile { get; set; }
    public int? ParametricEqDirection { get; set; }
    public int? ParametricEqFilterType { get; set; }
    public SeirenParametricEqProfileSettings? SeirenParametricEq { get; set; }
    public int? HapticsStrength { get; set; }
    public bool? HapticsEnabled { get; set; }
    public bool? AutoPause { get; set; }
    public int? AutoShutdownMinutes { get; set; }
    public bool? AutoSleepEnabled { get; set; }
    public bool? Dnd { get; set; }
    public bool? GestureControl { get; set; }
    public int? ChromaBrightness { get; set; }
    public string? ChromaEffect { get; set; }
    public Dictionary<string, string>? ChromaParameters { get; set; }
    public OledProfileSettings? KrakenOled { get; set; }

    internal void ApplySafeDefaults()
    {
        BlackSharkEq?.Validate();
        BlackSharkMicEq?.Validate();
        MouseProfileSettings.ValidateRange(HyperSpeedMode, 0, 1, nameof(HyperSpeedMode));
        MouseProfileSettings.ValidateRange(AudioOutputSource, 0, 1, nameof(AudioOutputSource));
        if (TapSpeed is { } tapSpeed && tapSpeed is not (30 or 60 or 90 or 120))
            throw new InvalidDataException("TapSpeed must be 30, 60, 90 or 120 milliseconds.");
        MouseProfileSettings.ValidatePercent(VolumePercent, nameof(VolumePercent));
        MouseProfileSettings.ValidatePercent(MicrophoneVolumePercent, nameof(MicrophoneVolumePercent));
        if (MicrophoneSampleRate is { } rate && !Audio.SeirenMiniAudioChange.IsSupportedSampleRate(rate))
            throw new InvalidDataException("MicrophoneSampleRate must be 44100, 48000 or 96000 Hz.");
        MouseProfileSettings.ValidatePercent(GameChatBalance, nameof(GameChatBalance));
        MouseProfileSettings.ValidatePercent(SideTone, nameof(SideTone));
        MouseProfileSettings.ValidatePercent(Bass, nameof(Bass));
        MouseProfileSettings.ValidateRange(AncModeIndex, 0, 2, nameof(AncModeIndex));
        MouseProfileSettings.ValidateRange(AncLevel, 0, 10, nameof(AncLevel));
        MouseProfileSettings.ValidatePercent(ThxNormalizationLevel, nameof(ThxNormalizationLevel));
        MouseProfileSettings.ValidatePercent(ThxVoiceClarityLevel, nameof(ThxVoiceClarityLevel));
        MouseProfileSettings.ValidatePercent(ThxBassBoostLevel, nameof(ThxBassBoostLevel));
        MouseProfileSettings.ValidatePercent(ThxSidetoneLevel, nameof(ThxSidetoneLevel));
        MouseProfileSettings.ValidatePercent(
            ThxCaptureNormalizationLevel, nameof(ThxCaptureNormalizationLevel));
        MouseProfileSettings.ValidatePercent(
            ThxCaptureVocalClarityLevel, nameof(ThxCaptureVocalClarityLevel));
        MouseProfileSettings.ValidatePercent(
            ThxCaptureNoiseReductionLevel, nameof(ThxCaptureNoiseReductionLevel));
        MouseProfileSettings.ValidatePercent(
            ThxCaptureVoiceGateLevel, nameof(ThxCaptureVoiceGateLevel));
        MouseProfileSettings.ValidateRange(AudioSourceIndex, 0, 4, nameof(AudioSourceIndex));
        MouseProfileSettings.ValidateRange(SpatialMode, 0, 3, nameof(SpatialMode));
        MouseProfileSettings.ValidatePercent(MicDeEsser, nameof(MicDeEsser));
        MouseProfileSettings.ValidateRange(MicLimiterDb, -60, 0, nameof(MicLimiterDb));
        MouseProfileSettings.ValidateRange(MicReverbIndex, 0, 3, nameof(MicReverbIndex));
        MouseProfileSettings.ValidatePercent(MicReverbIntensity, nameof(MicReverbIntensity));
        MouseProfileSettings.ValidateRange(MicCompressorProfile, 0, byte.MaxValue, nameof(MicCompressorProfile));
        MouseProfileSettings.ValidateRange(MicCompressorDb, -128, 0, nameof(MicCompressorDb));
        MouseProfileSettings.ValidateRange(MicCompressorRatio, 0, ushort.MaxValue, nameof(MicCompressorRatio));
        MouseProfileSettings.ValidateRange(MicCompressorAttack, 0, ushort.MaxValue, nameof(MicCompressorAttack));
        MouseProfileSettings.ValidateRange(MicCompressorRelease, 0, ushort.MaxValue, nameof(MicCompressorRelease));
        MouseProfileSettings.ValidateRange(ParametricEqBandIndex, 0, 9, nameof(ParametricEqBandIndex));
        MouseProfileSettings.ValidateRange(ParametricEqFrequency, 0, ushort.MaxValue, nameof(ParametricEqFrequency));
        MouseProfileSettings.ValidateRange(ParametricEqGain, -128, 127, nameof(ParametricEqGain));
        MouseProfileSettings.ValidateRange(ParametricEqQ, 0, byte.MaxValue, nameof(ParametricEqQ));
        MouseProfileSettings.ValidateRange(ParametricEqProfile, 0, byte.MaxValue, nameof(ParametricEqProfile));
        MouseProfileSettings.ValidateRange(ParametricEqDirection, 0, byte.MaxValue, nameof(ParametricEqDirection));
        MouseProfileSettings.ValidateRange(ParametricEqFilterType, 0, byte.MaxValue, nameof(ParametricEqFilterType));
        SeirenParametricEq?.ApplySafeDefaults();
        MouseProfileSettings.ValidateRange(HapticsStrength, 0, ushort.MaxValue, nameof(HapticsStrength));
        MouseProfileSettings.ValidateNonNegative(AutoShutdownMinutes, nameof(AutoShutdownMinutes));
        MouseProfileSettings.ValidatePercent(ChromaBrightness, nameof(ChromaBrightness));
        EqBands = NormalizeBands(EqBands, nameof(EqBands));
        if (EqBandsByPreset is not null)
        {
            foreach (var (preset, bands) in EqBandsByPreset)
            {
                if (preset.Length != 2 || !byte.TryParse(preset, System.Globalization.NumberStyles.HexNumber,
                        System.Globalization.CultureInfo.InvariantCulture, out _) ||
                    bands is null || bands.Count != 10 || Enumerable.Range(0, 10).Any(index => !bands.ContainsKey(index.ToString(System.Globalization.CultureInfo.InvariantCulture))))
                    throw new InvalidDataException("Hardware EQ banks require a byte preset id and ten indexed bands.");
            }
            EqBandsByPreset = NormalizeBandsByPreset(EqBandsByPreset);
        }
        if (EqBandsTenths is not null)
        {
            foreach (var value in EqBandsTenths.Values)
                MouseProfileSettings.ValidateRange(value, -128, 127, nameof(EqBandsTenths));
            EqBandsTenths = new Dictionary<string, int>(EqBandsTenths, StringComparer.OrdinalIgnoreCase);
        }
        ThxBands = NormalizeThxBands(ThxBands);
        ThxBandsByPreset = NormalizeBandsByPreset(ThxBandsByPreset);
        MicEqBands = NormalizeBands(MicEqBands, nameof(MicEqBands));
        if (MicEqBandsTenths is not null)
        {
            foreach (var value in MicEqBandsTenths.Values)
                MouseProfileSettings.ValidateRange(value, -128, 127, nameof(MicEqBandsTenths));
            MicEqBandsTenths = new(MicEqBandsTenths, StringComparer.OrdinalIgnoreCase);
        }
        if (XboxControls is not null)
        {
            if (XboxControls.Count > 32 || XboxControls.Keys.Any(key => string.IsNullOrWhiteSpace(key) || key.Length > 64))
                throw new InvalidDataException("Invalid Xbox control settings.");
            foreach (var value in XboxControls.Values)
                MouseProfileSettings.ValidateRange(value, 0, 65535, nameof(XboxControls));
            XboxControls = new(XboxControls, StringComparer.Ordinal);
        }
        ChromaParameters = ChromaParameters is null
            ? null
            : ProfileDictionary.Normalize(ChromaParameters);
        KrakenOled?.ApplySafeDefaults();
    }

    private static Dictionary<string, int>? NormalizeBands(
        IReadOnlyDictionary<string, int>? source,
        string name)
    {
        if (source is null)
        {
            return null;
        }

        var result = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var (key, value) in source)
        {
            if (string.IsNullOrWhiteSpace(key))
            {
                continue;
            }
            if (value is < -24 or > 100)
            {
                throw new InvalidDataException($"{name} values must be between -24 and 100.");
            }
            result[key] = value;
        }
        return result;
    }

    private static Dictionary<string, double>? NormalizeThxBands(IReadOnlyDictionary<string, double>? source)
    {
        if (source is null) return null;
        var result = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        foreach (var (key, value) in source)
        {
            if (string.IsNullOrWhiteSpace(key)) continue;
            if (!double.IsFinite(value) || value is < -24 or > 100)
                throw new InvalidDataException("THX band gains must be finite and between -24 and 100.");
            result[key] = value;
        }
        return result;
    }

    private static Dictionary<string, Dictionary<string, double>>? NormalizeBandsByPreset(
        IReadOnlyDictionary<string, Dictionary<string, double>>? source)
    {
        if (source is null)
        {
            return null;
        }

        var result = new Dictionary<string, Dictionary<string, double>>(
            StringComparer.OrdinalIgnoreCase);
        foreach (var (preset, bands) in source)
        {
            if (string.IsNullOrWhiteSpace(preset) ||
                NormalizeThxBands(bands) is not { } normalized)
            {
                continue;
            }
            result[preset] = normalized;
        }
        return result;
    }
}

/// <summary>
/// Complete Seiren V3 Pro (058E) parametric EQ state: one of the six hardware presets,
/// its eight editable parametric bands, the ten-byte band-status table and the
/// separate HPF state. Kept separate from the single-band Feature91 fields.
/// </summary>
public sealed class SeirenParametricEqProfileSettings
{
    public int? PresetId { get; set; }
    public List<SeirenParametricEqBandProfile>? Bands { get; set; }
    public List<int>? Statuses { get; set; }
    public bool? HighPassEnabled { get; set; }
    public int? HighPassValue { get; set; }

    internal void ApplySafeDefaults()
    {
        if (PresetId is not { } preset || preset is not (6 or 7 or 8 or 9 or 10 or 16))
        {
            throw new InvalidDataException(
                "Seiren parametric EQ requires a preset of 6, 7, 8, 9, 10 or 16.");
        }

        if (Bands is not { } bands)
        {
            throw new InvalidDataException("Seiren parametric EQ requires eight bands.");
        }

        if (bands.Count != 8)
        {
            throw new InvalidDataException("Seiren parametric EQ requires eight bands.");
        }

        var indices = new HashSet<int>();
        foreach (var band in bands)
        {
            if (band is null)
            {
                throw new InvalidDataException(
                    "Seiren parametric EQ bands must not contain null entries.");
            }

            band.ApplySafeDefaults();
            if (!indices.Add(band.Index))
            {
                throw new InvalidDataException(
                    $"Duplicate Seiren parametric EQ band {band.Index}.");
            }
        }

        if (indices.Count != 8 || indices.Any(index => index is < 0 or >= 8))
        {
            throw new InvalidDataException(
                "Seiren parametric EQ bands must cover indices 0..7.");
        }

        if (Statuses is not { } statuses)
        {
            throw new InvalidDataException(
                "Seiren parametric EQ requires ten saved status entries.");
        }

        if (statuses.Count != 10 || statuses.Any(status => status is not (0 or 1)))
        {
            throw new InvalidDataException(
                "Seiren parametric EQ statuses must contain ten values of 0 or 1.");
        }

        foreach (var band in bands)
        {
            if (statuses[band.Index] != (band.Enabled ? 1 : 0))
            {
                throw new InvalidDataException(
                    $"Seiren parametric EQ status {band.Index} does not match its band.");
            }
        }

        if (HighPassEnabled is null)
        {
            throw new InvalidDataException(
                "Seiren parametric EQ requires an explicit high-pass filter state.");
        }

        if (HighPassValue is null)
        {
            throw new InvalidDataException(
                "Seiren parametric EQ requires a high-pass filter value between 0 and 5.");
        }

        MouseProfileSettings.ValidateRange(HighPassValue, 0, 5, nameof(HighPassValue));
        if (HighPassEnabled == true && HighPassValue == 0)
        {
            throw new InvalidDataException(
                "Enabled Seiren high-pass filter requires a value between 1 and 5.");
        }
    }

    internal SeirenParametricEqProfileSettings Clone() => new()
    {
        PresetId = PresetId,
        Bands = Bands?.Select(band => band?.Clone()!).ToList(),
        Statuses = Statuses?.ToList(),
        HighPassEnabled = HighPassEnabled,
        HighPassValue = HighPassValue,
    };
}

public sealed class SeirenParametricEqBandProfile
{
    public int Index { get; set; }
    public bool Enabled { get; set; }
    public int Frequency { get; set; }
    public int GainTenths { get; set; }
    public int QFactorTenths { get; set; }
    public int FilterType { get; set; }

    internal void ApplySafeDefaults()
    {
        MouseProfileSettings.ValidateRange(Index, 0, 7, nameof(Index));
        MouseProfileSettings.ValidateRange(Frequency, 20, 20_000, nameof(Frequency));
        MouseProfileSettings.ValidateRange(GainTenths, -120, 120, nameof(GainTenths));
        MouseProfileSettings.ValidateRange(QFactorTenths, 1, 255, nameof(QFactorTenths));
        if (FilterType is not (3 or 4 or 5))
        {
            throw new InvalidDataException(
                "Seiren parametric EQ filter type must be one of 3, 4 or 5.");
        }
    }

    internal SeirenParametricEqBandProfile Clone() => new()
    {
        Index = Index,
        Enabled = Enabled,
        Frequency = Frequency,
        GainTenths = GainTenths,
        QFactorTenths = QFactorTenths,
        FilterType = FilterType,
    };
}
