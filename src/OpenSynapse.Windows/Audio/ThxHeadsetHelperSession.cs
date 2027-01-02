using System.Globalization;
using System.Text.Json;
using OpenSynapse.Core.Audio;

namespace OpenSynapse.Windows.Audio;

/// <summary>
/// One helper process owns one headset. V3 talks to the flat container API;
/// V4 registers the device with its Razer product ID and uses the property API.
/// </summary>
internal sealed class ThxHeadsetHelperSession
{
    private const string PresetGroupId = "profile_presets";
    private const string SpatialPropertyId = "spatial_enabled";
    private const string EqualizerPropertyId = "eq_enabled";
    private const string NormalizationEnabledPropertyId = "volume_leveling_enabled";
    private const string NormalizationLevelPropertyId = "volume_leveling_level";
    private const string BassBoostEnabledPropertyId = "bassboost_enabled";
    private const string BassBoostLevelPropertyId = "bassboost_level";
    private const string VoiceClarityEnabledPropertyId = "voice_clarity_enabled";
    private const string VoiceClarityLevelPropertyId = "voice_clarity_level";
    private const string FloatPropertyType = "Float";
    private const int SidetoneMinimum = 1;
    private const int SidetoneMaximum = 3162;
    private static readonly int[] Frequencies = [31, 63, 125, 250, 500, 1000, 2000, 4000, 8000, 16000];

    private ThxHeadsetProfile? _profile;
    private ThxV3NativeClient? _v3;
    private ThxAudioNativeClient? _v4;
    private string? _v4Device;

    internal ThxAudioHelperResponse Execute(ThxAudioHelperRequest request)
    {
        if (!TryParseProductId(request.ProductId, out var productId) ||
            ThxHeadsetAdmission.GetProfile(productId) is not { } profile)
        {
            return Fail("ThxHeadsetUnsupported");
        }

        try
        {
            EnsureClient(profile, request.ContainerId);
            var accepted = request.Operation switch
            {
                "read" => true,
                "setSpatial" => SetSpatial(profile, request.ContainerId, request.Enabled),
                "setEqualizer" => SetEqualizer(profile, request.Enabled),
                "selectPreset" => SelectPreset(profile, request.ContainerId, request),
                "setGains" => SetGains(profile, request.ContainerId, request),
                "setCaptureGains" => SetCaptureGains(profile, request.ContainerId, request),
                "setEnhancement" => SetEnhancement(profile, request.ContainerId, request),
                _ => false,
            };
            return CompleteOperation(accepted, request.Operation,
                ReadState(profile, request.ContainerId), request);
        }
        catch (Exception exception) when (
            exception is InvalidOperationException or InvalidDataException or ArgumentException or JsonException)
        {
            return Fail(exception is ArgumentException ? "ThxInvalidRequest" : "ThxNativeFailure");
        }
    }

    internal static ThxAudioHelperResponse CompleteOperation(
        bool accepted, string operation, ThxAudioState state, ThxAudioHelperRequest? request = null)
    {
        if (operation != "read") accepted &= state.CanEdit;
        if (request is not null)
            accepted &= operation switch
            {
                "setSpatial" => state.SpatialEnabled == request.Enabled,
                "setEqualizer" => state.EqualizerEnabled == request.Enabled,
                "selectPreset" => state.SelectedPresetId == request.PresetId &&
                    (request.GainsDb is null || GainsMatch(state.EqualizerBands, request.GainsDb, state.Endpoint == ThxAudioEndpoint.Speakers)),
                "setGains" => GainsMatch(state.EqualizerBands, request.GainsDb),
                "setCaptureGains" => state.CaptureEqualizerEnabled == true &&
                    GainsMatch(state.CaptureEqualizerBands, request.GainsDb),
                _ => true,
            };
        return new(ThxAudioHelperProtocol.Version, true,
            new ThxAudioStatus(
                accepted ? ThxAudioAvailability.Available : ThxAudioAvailability.OperationRejected,
                accepted ? null : $"ThxOperationRejected:{operation}", state), null);
    }

    // Native gains round-trip through float.
    private static bool GainsMatch(IReadOnlyList<ThxAudioBand>? actual, double[]? expected, bool allowSeven = false) =>
        expected is not null && (expected.Length == 10 || allowSeven && expected.Length == 7) && actual?.Count == expected.Length &&
        actual.Zip(expected).All(pair => Math.Abs(pair.First.GainDb - pair.Second) <= 0.001);

