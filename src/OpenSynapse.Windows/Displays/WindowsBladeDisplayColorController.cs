using OpenSynapse.Core.Displays;

namespace OpenSynapse.Windows.Displays;

internal sealed class WindowsBladeDisplayColorController
{
    private readonly WindowsDisplayColorProfiles _icc;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly Func<string, int?, CancellationToken, Task<PortraitColorResult>> _runPortrait;
    private readonly Func<IReadOnlyDictionary<string, byte[]>> _readFirmware;
    private readonly Func<string[]> _missingData;
    private readonly Func<bool> _hasComponent;
    private readonly Func<string, CancellationToken, Task> _restoreData;
    private readonly Func<CancellationToken, Task> _install;

    internal WindowsBladeDisplayColorController(WindowsInternalDisplayController display) : this(new WindowsDisplayColorProfiles(display)) { }

    internal WindowsBladeDisplayColorController(WindowsDisplayColorProfiles icc,
        Func<string, int?, CancellationToken, Task<PortraitColorResult>>? runPortrait = null,
        Func<IReadOnlyDictionary<string, byte[]>>? readFirmware = null,
        Func<string[]>? missingData = null, Func<bool>? hasComponent = null,
        Func<string, CancellationToken, Task>? restoreData = null, Func<CancellationToken, Task>? install = null)
    {
        _icc = icc;
        _runPortrait = runPortrait ?? BladeDisplayColorHelper.RunAsync;
        _readFirmware = readFirmware ?? BladeFactoryCalibration.ReadFirmware;
        _missingData = missingData ?? (() => BladeFactoryCalibration.MissingFiles(BladeFactoryCalibration.DirectoryPath));
        _hasComponent = hasComponent ?? (() => BladeColorComponent.FindLibrary() is not null);
        _restoreData = restoreData ?? BladeDisplayColorHelper.RestoreAsync;
        _install = install ?? BladeColorComponent.InstallAsync;
    }

    internal static bool UsesFactoryEngine(int productId) => productId is
        0x02B6 or 0x02B7 or 0x02B8 or 0x02C5 or 0x02C6 or 0x02C7 or 0x02E0 or 0x02E1;

    internal async Task<BladeDisplayColorSnapshot> ReadAsync(bool factoryModel, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try { return await ReadCoreAsync(factoryModel, cancellationToken).ConfigureAwait(false); }
        finally { _gate.Release(); }
    }

