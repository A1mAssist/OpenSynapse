using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.Windows.Devices;

public readonly record struct RazerMouseScrollState(RazerScrollTactileMode Mode, byte EnabledModes);

public sealed record RazerMouseScrollUpdate(
    RazerMouseScrollState State,
    IReadOnlyDictionary<byte, RazerMouseScrollState> Previous);

public sealed class RazerMouseScrollValueUpdate
{
    internal RazerMouseScrollValueUpdate(RazerProfiledScrollSetting setting, byte value, IReadOnlyDictionary<byte, byte> previous)
    {
        Setting = setting;
        Value = value;
        Previous = previous;
    }

    internal RazerProfiledScrollSetting Setting { get; }
    public byte Value { get; }
    public IReadOnlyDictionary<byte, byte> Previous { get; }
}

public sealed partial class RazerHidDeviceService
{
    private static bool IsProfiledScrollCapability(RazerHidBackendCapability capability) => capability is
        RazerHidBackendCapability.ScrollModeRead or RazerHidBackendCapability.ScrollModeWrite or
        RazerHidBackendCapability.ScrollTactileModeRead or RazerHidBackendCapability.ScrollTactileModeWrite or
        RazerHidBackendCapability.LkScrollWheelModeRead or RazerHidBackendCapability.LkScrollWheelModeWrite or
        RazerHidBackendCapability.ScrollFreeNotchedModeRead or RazerHidBackendCapability.ScrollFreeNotchedModeWrite or
        RazerHidBackendCapability.ScrollAccelerationRead or RazerHidBackendCapability.ScrollAccelerationWrite or
        RazerHidBackendCapability.ScrollAccelerationLevelRead or RazerHidBackendCapability.ScrollAccelerationLevelWrite or
        RazerHidBackendCapability.SmartReelRead or RazerHidBackendCapability.SmartReelWrite or
        RazerHidBackendCapability.SmartReelThresholdRead or RazerHidBackendCapability.SmartReelThresholdWrite;

    internal async Task ProbeProfiledScrollAsync(RazerHidDeviceDefinition definition, string devicePath,
        ISet<RazerHidBackendCapability> result, CancellationToken token)
    {
        if (!RazerMouseFeatureCatalog.UsesProfiledScroll(definition.ProductId)) return;
        foreach (var capability in result.Where(IsProfiledScrollCapability).ToArray()) result.Remove(capability);
        if (RazerMouseFeatureCatalog.SupportsThreeWayScroll(definition.ProductId))
        {
            // A valid mode alone does not prove that the enabled-mode mask exists.
            if (await Probe(RazerProfiledScrollSetting.Mode) && await Probe(RazerProfiledScrollSetting.EnabledModes))
            {
                Add(RazerHidBackendCapability.ScrollModeRead, RazerHidBackendCapability.ScrollModeWrite);
                Add(RazerHidBackendCapability.LkScrollWheelModeRead, RazerHidBackendCapability.LkScrollWheelModeWrite);
            }
        }
        else if (await Probe(RazerProfiledScrollSetting.FreeNotchedMode))
            Add(RazerHidBackendCapability.ScrollFreeNotchedModeRead, RazerHidBackendCapability.ScrollFreeNotchedModeWrite);
        if (await Probe(RazerProfiledScrollSetting.Acceleration))
            Add(RazerHidBackendCapability.ScrollAccelerationRead, RazerHidBackendCapability.ScrollAccelerationWrite);
        if (await Probe(RazerProfiledScrollSetting.SmartReel))
            Add(RazerHidBackendCapability.SmartReelRead, RazerHidBackendCapability.SmartReelWrite);
        if (RazerMouseFeatureCatalog.SupportsScrollLevels(definition.ProductId))
        {
            if (await Probe(RazerProfiledScrollSetting.AccelerationLevel))
                Add(RazerHidBackendCapability.ScrollAccelerationLevelRead, RazerHidBackendCapability.ScrollAccelerationLevelWrite);
            if (await Probe(RazerProfiledScrollSetting.SmartReelLevel))
                Add(RazerHidBackendCapability.SmartReelThresholdRead, RazerHidBackendCapability.SmartReelThresholdWrite);
        }

        Task<bool> Probe(RazerProfiledScrollSetting setting)
        {
            var request = RazerProfiledScrollProtocol.Get(MiddlewareTransactionId, 1, setting);
            return ProbeMiddlewareAsync(definition.ProductId, devicePath, definition.DeviceWait,
                $"scroll.profiled.{setting}", request, response =>
                {
                    _ = RazerProfiledScrollProtocol.Parse(response, request, setting);
                    return true;
                }, token);
        }
        void Add(RazerHidBackendCapability read, RazerHidBackendCapability write)
        {
            result.Add(read);
            result.Add(write);
        }
    }