    private void EnsureClient(ThxHeadsetProfile profile, string? containerId)
    {
        if (_profile is not null && _profile.ProductId != profile.ProductId)
        {
            throw new InvalidOperationException("The THX headset changed inside one helper session.");
        }
        _profile = profile;

        if (profile.NativeVersion == ThxNativeVersion.V3)
        {
            if (string.IsNullOrWhiteSpace(containerId))
            {
                throw new ArgumentException("A V3 THX endpoint container ID is required.");
            }
            if (containerId.Length > 128 || containerId.Any(char.IsControl))
            {
                throw new ArgumentException("The THX endpoint container ID is invalid.");
            }
            _v3 ??= new ThxV3NativeClient(
                ThxHeadsetAdmission.NativeDllPath(profile),
                profile.NativeDllLength,
                profile.NativeDllSha256);
            _v3.Initialize(containerId);
            return;
        }

        _v4 ??= new ThxAudioNativeClient(
            ThxHeadsetAdmission.NativeDllPath(profile),
            profile.NativeDllLength,
            profile.NativeDllSha256);
        if (_v4Device is not null)
        {
            return;
        }

        var device = JsonSerializer.Serialize(new
        {
            productId = profile.V4ProductId,
            endpointId = profile.V4EndpointId ?? string.Empty,
        });
        if (!_v4.AddDevice(device))
        {
            throw new InvalidOperationException("The THX V4 device registration failed.");
        }
        _v4Device = device;
    }

    private bool SetSpatial(ThxHeadsetProfile profile, string? containerId, bool? enabled)
    {
        if (enabled is not { } value)
        {
            throw new ArgumentException("The THX spatial value is missing.");
        }

        if (profile.NativeVersion == ThxNativeVersion.V3)
        {
            return _v3!.GetSpatial(containerId!) == value || _v3.SetSpatial(containerId!, value);
        }

        var current = ThxVendorJson.ParseBoolean(_v4!.GetProperty(_v4Device!, SpatialPropertyId));
        return current == value ||
            _v4.SetProperty(_v4Device!, SpatialPropertyId, value ? "true" : "false", null);
    }

    private bool SetEqualizer(ThxHeadsetProfile profile, bool? enabled)
    {
        if (enabled is not { } value)
        {
            throw new ArgumentException("The THX equalizer value is missing.");
        }

        // V3 has no separate EQ switch; the selected preset owns it.
        if (profile.NativeVersion == ThxNativeVersion.V3)
        {
            return value;
        }

        var current = ThxVendorJson.ParseBoolean(_v4!.GetProperty(_v4Device!, EqualizerPropertyId));
        return current == value ||
            _v4.SetProperty(_v4Device!, EqualizerPropertyId, value ? "true" : "false", null);
    }

    private bool SelectPreset(ThxHeadsetProfile profile, string? containerId, ThxAudioHelperRequest request)
    {
        if (request.PresetId is not { } presetId ||
            string.IsNullOrWhiteSpace(presetId) ||
            presetId.Length > 256 ||
            !string.Equals(presetId, presetId.Trim(), StringComparison.Ordinal) ||
            presetId.Any(char.IsControl))
        {
            throw new ArgumentException("The THX preset ID is invalid.");
        }

        if (profile.NativeVersion == ThxNativeVersion.V3)
        {
            if (!_v3!.SetPreset(containerId!, presetId))
            {
                return false;
            }
            return request.GainsDb is not { } gains || SetV3Gains(containerId!, gains);
        }

        if (!SelectV4Preset(
                () => _v4!.GetPresetList(_v4Device!, PresetGroupId),
                id => _v4!.SelectPreset(_v4Device!, PresetGroupId, id), presetId))
        {
            return false;
        }
        return request.GainsDb is not { } v4Gains || SetV4Gains(v4Gains);
    }

    private bool SetGains(ThxHeadsetProfile profile, string? containerId, ThxAudioHelperRequest request)
    {
        if (request.GainsDb is not { } gains)
        {
            throw new ArgumentException("The THX equalizer gains are missing.");
        }
        return profile.NativeVersion == ThxNativeVersion.V3
            ? SetV3Gains(containerId!, gains)
            : SetV4Gains(gains);
    }

