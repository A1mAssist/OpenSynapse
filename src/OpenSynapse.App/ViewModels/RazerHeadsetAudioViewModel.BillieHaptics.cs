using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.App.ViewModels;

public sealed partial class RazerHeadsetAudioViewModel
{
    private async Task SaveBillieHapticsAsync(CancellationToken cancellationToken)
    {
        var enabled = HapticsEnabled;
        var strength = (ushort)Math.Round(HapticsStrength);
        RazerHapticsControlState previous = default;
        if (!await RunValkyrieWriteAsync(async (service, token) =>
        {
            previous = await service.ReadHapticsAsync(token);
            await service.SetHapticsAsync(enabled, strength, token);
        }, cancellationToken)) return;

        await SaveHeadsetSettingAsync(
            settings =>
            {
                settings.HapticsEnabled = enabled;
                settings.HapticsStrength = strength;
            },
            settings =>
            {
                settings.HapticsEnabled = previous.Enabled;
                settings.HapticsStrength = previous.Strength;
            },
            () =>
            {
                HapticsEnabled = previous.Enabled;
                HapticsStrength = previous.Strength;
            },
            async token =>
            {
                await using var service = OpenValkyrieService();
                await service.SetHapticsAsync(previous.Enabled, previous.Strength, token);
            },
            cancellationToken);
    }
}
