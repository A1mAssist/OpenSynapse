using OpenSynapse.Core.Profiles;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.Windows.Devices;

public sealed partial class RazerHidProfileApplier
{
    private async Task ApplyDynamicSensitivityAsync(
        MouseDynamicSensitivityProfile profile,
        RazerHidDeviceConnection connection,
        List<ProfileSettingApplyResult> results,
        CancellationToken cancellationToken)
    {
        var desired = new RazerHidDynamicSensitivity(profile.Enabled, profile.Mode, profile.CustomCurve?.ToArray());
        RazerHidDynamicSensitivity? previous = null;
        await ApplySettingAsync(
            results, "mouse.dynamic-sensitivity", connection,
            RazerHidBackendCapability.DynamicSensitivityRead,
            RazerHidBackendCapability.DynamicSensitivityWrite,
            async token => previous = await _service.GetDynamicSensitivityAsync(connection, token),
            async (value, token) =>
            {
                // Off must remain available even when the device's custom curve cannot be read.
                if (value.Enabled && (previous is null ||
                    value.Mode == 3 && previous is { Enabled: true, Mode: 3, CustomCurve: null }))
                    throw new InvalidOperationException("Dynamic sensitivity could not be backed up before applying the profile.");
                try
                {
                    await _service.SetDynamicSensitivityAsync(connection, value, token);
                }
                catch (Exception failure)
                {
                    if (previous is not null)
                    {
                        try
                        {
                            if (!previous.Enabled || value is { Enabled: true, Mode: 3 })
                                await _service.SetDynamicSensitivityAsync(connection, previous, CancellationToken.None);
                            else
                                await _service.RestoreDynamicSensitivityAsync(connection, previous, value, CancellationToken.None);
                        }
                        catch (Exception rollbackFailure)
                        {
                            throw new AggregateException("Dynamic sensitivity apply and rollback both failed.", failure, rollbackFailure);
                        }
                    }
                    throw;
                }
            },
            desired, (actual, expected) => RazerDynamicSensitivityProtocol.SameDynamicSensitivity(expected, actual),
            cancellationToken, writeConfirms: true);
    }
}