    private bool SetV3Gains(string containerId, IReadOnlyList<double> gains)
    {
        if (gains.Count != 10 || !ValidGains(gains))
        {
            throw new ArgumentException("The THX equalizer gains are invalid.");
        }
        return _v3!.SetEqGains(containerId, JsonSerializer.Serialize(gains));
    }

    private bool SetCaptureGains(ThxHeadsetProfile profile, string? containerId, ThxAudioHelperRequest request)
    {
        if (request.GainsDb is not { } gains)
        {
            throw new ArgumentException("The THX microphone equalizer gains are missing.");
        }
        if (profile.NativeVersion != ThxNativeVersion.V3)
        {
            throw new ArgumentException("The THX microphone equalizer is available only on V3.");
        }
        var v3 = _v3 ?? throw new InvalidOperationException("The THX V3 client is not initialized.");
        if (gains.Length != 10 || !ValidGains(gains) || !v3.HasCaptureEq)
        {
            throw new ArgumentException("The THX microphone equalizer gains are invalid.");
        }
        // Synapse has no separate switch for the headset microphone EQ; a curve
        // that was left disabled by another tool must not swallow the write.
        if (!v3.GetCaptureEqEnabled(containerId!) &&
            !v3.SetCaptureEqEnabled(containerId!, true))
        {
            return false;
        }
        return v3.SetCaptureEqGains(containerId!, JsonSerializer.Serialize(gains));
    }

    private bool SetV4Gains(IReadOnlyList<double> gains)
    {
        if (gains.Count != 10 || !ValidGains(gains))
        {
            throw new ArgumentException("The THX equalizer gains are invalid.");
        }

        for (var index = 0; index < gains.Count; index++)
        {
            if (!_v4!.SetProperty(
                    _v4Device!,
                    $"eq_band_{index + 1}_gain_db",
                    JsonSerializer.Serialize(gains[index]),
                    FloatPropertyType))
            {
                return false;
            }
        }
        return true;
    }