    public Task<RazerMouseScrollState> GetThreeWayScrollAsync(
        RazerHidDeviceConnection connection, CancellationToken cancellationToken = default) =>
        RunExclusiveAsync(connection, async token =>
        {
            RequireThreeWayScroll(connection);
            var profile = await ResolveActiveProfileIdAsync(connection, allowFallback: false, cancellationToken: token)
                .ConfigureAwait(false);
            return await ReadThreeWayScrollAsync(connection, profile, token).ConfigureAwait(false);
        }, cancellationToken);

    /// <summary>Writes the live slot and selected onboard slot as one recoverable operation.</summary>
    public Task<RazerMouseScrollUpdate> ApplyThreeWayScrollAsync(
        RazerHidDeviceConnection connection, RazerScrollTactileMode? mode, byte? enabledModes,
        CancellationToken cancellationToken = default) => RunExclusiveAsync(connection, async token =>
        {
            RequireThreeWayScroll(connection);
            if (mode is { } selected) RazerProfiledScrollProtocol.Validate(RazerProfiledScrollSetting.Mode, (byte)selected);
            if (enabledModes is { } mask) RazerProfiledScrollProtocol.Validate(RazerProfiledScrollSetting.EnabledModes, mask);
            var targets = await ScrollProfileIdsAsync(connection, token).ConfigureAwait(false);
            var previous = new Dictionary<byte, RazerMouseScrollState>();
            foreach (var profile in targets)
                previous[profile] = await ReadThreeWayScrollAsync(connection, profile, token).ConfigureAwait(false);
            var active = previous[targets[^1]];
            var targetMask = enabledModes ?? active.EnabledModes;
            var targetMode = mode ?? active.Mode;
            if (mode is not null) targetMask |= (byte)(1 << (int)targetMode);
            if ((targetMask & (1 << (int)targetMode)) == 0)
                targetMode = (targetMask & 1) != 0 ? RazerScrollTactileMode.Tactile :
                    (targetMask & 2) != 0 ? RazerScrollTactileMode.FreeSpin : RazerScrollTactileMode.MicroTactile;
            var desired = new RazerMouseScrollState(targetMode, targetMask);
            var changed = new Dictionary<byte, RazerMouseScrollState>();
            try
            {
                foreach (var profile in targets)
                {
                    if (previous[profile] == desired) continue;
                    changed[profile] = previous[profile];
                    await WriteThreeWayScrollAsync(connection, profile, desired, token).ConfigureAwait(false);
                }
            }
            catch (Exception error)
            {
                try { await RestoreThreeWayScrollCoreAsync(connection, changed, CancellationToken.None).ConfigureAwait(false); }
                catch (Exception rollback) { throw new AggregateException("Scroll update and restore failed.", error, rollback); }
                throw;
            }
            return new RazerMouseScrollUpdate(desired, previous);
        }, cancellationToken);

    public Task RestoreThreeWayScrollAsync(RazerHidDeviceConnection connection, RazerMouseScrollUpdate update,
        CancellationToken cancellationToken = default) => RunExclusiveAsync(connection, async token =>
        {
            RequireThreeWayScroll(connection);
            await RestoreThreeWayScrollCoreAsync(connection, update.Previous, token).ConfigureAwait(false);
            return true;
        }, cancellationToken);

