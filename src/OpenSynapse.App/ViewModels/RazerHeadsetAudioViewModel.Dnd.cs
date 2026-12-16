namespace OpenSynapse.App.ViewModels;

public sealed partial class RazerHeadsetAudioViewModel
{
    /// <summary>DND write for the MXIC dialects, saved once like every other single setting.</summary>
    private async Task WriteMxicDndAsync(CancellationToken cancellationToken)
    {
        var previous = ConfirmedAudioValue(HeadsetAudioSetting.Advanced,
            (Dnd, AutoPause, GestureControl, Dolby, NightMode, VoicePrompts)).Dnd;
        if (!await RunMxicWriteAsync(
                (service, token) => service.SetAudioDndAsync(Dnd, token), cancellationToken))
        {
            Dnd = previous;
            return;
        }

        ConfirmAudioSetting(HeadsetAudioSetting.Advanced,
            (Dnd, AutoPause, GestureControl, Dolby, NightMode, VoicePrompts));
        await SaveHeadsetSettingAsync(
            settings => settings.Dnd = Dnd,
            settings => settings.Dnd = previous,
            () =>
            {
                Dnd = previous;
                ConfirmAudioSetting(HeadsetAudioSetting.Advanced,
                    (Dnd, AutoPause, GestureControl, Dolby, NightMode, VoicePrompts));
            },
            token => RestoreMxicDndAsync(previous, token),
            cancellationToken);
    }

    private async Task RestoreMxicDndAsync(bool enabled, CancellationToken cancellationToken)
    {
        await using var service = OpenMxicService();
        await service.SetAudioDndAsync(enabled, cancellationToken);
    }
}