    private bool SetEnhancement(ThxHeadsetProfile profile, string? containerId, ThxAudioHelperRequest request)
    {
        if (request.Enhancement is not { } kind ||
            request.Enabled is not { } enabled ||
            request.LevelPercent is not (null or >= 0 and <= 100))
        {
            throw new ArgumentException("The THX enhancement value is invalid.");
        }

        if (kind == "sidetone")
        {
            if (!profile.HasSidetone || profile.NativeVersion != ThxNativeVersion.V3)
            {
                throw new ArgumentException("THX sidetone is not available on this device.");
            }

            var currentEnabled = _v3!.GetSidetone(containerId!);
            if (currentEnabled != enabled && !_v3.SetSidetone(containerId!, enabled))
            {
                return false;
            }
            if (!enabled || request.LevelPercent is not { } percent)
            {
                return true;
            }

            var raw = (int)Math.Round(
                SidetoneMinimum + percent / 100d * (SidetoneMaximum - SidetoneMinimum),
                MidpointRounding.AwayFromZero);
            return _v3.GetSidetoneLevel(containerId!) == raw ||
                _v3.SetSidetoneLevel(containerId!, raw);
        }

        if (kind == "captureVoiceGate")
        {
            if (profile.NativeVersion != ThxNativeVersion.V3)
            {
                throw new ArgumentException("THX capture voice gate is available only on V3.");
            }
            var currentEnabled = _v3!.GetCaptureVoiceGate(containerId!);
            if (currentEnabled != enabled && !_v3.SetCaptureVoiceGate(containerId!, enabled))
            {
                return false;
            }
            if (!enabled || request.LevelPercent is not { } gatePercent)
            {
                return true;
            }

            var gateLevel = VoiceGateRaw(gatePercent);
            return Math.Abs(_v3.GetCaptureVoiceGateLevel(containerId!) - gateLevel) < 0.01f ||
                _v3.SetCaptureVoiceGateLevel(containerId!, gateLevel);
        }

        if (kind == "captureVocalClarity")
        {
            if (profile.NativeVersion != ThxNativeVersion.V3)
            {
                throw new ArgumentException("THX capture vocal clarity is available only on V3.");
            }

            var currentEnabled = _v3!.GetCaptureVocalClarity(containerId!);
            if (currentEnabled != enabled && !_v3.SetCaptureVocalClarity(containerId!, enabled))
            {
                return false;
            }
            if (!enabled || request.LevelPercent is not { } clarityPercent)
            {
                return true;
            }

            var level = Math.Clamp(clarityPercent, 0, 100);
            if (_v3.GetCaptureVocalClarityLevel(containerId!) == level)
            {
                return true;
            }

            // The firmware ignores a level write while vocal clarity is enabled.
            _v3.SetCaptureVocalClarity(containerId!, false);
            var applied = _v3.SetCaptureVocalClarityLevel(containerId!, level);
            return _v3.SetCaptureVocalClarity(containerId!, true) && applied;
        }

        if (profile.NativeVersion == ThxNativeVersion.V3)
        {
            var (getEnabled, setEnabled, getLevel, setLevel) = kind switch
            {
                "voiceClarity" =>
                    ((Func<bool>)(() => _v3!.GetVocalClarity(containerId!)),
                     (Func<bool, bool>)(value => _v3!.SetVocalClarity(containerId!, value)),
                     (Func<int>)(() => _v3!.GetVocalClarityLevel(containerId!)),
                     (Func<int, bool>)(value => _v3!.SetVocalClarityLevel(containerId!, value))),
                "soundNormalization" =>
                    ((Func<bool>)(() => _v3!.GetNormalization(containerId!)),
                     (Func<bool, bool>)(value => _v3!.SetNormalization(containerId!, value)),
                     (Func<int>)(() => _v3!.GetNormalizationLevel(containerId!)),
                     (Func<int, bool>)(value => _v3!.SetNormalizationLevel(containerId!, value))),
                "bassBoost" =>
                    ((Func<bool>)(() => _v3!.GetBassBoost(containerId!)),
                     (Func<bool, bool>)(value => _v3!.SetBassBoost(containerId!, value)),
                     (Func<int>)(() => _v3!.GetBassBoostLevel(containerId!)),
                     (Func<int, bool>)(value => _v3!.SetBassBoostLevel(containerId!, value))),
                "captureNormalization" =>
                    ((Func<bool>)(() => _v3!.GetCaptureNormalization(containerId!)),
                     (Func<bool, bool>)(value => _v3!.SetCaptureNormalization(containerId!, value)),
                     (Func<int>)(() => _v3!.GetCaptureNormalizationLevel(containerId!)),
                     (Func<int, bool>)(value => _v3!.SetCaptureNormalizationLevel(containerId!, value))),
                "captureNoiseReduction" =>
                    ((Func<bool>)(() => _v3!.GetCaptureNoiseReduction(containerId!)),
                     (Func<bool, bool>)(value => _v3!.SetCaptureNoiseReduction(containerId!, value)),
                     (Func<int>)(() => _v3!.GetCaptureNoiseReductionLevel(containerId!)),
                     (Func<int, bool>)(value => _v3!.SetCaptureNoiseReductionLevel(containerId!, value))),
                _ => throw new ArgumentException("The THX enhancement kind is invalid."),
            };

            if (getEnabled() != enabled && !setEnabled(enabled))
            {
                return false;
            }
            if (!enabled || request.LevelPercent is not { } level)
            {
                return true;
            }
            return getLevel() == level || setLevel(level);
        }

        var (enabledProperty, levelProperty) = kind switch
        {
            "voiceClarity" => (VoiceClarityEnabledPropertyId, VoiceClarityLevelPropertyId),
            "soundNormalization" => (NormalizationEnabledPropertyId, NormalizationLevelPropertyId),
            "bassBoost" => (BassBoostEnabledPropertyId, BassBoostLevelPropertyId),
            _ => throw new ArgumentException("The THX enhancement kind is invalid."),
        };

        var current = ThxVendorJson.ParseBoolean(_v4!.GetProperty(_v4Device!, enabledProperty));
        if (current != enabled &&
            !_v4.SetProperty(_v4Device!, enabledProperty, enabled ? "true" : "false", null))
        {
            return false;
        }
        if (!enabled || request.LevelPercent is not { } percentValue)
        {
            return true;
        }

        var target = percentValue / 100d;
        var currentLevel = ThxVendorJson.ParseFloat(_v4.GetProperty(_v4Device!, levelProperty), 0, 1);
        return Math.Abs(currentLevel - target) <= 0.000001 ||
            _v4.SetProperty(
                _v4Device!,
                levelProperty,
                JsonSerializer.Serialize(target),
                FloatPropertyType);
    }