    private async Task RestoreThreeWayScrollCoreAsync(RazerHidDeviceConnection connection,
        IReadOnlyDictionary<byte, RazerMouseScrollState> snapshots, CancellationToken token)
    {
        var errors = new List<Exception>();
        foreach (var (profile, state) in snapshots.Reverse())
        {
            try { await WriteThreeWayScrollAsync(connection, profile, state, token).ConfigureAwait(false); }
            catch (Exception error) { errors.Add(error); }
        }
        if (errors.Count > 0) throw new AggregateException("Could not restore scroll settings.", errors);
    }

    private async Task<RazerMouseScrollState> ReadThreeWayScrollAsync(
        RazerHidDeviceConnection connection, byte profile, CancellationToken token) => new(
        (RazerScrollTactileMode)await ReadProfiledScrollValueAsync(connection, profile, RazerProfiledScrollSetting.Mode, token).ConfigureAwait(false),
        await ReadProfiledScrollValueAsync(connection, profile, RazerProfiledScrollSetting.EnabledModes, token).ConfigureAwait(false));

    private async Task WriteThreeWayScrollAsync(RazerHidDeviceConnection connection, byte profile,
        RazerMouseScrollState state, CancellationToken token)
    {
        await WriteProfiledScrollValueAsync(connection, profile, RazerProfiledScrollSetting.EnabledModes, state.EnabledModes, token).ConfigureAwait(false);
        await WriteProfiledScrollValueAsync(connection, profile, RazerProfiledScrollSetting.Mode, (byte)state.Mode, token).ConfigureAwait(false);
        if (await ReadThreeWayScrollAsync(connection, profile, token).ConfigureAwait(false) != state)
            throw new RazerReportMismatchException($"Scroll settings did not read back on profile {profile}.");
    }

    private Task<byte> GetProfiledScrollValueAsync(RazerHidDeviceConnection connection,
        RazerProfiledScrollSetting setting, CancellationToken cancellationToken) =>
        RunExclusiveAsync(connection, async token =>
        {
            var profile = await ResolveActiveProfileIdAsync(connection, allowFallback: false, cancellationToken: token).ConfigureAwait(false);
            return await ReadProfiledScrollValueAsync(connection, profile, setting, token).ConfigureAwait(false);
        }, cancellationToken);

    public Task<RazerMouseScrollValueUpdate> ApplyScrollSettingAsync(RazerHidDeviceConnection connection,
        RazerHidBackendCapability capability, byte value, CancellationToken cancellationToken = default) =>
        SetProfiledScrollValueAsync(connection, capability switch
        {
            RazerHidBackendCapability.ScrollAccelerationWrite => RazerProfiledScrollSetting.Acceleration,
            RazerHidBackendCapability.ScrollAccelerationLevelWrite => RazerProfiledScrollSetting.AccelerationLevel,
            RazerHidBackendCapability.SmartReelWrite => RazerProfiledScrollSetting.SmartReel,
            RazerHidBackendCapability.SmartReelThresholdWrite => RazerProfiledScrollSetting.SmartReelLevel,
            RazerHidBackendCapability.ScrollFreeNotchedModeWrite => RazerProfiledScrollSetting.FreeNotchedMode,
            _ => throw new ArgumentOutOfRangeException(nameof(capability)),
        }, value, cancellationToken);

    public Task RestoreScrollSettingAsync(RazerHidDeviceConnection connection, RazerMouseScrollValueUpdate update,
        CancellationToken cancellationToken = default) => RunExclusiveAsync(connection, async token =>
        {
            var errors = new List<Exception>();
            foreach (var (profile, value) in update.Previous.Reverse())
            {
                try { await RestoreProfiledScrollValueAsync(connection, profile, update.Setting, value, token).ConfigureAwait(false); }
                catch (Exception error) { errors.Add(error); }
            }
            if (errors.Count > 0) throw new AggregateException("Could not restore scroll setting.", errors);
            return true;
        }, cancellationToken);

