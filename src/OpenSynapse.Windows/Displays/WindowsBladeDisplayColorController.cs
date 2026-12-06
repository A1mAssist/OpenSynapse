using OpenSynapse.Core.Displays;

namespace OpenSynapse.Windows.Displays;

internal sealed class WindowsBladeDisplayColorController(WindowsInternalDisplayController display)
{
    private readonly WindowsDisplayColorProfiles _icc = new(display);
    private readonly SemaphoreSlim _gate = new(1, 1);

    internal static bool UsesFactoryEngine(int productId) => productId is
        0x02B6 or 0x02B7 or 0x02B8 or 0x02C5 or 0x02C6 or 0x02C7 or 0x02E0 or 0x02E1;

    internal async Task<BladeDisplayColorSnapshot> ReadAsync(bool factoryModel, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try { return await ReadCoreAsync(factoryModel, cancellationToken).ConfigureAwait(false); }
        finally { _gate.Release(); }
    }

    private async Task<BladeDisplayColorSnapshot> ReadCoreAsync(bool factoryModel, CancellationToken cancellationToken, int? mode = null)
    {
        var deviceKey = _icc.ResolveDeviceKey();
        var hdr = _icc.IsHdrEnabled();
        var canRestore = false;
        string? firmwareError = null;
        try
        {
            _ = BladeFactoryCalibration.ReadFirmware();
            canRestore = true;
        }
        catch (Exception exception) when (BladeDisplayColorHelper.IsExpected(exception))
        {
            firmwareError = exception.Message;
        }
        var factory = factoryModel || canRestore || BladeFactoryCalibration.HasData;
        PortraitColorResult? portrait = null;
        if (hdr == true) portrait = new(BladeDisplayColorState.HdrEnabled, []);
        else if (factory && BladeColorComponent.FindLibrary() is not null && BladeFactoryCalibration.HasData)
        {
            try
            {
                portrait = await BladeDisplayColorHelper.RunAsync(deviceKey, mode, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception exception) when (BladeDisplayColorHelper.IsExpected(exception))
            {
                portrait = new(BladeDisplayColorState.Failed, [], Error: exception.Message);
            }
        }
        var (icc, currentIcc) = _icc.Read(deviceKey);
        if (_icc.ResolveDeviceKey() != deviceKey)
            throw new InvalidOperationException("The active internal panel changed while reading color profiles.");
        var state = portrait?.State ?? (factory
            ? !BladeFactoryCalibration.HasData ? BladeDisplayColorState.CalibrationMissing : BladeDisplayColorState.ComponentMissing
            : icc.Count > 0 ? BladeDisplayColorState.IccOnly : BladeDisplayColorState.NoProfiles);
        // A factory profile must go through CTR, which also applies the panel calibration.
        var profiles = (portrait?.Profiles ?? []).Concat(icc.Where(profile =>
            !PortraitDisplayColor.IsFactoryProfileFile(profile.FileName) &&
            !(portrait?.Profiles.Any(factoryProfile => string.Equals(factoryProfile.FileName, profile.FileName,
                StringComparison.OrdinalIgnoreCase)) ?? false))).ToArray();
        var current = currentIcc is null ? portrait?.CurrentProfileId :
            profiles.FirstOrDefault(profile => profile.IsFactory &&
                string.Equals(profile.FileName, currentIcc[4..], StringComparison.OrdinalIgnoreCase))?.Id ?? currentIcc;
        return new(deviceKey, profiles, current, state, canRestore,
            factory && (BladeColorComponent.FindLibrary() is null || state == BladeDisplayColorState.Failed),
            portrait?.Error ?? (state == BladeDisplayColorState.CalibrationMissing ? firmwareError : null));
    }

    internal async Task<BladeDisplayColorSnapshot> ApplyAsync(
        string deviceKey, string profileId, bool factoryModel, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_icc.ResolveDeviceKey() != deviceKey || _icc.IsHdrEnabled() == true)
                throw new InvalidOperationException("The panel or HDR state changed. Refresh its color profiles first.");
            if (profileId.StartsWith("icc:", StringComparison.Ordinal) && PortraitDisplayColor.IsFactoryProfileFile(profileId[4..]))
                throw new InvalidOperationException("Portrait profiles require the factory color engine and calibration.");
            var restore = _icc.CaptureRollback(deviceKey);
            var changed = false;
            try
            {
                BladeDisplayColorSnapshot after;
                if (profileId.StartsWith("portrait:", StringComparison.Ordinal))
                {
                    changed = true;
                    // Cancellation cannot abandon a dispatched color writer.
                    after = await ReadCoreAsync(factoryModel, CancellationToken.None, int.Parse(profileId.AsSpan(9))).ConfigureAwait(false);
                    if (after.State != BladeDisplayColorState.Ready)
                        throw new IOException(after.Error ?? "Portrait could not confirm the selected color profile.");
                }
                else
                {
                    _icc.Apply(deviceKey, profileId);
                    changed = true;
                    after = await ReadCoreAsync(factoryModel, CancellationToken.None).ConfigureAwait(false);
                }
                if (after.DisplayKey != deviceKey || !string.Equals(after.CurrentProfileId, profileId, StringComparison.OrdinalIgnoreCase))
                    throw new IOException("The internal panel did not confirm the requested color profile.");
                return after;
            }
            catch (Exception failure)
            {
                if (changed)
                {
                    try { restore(); }
                    catch (Exception rollback) when (BladeDisplayColorHelper.IsExpected(rollback))
                    { throw new IOException("The color change failed; restoring the previous ICC profile also failed.", new AggregateException(failure, rollback)); }
                }
                throw;
            }
        }
        finally { _gate.Release(); }
    }

    internal async Task InstallComponentAsync(CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try { await BladeColorComponent.InstallAsync(cancellationToken).ConfigureAwait(false); }
        finally { _gate.Release(); }
    }

    internal async Task RestoreCalibrationAsync(CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try { await BladeDisplayColorHelper.RestoreAsync(cancellationToken).ConfigureAwait(false); }
        finally { _gate.Release(); }
    }
}