    private ThxAudioState ReadState(ThxHeadsetProfile profile, string? containerId)
    {
        if (profile.NativeVersion == ThxNativeVersion.V3)
        {
            return ReadV3State(profile, containerId!);
        }

        return ReadV4State(
            id => _v4!.GetProperty(_v4Device!, id),
            () => _v4!.GetPresetList(_v4Device!, PresetGroupId),
            () => _v4!.GetSelectedPreset(_v4Device!, PresetGroupId));
    }

    internal static ThxAudioState ReadV4State(
        Func<string, string> readProperty,
        Func<string> readPresets,
        Func<string> readSelected)
    {
        var spatial = ThxVendorJson.ParseBoolean(readProperty(SpatialPropertyId));
        var equalizer = ThxVendorJson.ParseBoolean(readProperty(EqualizerPropertyId));
        var selected = TryRead(() => ThxVendorJson.ParseSelectedPresetValue(readSelected()));
        var presets = ReadPresetList(readPresets, selected);
        var gains = TryRead(() => Enumerable.Range(1, 10)
            .Select(index => ThxVendorJson.ParseFloat(readProperty($"eq_band_{index}_gain_db"), -24, 24))
            .ToArray());
        return new ThxAudioState(
            ThxAudioEndpoint.Headphones,
            spatial,
            equalizer,
            selected,
            presets,
            gains is null ? [] : ToBands(gains),
            new Dictionary<string, IReadOnlyList<double>>(StringComparer.Ordinal),
            ThxAudioHelperSession.TryReadEnhancement(
                () => readProperty(NormalizationEnabledPropertyId), () => readProperty(NormalizationLevelPropertyId)),
            ThxAudioHelperSession.TryReadEnhancement(
                () => readProperty(VoiceClarityEnabledPropertyId), () => readProperty(VoiceClarityLevelPropertyId)),
            CanEdit: true,
            BassBoost: ThxAudioHelperSession.TryReadEnhancement(
                () => readProperty(BassBoostEnabledPropertyId), () => readProperty(BassBoostLevelPropertyId)));
    }

