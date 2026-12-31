using System.Security.Cryptography;
using System.Text.Json;
using OpenSynapse.Core.Audio;

namespace OpenSynapse.Windows.Audio;

public sealed class WindowsThxAudioController : IThxAudioController, IAsyncDisposable
{
    private static readonly HttpClient ComponentClient = new()
    {
        Timeout = TimeSpan.FromSeconds(60),
    };

    public static bool IsSupportedModel() => ThxAudioAdmission.IsSupportedHostModel();
    private readonly ThxHelperProcess _helper = new();

    public Task<ThxAudioStatus> ReadAsync(
        ThxAudioEndpoint endpoint,
        CancellationToken cancellationToken = default) =>
        SendAsync(new ThxAudioHelperRequest(
            ThxAudioHelperProtocol.Version,
            "read",
            EndpointName(endpoint)), cancellationToken);

    public Task<ThxAudioStatus> SetSpatialAsync(
        ThxAudioEndpoint endpoint,
        bool enabled,
        CancellationToken cancellationToken = default) =>
        SendAsync(new ThxAudioHelperRequest(
            ThxAudioHelperProtocol.Version,
            "setSpatial",
            EndpointName(endpoint),
            Enabled: enabled), cancellationToken);

    public Task<ThxAudioStatus> SetEqualizerAsync(
        ThxAudioEndpoint endpoint,
        bool enabled,
        CancellationToken cancellationToken = default) =>
        SendAsync(new ThxAudioHelperRequest(
            ThxAudioHelperProtocol.Version,
            "setEqualizer",
            EndpointName(endpoint),
            Enabled: enabled), cancellationToken);

    public Task<ThxAudioStatus> SelectPresetAsync(
        ThxAudioEndpoint endpoint,
        string presetId,
        IReadOnlyList<double> gainsDb,
        CancellationToken cancellationToken = default) =>
        SendAsync(new ThxAudioHelperRequest(
            ThxAudioHelperProtocol.Version,
            "selectPreset",
            EndpointName(endpoint),
            PresetId: presetId,
            GainsDb: gainsDb.ToArray()), cancellationToken);

    public Task<ThxAudioStatus> SetEnhancementAsync(
        ThxAudioEndpoint endpoint,
        ThxAudioEnhancementKind kind,
        bool enabled,
        int? levelPercent,
        CancellationToken cancellationToken = default) =>
        SendAsync(new ThxAudioHelperRequest(
            ThxAudioHelperProtocol.Version,
            "setEnhancement",
            EndpointName(endpoint),
            Enabled: enabled,
            Enhancement: kind switch
            {
                ThxAudioEnhancementKind.VoiceClarity => "voiceClarity",
                ThxAudioEnhancementKind.SoundNormalization => "soundNormalization",
                ThxAudioEnhancementKind.Sidetone => "sidetone",
                ThxAudioEnhancementKind.BassBoost => "bassBoost",
                ThxAudioEnhancementKind.CaptureNormalization => "captureNormalization",
                ThxAudioEnhancementKind.CaptureVocalClarity => "captureVocalClarity",
                ThxAudioEnhancementKind.CaptureNoiseReduction => "captureNoiseReduction",
                ThxAudioEnhancementKind.CaptureVoiceGate => "captureVoiceGate",
                _ => "voiceClarity",
            },
            LevelPercent: levelPercent), cancellationToken);

    public bool CanInstallComponents => ThxAudioAdmission.CanInstallService();

    public async Task<ThxAudioStatus> InstallComponentsAsync(
        ThxAudioEndpoint endpoint,
        CancellationToken cancellationToken = default)
    {
        var installed = await InstallFilesAsync(cancellationToken, null).ConfigureAwait(false);
        return installed.IsAvailable ? await ReadAsync(endpoint, cancellationToken).ConfigureAwait(false) : installed;
    }

    // The component picker shares installation with the audio page, but never opens an endpoint.
    internal static async Task<ThxAudioStatus> InstallFilesAsync(
        CancellationToken cancellationToken, IProgress<ThxInstallProgress>? progress)
    {
        var service = await ThxAudioAdmission.InstallServiceAsync(cancellationToken, progress)
            .ConfigureAwait(false);
        if (service.Error is not ("ThxNativeMissing" or "ThxRebootRequired" or "ThxServiceStopped"))
            return service;

        var native = await InstallNativeFileAsync(cancellationToken, progress).ConfigureAwait(false);
        var result = service.RebootRequired && (native.IsAvailable || native.Error is "ThxControllerActive" or "ThxServiceMissing")
            ? service : native;
        if (result.RebootRequired && ThxAudioAdmission.ResolveHostProfile() is { } profile)
            ThxComponentInstaller.AudioRestart.MarkPending(Convert.ToUInt16(profile.UsbProductId, 16));
        return result;
    }