    private Task<RazerMouseScrollValueUpdate> SetProfiledScrollValueAsync(RazerHidDeviceConnection connection, RazerProfiledScrollSetting setting,
        byte value, CancellationToken cancellationToken) => RunExclusiveAsync(connection, async token =>
        {
            if (!RazerMouseFeatureCatalog.UsesProfiledScroll(connection.Definition.ProductId))
                throw new NotSupportedException("This mouse does not declare profiled scroll controls.");
            RazerProfiledScrollProtocol.Validate(setting, value);
            var targets = await ScrollProfileIdsAsync(connection, token).ConfigureAwait(false);
            var previous = new Dictionary<byte, byte>();
            foreach (var profile in targets)
                previous[profile] = await ReadProfiledScrollValueAsync(connection, profile, setting, token).ConfigureAwait(false);
            var changed = new List<byte>();
            try
            {
                foreach (var profile in targets)
                {
                    if (previous[profile] == value) continue;
                    changed.Add(profile);
                    await WriteAndVerifyProfiledScrollValueAsync(connection, profile, setting, value, token).ConfigureAwait(false);
                }
            }
            catch (Exception error)
            {
                var errors = new List<Exception> { error };
                foreach (var profile in changed.AsEnumerable().Reverse())
                    try { await RestoreProfiledScrollValueAsync(connection, profile, setting, previous[profile], CancellationToken.None).ConfigureAwait(false); }
                    catch (Exception rollback) { errors.Add(rollback); }
                if (errors.Count > 1) throw new AggregateException("Scroll update and restore failed.", errors);
                throw;
            }
            return new RazerMouseScrollValueUpdate(setting, value, previous);
        }, cancellationToken);

    private async Task RestoreProfiledScrollValueAsync(RazerHidDeviceConnection connection, byte profile,
        RazerProfiledScrollSetting setting, byte value, CancellationToken token)
    {
        if (setting == RazerProfiledScrollSetting.SmartReelLevel && value == 0)
        {
            if (await ReadProfiledScrollValueAsync(connection, profile, setting, token).ConfigureAwait(false) != 0)
                throw new RazerReportMismatchException($"Cannot restore an unreported Smart Reel level on profile {profile}.");
            return;
        }
        await WriteAndVerifyProfiledScrollValueAsync(connection, profile, setting, value, token).ConfigureAwait(false);
    }

    private async Task WriteAndVerifyProfiledScrollValueAsync(RazerHidDeviceConnection connection, byte profile,
        RazerProfiledScrollSetting setting, byte value, CancellationToken token)
    {
        await WriteProfiledScrollValueAsync(connection, profile, setting, value, token).ConfigureAwait(false);
        if (await ReadProfiledScrollValueAsync(connection, profile, setting, token).ConfigureAwait(false) != value)
            throw new RazerReportMismatchException($"Scroll {setting} did not read back on profile {profile}.");
    }

    private async Task<byte[]> ScrollProfileIdsAsync(RazerHidDeviceConnection connection, CancellationToken token)
    {
        var active = await ResolveActiveProfileIdAsync(connection, allowFallback: false, cancellationToken: token).ConfigureAwait(false);
        return active == 1 ? [1] : [1, active];
    }

    private async Task<byte> ReadProfiledScrollValueAsync(RazerHidDeviceConnection connection, byte profile,
        RazerProfiledScrollSetting setting, CancellationToken token)
    {
        var request = RazerProfiledScrollProtocol.Get(MiddlewareTransactionId, profile, setting);
        var response = await ExecuteAsync(connection, new RazerHidRequest($"razer_scroll_get_{setting}", request), token).ConfigureAwait(false);
        return RazerProfiledScrollProtocol.Parse(response, request, setting);
    }

    private async Task WriteProfiledScrollValueAsync(RazerHidDeviceConnection connection, byte profile,
        RazerProfiledScrollSetting setting, byte value, CancellationToken token)
    {
        var request = RazerProfiledScrollProtocol.Set(MiddlewareTransactionId, profile, setting, value);
        var response = await ExecuteAsync(connection, new RazerHidRequest($"razer_scroll_set_{setting}", request), token).ConfigureAwait(false);
        _ = RazerProfiledScrollProtocol.Parse(response, request, setting);
    }

    private static void RequireThreeWayScroll(RazerHidDeviceConnection connection)
    {
        RequireReady(connection);
        if (!RazerMouseFeatureCatalog.SupportsThreeWayScroll(connection.Definition.ProductId))
            throw new NotSupportedException("This mouse does not declare three-way scroll modes.");
    }
}