    private ThxAudioState ReadV3State(ThxHeadsetProfile profile, string containerId)
    {
        var v3 = _v3!;
        var spatial = v3.GetSpatial(containerId);
        var selected = TryRead(() => ThxVendorJson.ParseSelectedPresetValue(v3.GetPreset(containerId)));
        var presets = ReadV3PresetList(() => v3.GetPresetList(containerId), selected);
        presets = ThxV3PresetCatalog.Filter(presets,
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
                "THX", "usb", "1532", profile.ProductId.ToString("x4", CultureInfo.InvariantCulture)),
            profile.ProductId, spatial, selected);
        var gains = TryRead(() => ThxVendorJson.ParseGains(v3.GetEqGains(containerId))) ?? [];
        return new ThxAudioState(
            ThxAudioEndpoint.Headphones,
            spatial,
            true,
            selected,
            presets,
            ToBands(gains),
            new Dictionary<string, IReadOnlyList<double>>(StringComparer.Ordinal),
            TryReadEnhancement(
                () => v3.GetNormalization(containerId),
                () => v3.GetNormalizationLevel(containerId)),
            TryReadEnhancement(
                () => v3.GetVocalClarity(containerId),
                () => v3.GetVocalClarityLevel(containerId)),
            true,
            new ThxAudioEnhancement(
                v3.GetSidetone(containerId),
                SidetonePercent(v3.GetSidetoneLevel(containerId))),
            BassBoost: TryReadEnhancement(
                () => v3.GetBassBoost(containerId),
                () => v3.GetBassBoostLevel(containerId)),
            CaptureNormalization: TryReadEnhancement(
                () => v3.GetCaptureNormalization(containerId),
                () => v3.GetCaptureNormalizationLevel(containerId)),
            CaptureVocalClarity: TryReadEnhancement(
                () => v3.GetCaptureVocalClarity(containerId),
                () => v3.GetCaptureVocalClarityLevel(containerId)),
            CaptureNoiseReduction: TryReadEnhancement(
                () => v3.GetCaptureNoiseReduction(containerId),
                () => v3.GetCaptureNoiseReductionLevel(containerId)),
            CaptureVoiceGate: TryReadVoiceGateEnhancement(
                () => v3.GetCaptureVoiceGate(containerId),
                () => v3.GetCaptureVoiceGateLevel(containerId)),
            CaptureEqualizerBands: TryReadCaptureEqBands(v3, containerId),
            CaptureEqualizerEnabled: v3.HasCaptureEq ? v3.GetCaptureEqEnabled(containerId) : null);
    }

    private static IReadOnlyList<ThxAudioBand>? TryReadCaptureEqBands(
        ThxV3NativeClient v3,
        string containerId)
    {
        if (!v3.HasCaptureEq)
        {
            return null;
        }

        var gains = TryRead(() => v3.GetCaptureEqGains(containerId) is { } json
            ? ThxVendorJson.ParseGains(json)
            : null);
        return gains is { Count: 10 } ? ToBands(gains) : null;
    }

    /// <summary>null means this device or component cannot report the enhancement.</summary>
    internal static ThxAudioEnhancement? TryReadEnhancement(Func<bool> enabled, Func<int> level) =>
        TryRead(() => new ThxAudioEnhancement(enabled(), ClampPercent(level())));

    internal static ThxAudioEnhancement? TryReadVoiceGateEnhancement(
        Func<bool> enabled,
        Func<float> level) =>
        TryRead(() => new ThxAudioEnhancement(enabled(), VoiceGatePercent(level())));

    internal static IReadOnlyList<ThxAudioPreset> ReadV3PresetList(Func<string> read, string? selected = null) =>
        ReadPresetList(read, selected);

    private static IReadOnlyList<ThxAudioPreset> ReadPresetList(Func<string> read, string? selected = null)
    {
        // The 3.2.18.0 package can return a truncated preset list; spatial and EQ
        // still answer, so a broken list must not fail the whole card.
        var entries = TryRead(() => ThxVendorJson.ParsePresetEntries(read()));
        var presets = entries?.Select(entry => new ThxAudioPreset(entry.Id, entry.Name)).ToArray() ?? [];
        return string.IsNullOrWhiteSpace(selected) || presets.Any(preset => preset.Id == selected)
            ? presets
            : [new ThxAudioPreset(selected, selected), .. presets];
    }

    internal static bool SelectV4Preset(Func<string> readPresets, Func<string, bool> select, string presetId) =>
        ReadPresetList(readPresets).Any(preset => string.Equals(preset.Id, presetId, StringComparison.Ordinal)) &&
        select(presetId);

    internal static IReadOnlyList<ThxAudioBand> ToBands(IReadOnlyList<double> gains) =>
        gains.Count == Frequencies.Length
            ? Frequencies.Select((frequency, index) => new ThxAudioBand(frequency, gains[index])).ToArray()
            : [];

    private static bool ValidGains(IReadOnlyList<double> gains) =>
        gains.All(value => double.IsFinite(value) && value is >= -12 and <= 12);

    private static int ClampPercent(int value) => Math.Clamp(value, 0, 100);

    private static int VoiceGatePercent(float value) =>
        Math.Clamp((int)Math.Round((value + 70f) * 100f / 50f), 0, 100);

    private static float VoiceGateRaw(int percent) =>
        -70f + percent / 100f * 50f;

    private static int SidetonePercent(int raw)
    {
        if (raw <= SidetoneMinimum)
        {
            return 0;
        }
        return Math.Clamp(
            (int)Math.Round(
                (raw - SidetoneMinimum) * 100d / (SidetoneMaximum - SidetoneMinimum),
                MidpointRounding.AwayFromZero),
            0,
            100);
    }

    private static T? TryRead<T>(Func<T> read)
    {
        try
        {
            return read();
        }
        catch (Exception exception) when (
            exception is InvalidDataException or InvalidOperationException or JsonException or
                EntryPointNotFoundException)
        {
            return default;
        }
    }

    private static bool TryParseProductId(string? value, out ushort productId) =>
        ushort.TryParse(value, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out productId);

    private static ThxAudioHelperResponse Fail(string error) => new(
        ThxAudioHelperProtocol.Version,
        false,
        null,
        error);
}
