namespace OpenSynapse.Core.Audio;

public enum ThxAudioEndpoint
{
    Speakers,
    Headphones,
}

public enum ThxAudioAvailability
{
    Disabled,
    UnsupportedModel,
    ComponentsUnavailable,
    ControllerActive,
    Available,
    AvailableReadOnly,
    OperationRejected,
}

public enum ThxAudioEnhancementKind
{
    VoiceClarity,
    SoundNormalization,
    Sidetone,
    BassBoost,
    CaptureNormalization,
    CaptureVocalClarity,
    CaptureNoiseReduction,
    CaptureVoiceGate,
}

public sealed record ThxAudioPreset(string Id, string Name)
{
    /// <summary>A missing vendor label must not render as a blank combo-box row.</summary>
    public string DisplayName => string.IsNullOrWhiteSpace(Name) ? Id : Name;
}

public sealed record ThxAudioBand(int FrequencyHertz, double GainDb);

public sealed record ThxAudioEnhancement(bool Enabled, int LevelPercent);

public sealed record ThxAudioState(
    ThxAudioEndpoint Endpoint,
    bool SpatialEnabled,
    bool EqualizerEnabled,
    string? SelectedPresetId,
    IReadOnlyList<ThxAudioPreset> Presets,
    IReadOnlyList<ThxAudioBand> EqualizerBands,
    IReadOnlyDictionary<string, IReadOnlyList<double>> FactoryCurves,
    ThxAudioEnhancement? SoundNormalization,
    ThxAudioEnhancement? VoiceClarity,
    bool CanEdit,
    ThxAudioEnhancement? Sidetone = null,
    ThxAudioEnhancement? BassBoost = null,
    ThxAudioEnhancement? CaptureNormalization = null,
    ThxAudioEnhancement? CaptureVocalClarity = null,
    ThxAudioEnhancement? CaptureNoiseReduction = null,
    ThxAudioEnhancement? CaptureVoiceGate = null,
    IReadOnlyList<ThxAudioBand>? CaptureEqualizerBands = null,
    bool? CaptureEqualizerEnabled = null);

public sealed record ThxAudioStatus(
    ThxAudioAvailability Availability,
    string? Error,
    ThxAudioState? State,
    bool RebootRequired = false)
{
    public bool IsAvailable => Availability is
        ThxAudioAvailability.Available or ThxAudioAvailability.AvailableReadOnly;
}

public interface IThxAudioController
{
    Task<ThxAudioStatus> ReadAsync(ThxAudioEndpoint endpoint, CancellationToken cancellationToken = default);

    Task<ThxAudioStatus> SetSpatialAsync(ThxAudioEndpoint endpoint, bool enabled, CancellationToken cancellationToken = default);

    Task<ThxAudioStatus> SetEqualizerAsync(ThxAudioEndpoint endpoint, bool enabled, CancellationToken cancellationToken = default);

    Task<ThxAudioStatus> SelectPresetAsync(
        ThxAudioEndpoint endpoint,
        string presetId,
        IReadOnlyList<double> gainsDb,
        CancellationToken cancellationToken = default);

    Task<ThxAudioStatus> SetEnhancementAsync(
        ThxAudioEndpoint endpoint,
        ThxAudioEnhancementKind kind,
        bool enabled,
        int? levelPercent,
        CancellationToken cancellationToken = default);

    Task<ThxAudioStatus> InstallNativeComponentAsync(
        ThxAudioEndpoint endpoint,
        CancellationToken cancellationToken = default);

    Task<ThxAudioStatus> InstallComponentsAsync(
        ThxAudioEndpoint endpoint,
        CancellationToken cancellationToken = default);

    bool CanInstallComponents { get; }
}
