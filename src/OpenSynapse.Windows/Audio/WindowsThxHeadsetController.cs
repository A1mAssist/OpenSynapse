using System.Collections.Concurrent;
using OpenSynapse.Core.Audio;

namespace OpenSynapse.Windows.Audio;

/// <summary>
/// THX controls for a protocol-25 headset. The native DLL stays in the helper
/// process, and the V3/V4 split is carried by NativeVersionName.
/// </summary>
public sealed class WindowsThxHeadsetController : IThxAudioController, IAsyncDisposable
{
    // The vendor native client is process-affine per audio endpoint. Profile
    // replay, probes and the page must share one helper so calls stay serialized.
    private static readonly ConcurrentDictionary<string, ThxHelperProcess> SharedHelpers =
        new(StringComparer.OrdinalIgnoreCase);
    private readonly ushort _productId;
    private readonly string? _containerId;
    private readonly ThxHelperProcess _helper;

    public WindowsThxHeadsetController(ushort productId, string? containerId)
    {
        _productId = productId;
        _containerId = containerId;
        _helper = SharedHelpers.GetOrAdd(
            $"{productId:X4}:{containerId ?? string.Empty}",
            static _ => new ThxHelperProcess());
    }

    public static bool IsSupported(ushort productId) => ThxHeadsetAdmission.IsSupported(productId);

    public Task<ThxAudioStatus> ReadAsync(
        ThxAudioEndpoint endpoint,
        CancellationToken cancellationToken = default) =>
        SendAsync("read", endpoint, cancellationToken);

    /// <summary>
    /// Proves a pending-reboot install without clearing the marker first. The
    /// caller clears it only when this returns a native state.
    /// </summary>
    internal Task<ThxAudioStatus> ProbeAsync(
        ThxAudioEndpoint endpoint,
        CancellationToken cancellationToken = default) =>
        SendAsync("read", endpoint, cancellationToken, requireAdmission: false);

    internal Task ResetEndpointAsync() => _helper.ResetAsync();

    public async Task<ThxAudioStatus> SetSpatialAsync(
        ThxAudioEndpoint endpoint,
        bool enabled,
        CancellationToken cancellationToken = default)
    {
        var status = await SendAsync("setSpatial", endpoint, cancellationToken, enabled: enabled).ConfigureAwait(false);
        return VerifySpatial(status, enabled);
    }

    internal static ThxAudioStatus VerifySpatial(ThxAudioStatus status, bool enabled) =>
        status.IsAvailable && (status.Availability == ThxAudioAvailability.AvailableReadOnly ||
            status.State is not { CanEdit: true } state || state.SpatialEnabled != enabled)
            ? status with { Availability = ThxAudioAvailability.OperationRejected, Error = "ThxOperationRejected:setSpatial" }
            : status;

    public Task<ThxAudioStatus> SetEqualizerAsync(
        ThxAudioEndpoint endpoint,
        bool enabled,
        CancellationToken cancellationToken = default) =>
        SendAsync("setEqualizer", endpoint, cancellationToken, enabled: enabled);

    public Task<ThxAudioStatus> SelectPresetAsync(
        ThxAudioEndpoint endpoint,
        string presetId,
        IReadOnlyList<double> gainsDb,
        CancellationToken cancellationToken = default) =>
        SendAsync(
            "selectPreset",
            endpoint,
            cancellationToken,
            presetId: presetId,
            gainsDb: gainsDb.ToArray());

    /// <summary>
    /// Selects a factory preset without replacing its curve with the gains that
    /// were on screen for the previous preset.
    /// </summary>
    public Task<ThxAudioStatus> SelectPresetOnlyAsync(
        ThxAudioEndpoint endpoint,
        string presetId,
        CancellationToken cancellationToken = default) =>
        SendAsync("selectPreset", endpoint, cancellationToken, presetId: presetId);

    public Task<ThxAudioStatus> SetGainsAsync(
        ThxAudioEndpoint endpoint,
        IReadOnlyList<double> gainsDb,
        CancellationToken cancellationToken = default) =>
        SendAsync("setGains", endpoint, cancellationToken, gainsDb: gainsDb.ToArray());

    public Task<ThxAudioStatus> SetCaptureGainsAsync(
        ThxAudioEndpoint endpoint,
        IReadOnlyList<double> gainsDb,
        CancellationToken cancellationToken = default) =>
        SendAsync("setCaptureGains", endpoint, cancellationToken, gainsDb: gainsDb.ToArray());

    public async Task<ThxAudioStatus> SetEnhancementAsync(
        ThxAudioEndpoint endpoint,
        ThxAudioEnhancementKind kind,
        bool enabled,
        int? levelPercent,
        CancellationToken cancellationToken = default)
    {
        var status = await SendAsync(
            "setEnhancement",
            endpoint,
            cancellationToken,
            enabled: enabled,
            enhancement: kind switch
            {
                ThxAudioEnhancementKind.VoiceClarity => "voiceClarity",
                ThxAudioEnhancementKind.SoundNormalization => "soundNormalization",
                ThxAudioEnhancementKind.Sidetone => "sidetone",
                ThxAudioEnhancementKind.BassBoost => "bassBoost",
                ThxAudioEnhancementKind.CaptureNormalization => "captureNormalization",
                ThxAudioEnhancementKind.CaptureVocalClarity => "captureVocalClarity",
                ThxAudioEnhancementKind.CaptureNoiseReduction => "captureNoiseReduction",
                ThxAudioEnhancementKind.CaptureVoiceGate => "captureVoiceGate",
                _ => throw new ArgumentOutOfRangeException(nameof(kind)),
            },
            levelPercent: levelPercent).ConfigureAwait(false);
        return VerifyRenderEnhancement(status, kind, enabled, levelPercent);
    }