    public async Task<ThxAudioStatus> InstallNativeComponentAsync(
        ThxAudioEndpoint endpoint,
        CancellationToken cancellationToken = default)
    {
        var installed = await InstallNativeFileAsync(cancellationToken).ConfigureAwait(false);
        return installed.IsAvailable ? await ReadAsync(endpoint, cancellationToken).ConfigureAwait(false) : installed;
    }

    private static async Task<ThxAudioStatus> InstallNativeFileAsync(CancellationToken cancellationToken,
        IProgress<ThxInstallProgress>? progress = null)
    {
        var admission = ThxAudioAdmission.Check();
        if (admission.Status.IsAvailable) return admission.Status;
        var awaitingReboot = admission.Status.Error == "ThxServiceMissing" &&
            ThxAudioAdmission.HasRegisteredHostService();
        if (admission.Status.Error is not (null or "ThxNativeMissing" or "ThxServiceMissing"))
        {
            return admission.Status;
        }
        if (admission.Status.Error == "ThxServiceMissing" &&
            !awaitingReboot)
        {
            return admission.Status;
        }

        var profile = ThxAudioAdmission.ResolveHostProfile();
        if (profile is null)
        {
            return new ThxAudioStatus(
                ThxAudioAvailability.UnsupportedModel,
                "ThxModelUnsupported",
                null);
        }
        var reboot = new ThxAudioStatus(ThxAudioAvailability.ComponentsUnavailable, "ThxRebootRequired", null, RebootRequired: true);
        if (awaitingReboot && ThxAudioAdmission.HasVerifiedNativeClient(profile)) return reboot;
        var destination = ThxAudioAdmission.NativeDllPath(profile);
        var directory = Path.GetDirectoryName(destination)
            ?? throw new InvalidOperationException("The THX component path has no directory.");
        var temporary = Path.Combine(
            directory,
            $"{profile.NativeDllName}.{Guid.NewGuid():N}.download");
        try
        {
            Directory.CreateDirectory(directory);
            using var response = await ComponentClient.GetAsync(
                profile.NativeDllUri,
                HttpCompletionOption.ResponseHeadersRead,
                cancellationToken).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            if (response.Content.Headers.ContentLength is { } declaredLength &&
                declaredLength != profile.NativeDllLength)
            {
                return DownloadFailure("ThxDownloadVerificationFailed");
            }

            await using (var source = await response.Content
                .ReadAsStreamAsync(cancellationToken).ConfigureAwait(false))
            await using (var target = new FileStream(
                temporary,
                FileMode.CreateNew,
                FileAccess.Write,
                FileShare.None,
                bufferSize: 81920,
                FileOptions.Asynchronous | FileOptions.SequentialScan))
            {
                await ThxComponentInstaller.CopyNativeAsync(source, target, profile.NativeDllLength, progress, cancellationToken)
                    .ConfigureAwait(false);
            }

            if (new FileInfo(temporary).Length != profile.NativeDllLength)
            {
                return DownloadFailure("ThxDownloadVerificationFailed");
            }

            using (var stream = new FileStream(
                temporary, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                if (!string.Equals(
                        Convert.ToHexString(SHA256.HashData(stream)),
                        profile.NativeDllSha256,
                        StringComparison.OrdinalIgnoreCase))
                {
                    return DownloadFailure("ThxDownloadVerificationFailed");
                }
            }

            progress?.Report(new(profile.NativeDllLength, profile.NativeDllLength, 0, Installing: true));
            cancellationToken.ThrowIfCancellationRequested();
            File.Move(temporary, destination, overwrite: true);
            if (awaitingReboot) return reboot;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return DownloadFailure("ThxDownloadFailed");
        }
        catch (HttpRequestException)
        {
            return DownloadFailure("ThxDownloadFailed");
        }
        catch (UnauthorizedAccessException)
        {
            return DownloadFailure("ThxDownloadWriteFailed");
        }
        catch (IOException)
        {
            return DownloadFailure("ThxDownloadFailed");
        }
        finally
        {
            try
            {
                File.Delete(temporary);
            }
            catch (Exception exception) when (
                exception is IOException or UnauthorizedAccessException)
            {
            }
        }

        return new ThxAudioStatus(ThxAudioAvailability.Available, null, null);
    }

    private static ThxAudioStatus DownloadFailure(string error) =>
        new(ThxAudioAvailability.ComponentsUnavailable, error, null);

    public ValueTask DisposeAsync() => _helper.DisposeAsync();

    private async Task<ThxAudioStatus> SendAsync(
        ThxAudioHelperRequest request,
        CancellationToken cancellationToken)
    {
        var admission = await ThxAudioAdmission.CheckAsync(cancellationToken).ConfigureAwait(false);
        if (admission.Profile is null || !admission.Status.IsAvailable)
        {
            return admission.Status;
        }

        return await _helper.SendAsync(request, cancellationToken).ConfigureAwait(false);
    }

    private static string EndpointName(ThxAudioEndpoint endpoint) =>
        endpoint == ThxAudioEndpoint.Speakers ? "speakers" : "headphones";
}
