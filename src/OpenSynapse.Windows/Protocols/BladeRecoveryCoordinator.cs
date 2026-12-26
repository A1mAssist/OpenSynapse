using OpenSynapse.Windows.Devices;

namespace OpenSynapse.Windows.Protocols;

public static class BladeRecoveryCoordinator
{
    public static async Task RecoverAsync(
        BladeRecoveryMarker marker,
        IReadOnlyList<BladeRecoverySyntheticKey> keys) =>
        await RecoverAsync(marker, keys,
            (path, hooks) =>
            {
                if (marker.LegacyMouseMappings.Length != 0)
                    new RazerLegacyMouseMappingControl(BladeRecoveryProtocol.GetLegacyKeypadIdentity(marker))
                        .Restore(marker.LegacyMouseMappings,
                            RazerLegacyMouseMappingProtocol.ForProduct(BladeRecoveryProtocol.GetLegacyKeypadIdentity(marker).ProductId)
                                .DecodeOwnedMappings(marker.LegacyMouseOwnedMappings),
                            hardwareSnapshot: marker.LegacyMouseHardwareMappings);
                else if (marker.LegacyKeypadIdentity != 0)
                    new RazerLegacyKeypadControl(BladeRecoveryProtocol.GetLegacyKeypadIdentity(marker)).Restore();
                else BladeRecoveryFilterRestorer.DisableAndClear(
                    path, hooks, BladeRecoveryProtocol.ParseMouseHooks(marker.MouseHooks));
            },
            path => BladeRecoveryDeviceRestorer.RestoreNormalModeAsync(new RazerFeatureTransport(), path),
            values => BladeRecoveryDeviceRestorer.ReleaseSyntheticKeys(values,
                marker.LegacyKeypadIdentity != 0 || BladeRecoveryProtocol.IsAnalogKeyboard(marker)
                    ? null : marker.FilterDevicePath)).ConfigureAwait(false);

    internal static async Task RecoverAsync(
        BladeRecoveryMarker marker,
        IReadOnlyList<BladeRecoverySyntheticKey> keys,
        Action<string, IReadOnlyList<(ushort ScanCode, ushort Flag)>> restoreFilter,
        Func<string, Task> restoreNormalMode,
        Action<IReadOnlyList<BladeRecoverySyntheticKey>> releaseKeys)
    {
        ArgumentNullException.ThrowIfNull(marker);
        ArgumentNullException.ThrowIfNull(keys);
        ArgumentNullException.ThrowIfNull(restoreFilter);
        ArgumentNullException.ThrowIfNull(restoreNormalMode);
        ArgumentNullException.ThrowIfNull(releaseKeys);
        var hooks = marker.Hooks.Length == 0
            ? []
            : BladeRecoveryProtocol.ParseHooks(marker.Hooks);
        var errors = new List<Exception>();
        if (!BladeRecoveryProtocol.IsAnalogKeyboard(marker))
            try { restoreFilter(marker.FilterDevicePath, hooks); } catch (Exception exception) { errors.Add(exception); }
        if (marker.RestoreDeviceMode)
        {
            try { await restoreNormalMode(marker.DevicePath).ConfigureAwait(false); } catch (Exception exception) { errors.Add(exception); }
        }
        try { releaseKeys(keys); } catch (Exception exception) { errors.Add(exception); }
        if (errors.Count != 0) throw new AggregateException("Blade recovery was incomplete.", errors);
    }
}
