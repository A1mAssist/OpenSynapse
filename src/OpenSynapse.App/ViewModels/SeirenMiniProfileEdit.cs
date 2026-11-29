using OpenSynapse.Core.Audio;
using OpenSynapse.Core.Profiles;

namespace OpenSynapse.App.ViewModels;

internal static class SeirenMiniProfileEdit
{
    internal static SeirenMiniAudioChange? MicrophoneChange(SeirenMiniAudioState confirmed, int volume, bool muted)
    {
        var change = new SeirenMiniAudioChange(
            volume == confirmed.VolumePercent ? null : volume,
            muted == confirmed.Muted ? null : muted);
        return change.VolumePercent is null && change.Muted is null ? null : change;
    }

    internal static async Task<SeirenMiniAudioStatus> ApplyAsync(
        ISeirenMiniAudioController controller, SeirenMiniAudioChange change,
        ProfileDocument? document, Func<CancellationToken, Task<bool>>? save,
        string deviceKey, Func<bool> isCurrent, CancellationToken token)
    {
        change.Validate();
        var profileName = document?.ActiveProfileName;
        bool IsCurrent() => isCurrent() && document?.ActiveProfileName == profileName;
        var before = await controller.ReadAsync(token);
        if (!before.Success) return before;
        if (!IsCurrent()) return new(before.State, "SettingAutoApplyCancelled");
        var previous = before.State!;
        var failure = "SeirenMiniUnavailable";
        try
        {
            var result = await controller.ApplyAsync(change, token);
            if (!result.Success) return result;
            failure = "RazerHidSettingProfileSaveFailed";
            if (!IsCurrent()) failure = "SettingAutoApplyCancelled";
            else if (await HeadsetProfilePersistence.SaveAsync(document, save, deviceKey, settings =>
                {
                    if (change.VolumePercent is not null) settings.MicrophoneVolumePercent = result.State!.VolumePercent;
                    if (change.Muted is not null) settings.MicrophoneMute = result.State!.Muted;
                    if (change.SampleRate is not null) settings.MicrophoneSampleRate = result.State!.SampleRate;
                }, token))
                return result;
        }
        catch (OperationCanceledException) { failure = "SettingAutoApplyCancelled"; }
        catch (Exception exception) when (exception is IOException or InvalidOperationException or UnauthorizedAccessException)
        { }

        // The helper may have been killed during a write. Recover with a fresh request, even on cancellation.
        try
        {
            var restored = await controller.ApplyAsync(new(
                change.VolumePercent is null ? null : previous.VolumePercent,
                change.Muted is null ? null : previous.Muted,
                change.SampleRate is null ? null : previous.SampleRate), CancellationToken.None);
            if (restored.Success) return new(restored.State, failure);
        }
        catch (Exception exception) when (exception is IOException or InvalidOperationException or OperationCanceledException or UnauthorizedAccessException)
        { }
        return new(null, "SeirenMiniRollbackFailed");
    }
}
