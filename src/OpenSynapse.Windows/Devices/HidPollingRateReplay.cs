using OpenSynapse.Core.Devices;
using OpenSynapse.Core.Profiles;

namespace OpenSynapse.Windows.Devices;

internal static class HidPollingRateReplay
{
    internal static async Task<ProfileSettingApplyResult> ApplyAsync(
        RazerHidDeviceService service, RazerHidDeviceConnection connection, int hertz, CancellationToken token)
    {
        var category = connection.Definition.Category == DeviceCategory.Keyboard ? "keyboard" : "mouse";
        var key = $"{category}.polling-rate";
        if (!connection.EffectivePollingRates.Contains(hertz))
            return new(key, ProfileSettingApplyStatus.Skipped,
                $"Polling rate {hertz} Hz is not supported by this {category} connection.");
        if (!connection.EffectiveCapabilities.Contains(RazerHidBackendCapability.PollingRateWrite))
            return new(key, ProfileSettingApplyStatus.Skipped, "Device does not support PollingRateWrite.");

        if (connection.EffectiveCapabilities.Contains(RazerHidBackendCapability.PollingRateRead))
        {
            try
            {
                if (await service.GetPollingRateAsync(connection, token).ConfigureAwait(false) == hertz)
                    return new(key, ProfileSettingApplyStatus.Applied) { Changed = false };
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
            catch
            {
                // A failed read does not disprove the declared write capability.
            }
        }

        try
        {
            // The setter already verifies the write and preserves keyboard rollback.
            var actual = await service.SetPollingRateAsync(connection, hertz, token).ConfigureAwait(false);
            return actual is null ? new(key, ProfileSettingApplyStatus.AppliedUnverified) :
                actual == hertz ? new(key, ProfileSettingApplyStatus.Applied) :
                new(key, ProfileSettingApplyStatus.Failed, $"Polling read-back was {actual} Hz, expected {hertz} Hz.");
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch (Exception exception) { return new(key, ProfileSettingApplyStatus.Failed, exception.Message); }
    }
}