    private async Task<BladeDisplayColorSnapshot> ReadCoreAsync(bool factoryModel, CancellationToken cancellationToken,
        int? mode = null, string? expectedKey = null)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var key = expectedKey ?? _icc.ResolveDeviceKey();
        _icc.RequireCurrent(key);
        var hdr = _icc.IsHdrEnabled(key);
        var missing = _missingData();
        var component = _hasComponent();
        var canRestore = false;
        string? firmwareError = null;
        try
        {
            _ = _readFirmware();
            canRestore = true;
        }
        catch (Exception exception) when (BladeDisplayColorHelper.IsExpected(exception))
        {
            firmwareError = exception.Message;
        }
        var factory = factoryModel || canRestore || missing.Length == 0;
        PortraitColorResult? portrait = null;
        if (hdr) portrait = new(BladeDisplayColorState.HdrEnabled, []);
        else if (factory && component && missing.Length == 0)
        {
            try
            {
                // Even a read starts CTR; preserve the selection across generation, Stop and helper exit.
                portrait = mode is null
                    ? await _icc.PreserveSelectionAsync(key, () => _runPortrait(key, null, cancellationToken)).ConfigureAwait(false)
                    : await _runPortrait(key, mode, cancellationToken).ConfigureAwait(false);
                if (mode is not null && (portrait.State != BladeDisplayColorState.Ready ||
                    portrait.CurrentProfileId != $"portrait:{mode}"))
                    throw new IOException(portrait.Error ?? "Portrait did not confirm the selected factory mode.");
            }
            catch (Exception exception) when (BladeDisplayColorHelper.IsExpected(exception))
            {
                portrait = new(BladeDisplayColorState.Failed, [], Error: exception.Message);
            }
        }
        var (icc, currentIcc) = _icc.Read(key);
        var state = portrait?.State ?? (factory
            ? missing.Length != 0 ? BladeDisplayColorState.CalibrationMissing : BladeDisplayColorState.ComponentMissing
            : icc.Count > 0 ? BladeDisplayColorState.IccOnly : BladeDisplayColorState.NoProfiles);
        // A factory file alone does not apply the panel calibration; expose only CTR-supported modes.
        var profiles = (portrait?.Profiles ?? []).Concat(icc.Where(profile =>
            !PortraitDisplayColor.IsFactoryProfileFile(profile.FileName))).ToArray();
        var current = currentIcc is null ? portrait?.CurrentProfileId :
            profiles.FirstOrDefault(profile => profile.IsFactory &&
                string.Equals(profile.FileName, currentIcc[4..], StringComparison.OrdinalIgnoreCase))?.Id ?? currentIcc;
        var error = portrait?.Error;
        if (state == BladeDisplayColorState.CalibrationMissing)
            error = string.Join(Environment.NewLine, missing) + Environment.NewLine +
                (canRestore ? "" : firmwareError + " Obtain this machine's original calibration from https://mysupport.razer.com/.");
        _icc.RequireCurrent(key);
        return new(key, profiles, current, state, !hdr && missing.Length != 0 && canRestore,
            factory && (!component || state == BladeDisplayColorState.Failed), error);
    }

    internal async Task<BladeDisplayColorSnapshot> ApplyAsync(
        string key, string profileId, bool factoryModel, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            _icc.RequireCurrent(key);
            if (_icc.IsHdrEnabled(key))
                throw new InvalidOperationException("Turn off HDR in Windows before changing SDR color profiles.");
            if (profileId.StartsWith("icc:", StringComparison.Ordinal) && PortraitDisplayColor.IsFactoryProfileFile(profileId[4..]))
                throw new InvalidOperationException("Portrait profiles require the factory color engine and this machine's calibration.");
            var before = await ReadCoreAsync(factoryModel, cancellationToken, expectedKey: key).ConfigureAwait(false);
            _icc.RequireCurrent(key);
            if (before.State == BladeDisplayColorState.Failed)
                throw new IOException(before.Error ?? "The color engine could not be read. Refresh before applying.");
            var selected = before.Profiles.FirstOrDefault(profile => profile.Id == profileId)
                ?? throw new InvalidOperationException("Refresh and select a color profile available on this internal panel.");
            var restore = _icc.CaptureRollback(key);
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                BladeDisplayColorSnapshot after;
                if (selected.IsFactory)
                {
                    // Cancellation cannot abandon a dispatched color writer.
                    after = await ReadCoreAsync(factoryModel, CancellationToken.None,
                        int.Parse(profileId.AsSpan(9), System.Globalization.CultureInfo.InvariantCulture), key).ConfigureAwait(false);
                    if (after.State != BladeDisplayColorState.Ready)
                        throw new IOException(after.Error ?? "Portrait could not confirm the selected color mode.");
                }
                else
                {
                    _icc.Apply(key, profileId);
                    after = await ReadCoreAsync(factoryModel, CancellationToken.None, expectedKey: key).ConfigureAwait(false);
                }
                _icc.RequireCurrent(key);
                if (after.DisplayKey != key || !string.Equals(after.CurrentProfileId, profileId, StringComparison.OrdinalIgnoreCase) ||
                    !string.Equals(_icc.Read(key).Current, "icc:" + selected.FileName, StringComparison.OrdinalIgnoreCase))
                    throw new IOException("The internal panel did not confirm the selected color mode and SDR default.");
                return after;
            }
            catch (Exception failure) when (failure is not OutOfMemoryException)
            {
                WindowsDisplayColorProfiles.RestoreAfterFailure(restore, failure);
                throw;
            }
        }
        finally { _gate.Release(); }
    }

    internal async Task InstallComponentAsync(CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try { await _install(cancellationToken).ConfigureAwait(false); }
        finally { _gate.Release(); }
    }

    internal async Task RestoreCalibrationAsync(string key, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            _icc.RequireCurrent(key);
            if (_icc.IsHdrEnabled(key))
                throw new InvalidOperationException("Turn off HDR in Windows before restoring SDR color modes.");
            await _restoreData(key, cancellationToken).ConfigureAwait(false);
            _icc.RequireCurrent(key);
            var missing = _missingData();
            if (missing.Length != 0) throw new IOException("Factory calibration is incomplete: " + string.Join(", ", missing));
        }
        finally { _gate.Release(); }
    }
}