    internal static ThxAudioStatus VerifyRenderEnhancement(
        ThxAudioStatus status, ThxAudioEnhancementKind kind, bool enabled, int? levelPercent)
    {
        if (!status.IsAvailable) return status;
        ThxAudioEnhancement? actual;
        switch (kind)
        {
            case ThxAudioEnhancementKind.SoundNormalization: actual = status.State?.SoundNormalization; break;
            case ThxAudioEnhancementKind.VoiceClarity: actual = status.State?.VoiceClarity; break;
            case ThxAudioEnhancementKind.BassBoost: actual = status.State?.BassBoost; break;
            case ThxAudioEnhancementKind.Sidetone: actual = status.State?.Sidetone; break;
            case ThxAudioEnhancementKind.CaptureNormalization: actual = status.State?.CaptureNormalization; break;
            case ThxAudioEnhancementKind.CaptureVocalClarity: actual = status.State?.CaptureVocalClarity; break;
            case ThxAudioEnhancementKind.CaptureNoiseReduction: actual = status.State?.CaptureNoiseReduction; break;
            case ThxAudioEnhancementKind.CaptureVoiceGate: actual = status.State?.CaptureVoiceGate; break;
            default: return status;
        }
        // THX retains the previous level when disabling an effect.
        return status.Availability == ThxAudioAvailability.Available && status.State is { CanEdit: true } &&
            actual?.Enabled == enabled && (!enabled || levelPercent is null || actual.LevelPercent == levelPercent)
            ? status
            : status with { Availability = ThxAudioAvailability.OperationRejected, Error = $"ThxOperationRejected:setEnhancement:{kind}" };
    }

    public bool CanInstallComponents =>
        ThxHeadsetAdmission.GetProfile(_productId)?.InstallerPage > 0;

    public async Task<ThxAudioStatus> InstallComponentsAsync(
        ThxAudioEndpoint endpoint,
        CancellationToken cancellationToken = default)
    {
        await _helper.ResetAsync().ConfigureAwait(false);
        var installed = await ThxHeadsetAdmission.InstallComponentsAsync(
            _productId,
            cancellationToken).ConfigureAwait(false);
        if (installed.Availability != ThxHeadsetAvailability.Available)
        {
            return new ThxAudioStatus(
                ThxAudioAvailability.ComponentsUnavailable,
                installed.ErrorCode,
                null,
                installed.RebootRequired);
        }
        return await ReadAsync(endpoint, cancellationToken).ConfigureAwait(false);
    }

    public async Task<ThxAudioStatus> InstallNativeComponentAsync(
        ThxAudioEndpoint endpoint,
        CancellationToken cancellationToken = default)
    {
        var status = ThxHeadsetAdmission.Check(_productId);
        if (status.Availability == ThxHeadsetAvailability.UnsupportedDevice ||
            (status.Availability == ThxHeadsetAvailability.ServiceMissing &&
             !ThxAudioAdmission.HasService(ThxHeadsetAdmission.ServiceName)))
        {
            return new ThxAudioStatus(ThxAudioAvailability.ComponentsUnavailable, status.ErrorCode, null);
        }
        if (status.Availability == ThxHeadsetAvailability.Available)
        {
            return await ReadAsync(endpoint, cancellationToken).ConfigureAwait(false);
        }

        var installed = await ThxHeadsetAdmission.InstallNativeComponentAsync(
            _productId,
            cancellationToken).ConfigureAwait(false);
        if (installed.Availability != ThxHeadsetAvailability.Available)
        {
            return new ThxAudioStatus(
                ThxAudioAvailability.ComponentsUnavailable,
                installed.ErrorCode,
                null,
                installed.RebootRequired);
        }
        return await ReadAsync(endpoint, cancellationToken).ConfigureAwait(false);
    }

    // The shared helper stops itself after its idle timeout; a temporary
    // controller must not kill a helper another controller is still using.
    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    private async Task<ThxAudioStatus> SendAsync(
        string operation,
        ThxAudioEndpoint endpoint,
        CancellationToken cancellationToken,
        bool? enabled = null,
        string? presetId = null,
        double[]? gainsDb = null,
        string? enhancement = null,
        int? levelPercent = null,
        bool requireAdmission = true)
    {
        if (requireAdmission)
        {
            var admission = await ThxHeadsetAdmission
                .CheckAsync(_productId, cancellationToken)
                .ConfigureAwait(false);
            if (admission.Availability != ThxHeadsetAvailability.Available)
            {
                return new ThxAudioStatus(
                    ThxAudioAvailability.ComponentsUnavailable,
                    admission.ErrorCode,
                    null);
            }
        }

        var profile = ThxHeadsetAdmission.GetProfile(_productId)
            ?? throw new InvalidOperationException("The THX headset profile disappeared.");
        if (profile.NativeVersion == ThxNativeVersion.V3 &&
            string.IsNullOrWhiteSpace(_containerId))
        {
            return new ThxAudioStatus(
                ThxAudioAvailability.ComponentsUnavailable,
                "ThxContainerMissing",
                null);
        }

        var request = new ThxAudioHelperRequest(
            ThxAudioHelperProtocol.Version,
            operation,
            endpoint == ThxAudioEndpoint.Speakers ? "speakers" : "headphones",
            enabled,
            presetId,
            gainsDb,
            enhancement,
            levelPercent,
            profile.NativeVersionName,
            _productId.ToString("X4"),
            _containerId);
        return await _helper.SendAsync(request, cancellationToken).ConfigureAwait(false);
    }
}
