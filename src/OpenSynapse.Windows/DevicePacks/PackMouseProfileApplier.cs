using System.Globalization;
using OpenSynapse.Core.DevicePacks;
using OpenSynapse.Core.Devices;
using OpenSynapse.Core.Profiles;
using OpenSynapse.Core.Sensors;

namespace OpenSynapse.Windows.DevicePacks;

/// <summary>One connection generation, dispatched through the normal device profile coordinator.</summary>
internal sealed class PackMouseProfileApplier(
    PackMouseSession session, Func<bool> current, PowerSourceKind? previousPower = null) : IDeviceProfileApplier
{
    public IReadOnlyCollection<DeviceCategory> Categories { get; } = [DeviceCategory.Mouse];
    internal const string RestoreKey = "device-pack.restore.current-dpi";

    // A legacy boolean opt-in cannot identify the slot the user approved.
    internal static bool RestoresDpi(DeviceProfileSettings? saved, int? slot) => slot is int id &&
        saved?.Extras.GetValueOrDefault(RestoreKey) is { Kind: "slot", Value: var value } &&
        value == id.ToString(CultureInfo.InvariantCulture);

    // A declared set operation is not approval for unattended writes. No physical protocol
    // has replay permission yet; the memory-only fixture exercises the entire path in QA.
    internal static bool SupportsReplay(PackMouseSession session)
    {
#if OPENSYNAPSE_PRIVATE_QA
        return session.Writable && session.Device is { ProtocolFamily: DeviceProtocolFamilies.DevicePack, Category: DeviceCategory.Mouse } &&
            (session.ReportReplay || FixtureMouse.Supports(session.Pack));
#else
        return false;
#endif
    }

    public bool Accepts(DeviceDescriptor device) => ReferenceEquals(device, session.Device) && SupportsReplay(session);

    public async Task<ProfileDeviceApplyResult> ApplyAsync(DeviceProfileApplyContext context, CancellationToken cancellationToken)
    {
        var device = context.Device;
        var key = ProfileResolver.GetDeviceKey(device);
        var skipped = new ProfileDeviceApplyResult(device.Id, ProfileDeviceApplyStatus.Skipped, []);
        if (!Accepts(device) || !context.Document.Profiles.TryGetValue(context.Document.ActiveProfileName, out var profile) ||
            ProfileDeviceBindings.IsExcluded(profile, key)) return skipped;
        var replay = context.MouseDpiReplay;
        var restore = replay is MouseDpiReplayKind.Reconnect or MouseDpiReplayKind.Wake;
        if (restore)
        {
            await session.RefreshAsync(cancellationToken);
            if (!session.Capabilities.VolatileDpi || session.Error is not null) return skipped;
        }
        var pending = session.RestorePending;
        session.RestorePending = false;
        if (!profile.Devices.TryGetValue(key, out var saved)) return skipped;
        var needsConsent = session.Capabilities.VolatileDpi && (restore || replay == MouseDpiReplayKind.Startup);
        bool Allowed() => !needsConsent || pending && RestoresDpi(saved, session.State.Slot);

        var target = context.Profile.Viper;
        MouseProfileSettings? previous = null;
        if (replay == MouseDpiReplayKind.Power)
        {
            if (previousPower is not { } power || power == context.PowerSource) return skipped;
            previous = ProfileResolver.Resolve(context.Document, device, power).Viper;
        }

        // Opt in by saved item, never by a global/bare-product default or a sibling setting.
        var items = new List<ProfileSettingApplyResult>();
        bool Current() => current() && !ProfileDeviceBindings.IsExcluded(profile, key) &&
            ReferenceEquals(profile.Devices.GetValueOrDefault(key), saved);
        if (Allowed() && ProfileResolver.HasDpi(saved.Viper) && (previous is null || !SameDpi(previous, target)))
        {
            var xy = IndependentDpi(target);
            var table = target.DpiStages;
            if (table is null && xy is null || table is not null && (restore || session.Capabilities.Stages is not { } range ||
                table.Remembered()?.Fits(range) == false) || xy.HasValue && session.Capabilities.WriteDpi is null)
                items.Add(new(CapabilityIds.DpiStagesSet, ProfileSettingApplyStatus.Failed, "PackIncompatible") { Changed = false });
            else
                items.Add(await session.ApplyAsync(table?.Snapshot(), null, replay.ToString(),
                    () => Current() && Allowed(), cancellationToken, xy));
        }
        if (!restore && saved.Viper.PollingRateHertz.HasValue && target.PollingRateHertz is int rate &&
            previous?.PollingRateHertz != rate)
            items.Add(await session.ApplyAsync(null, rate, replay.ToString(), Current, cancellationToken));

        if (!restore && session.Light is { Definition.Static: true, Owned: false } && saved.LightingEnabled != false &&
            (replay != MouseDpiReplayKind.Rule || context.ForceLighting) && PackStaticColor.From(saved.Lighting) is { } color)
            items.Add(await session.SetStaticAsync(color, Current, cancellationToken));
        cancellationToken.ThrowIfCancellationRequested();
        if (items.Count == 0) return skipped;
        return new(device.Id, items.Any(item => item.Status == ProfileSettingApplyStatus.Failed)
            ? ProfileDeviceApplyStatus.Failed : ProfileDeviceApplyStatus.Applied, items);
    }

    private static bool SameDpi(MouseProfileSettings before, MouseProfileSettings after) =>
        (after.DpiStages is { } table ? table.Snapshot().Matches(before.DpiStages?.Snapshot()) : before.DpiStages is null) &&
        IndependentDpi(before) == IndependentDpi(after);

    private static (int X, int Y)? IndependentDpi(MouseProfileSettings settings) =>
        settings.DpiStages is { SynchronizeActiveDpi: true } ? null : ProfileResolver.GetDpiTarget(settings);
}
