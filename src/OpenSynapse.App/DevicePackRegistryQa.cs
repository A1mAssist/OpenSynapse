#if DEBUG
using OpenSynapse.App.ViewModels;
using OpenSynapse.Core.DevicePacks;
using OpenSynapse.Core.Profiles;
using OpenSynapse.Windows.DevicePacks;
using OpenSynapse.Windows.Input;

namespace OpenSynapse.App;

internal static class DevicePackRegistryQa
{
    internal static async Task RunAsync()
    {
        if (!DevicePackWorkspace.AllowsUserPacks(ProcessIntegrityLevel.Medium) ||
            DevicePackWorkspace.AllowsUserPacks(0) || DevicePackWorkspace.AllowsUserPacks(ProcessIntegrityLevel.High) ||
            DevicePackWorkspace.AllowsUserPacks(ProcessIntegrityLevel.System))
            throw new InvalidOperationException("User packs require an unelevated interactive process");
        var pack = DevicePackImportQa.ReadSixStage();
        var registry = new DevicePackWorkspace();
        await registry.LoadAsync();
        await registry.InstallAsync(pack);
        try
        {
            if (registry.Installed.Single(p => p.Pack.Id == pack.Id).Enabled ||
                registry.Availability(pack) != PackAvailability.Simulation ||
                registry.Availability(pack with { ProtocolId = "unknown" }) != PackAvailability.Offline ||
                registry.Availability(pack with { Matches = [new("usb-hid", VendorId: 0x1532)] }) != PackAvailability.Conflict ||
                registry.Availability(pack with { Capabilities = pack.Capabilities with { PollingRates = [8000] } }) != PackAvailability.Offline)
                throw new InvalidOperationException("Unexpected admission of undeclared endpoint or range");
            await registry.SetEnabledAsync(pack.Id, true);
            CheckRefreshDuringDiscovery(registry);
            var contender = pack with { Id = "org.example.other" };
            if (registry.Availability(contender) != PackAvailability.Conflict || registry.ConflictingId(contender) != pack.Id)
                throw new InvalidOperationException("Two owners for one control endpoint");
            await registry.SetEnabledAsync(pack.Id, false);
            if (registry.ConflictingId(contender) is not null) throw new InvalidOperationException("Disabled owner still registered");
            using var mouse = new FixtureMouse("A");
            var state = await mouse.ReadAsync(default);
            var table = state.Stages! with { ActiveStage = 6 };
            var saved = table.ToProfile();
            var snapshot = saved.Snapshot();
            saved.Stages[0].X = 800;
            if (!snapshot.Matches(table) || saved.RememberedStages[0].X != 400 || state.Stages.ActiveStage != 3)
                throw new InvalidOperationException("Live, draft and remembered rows share mutable state");
            byte[] expected = [6, 6, 0x90, 1, 0x20, 3, 0xe2, 4, 0xe2, 4, 0x80, 12, 0, 25];
            if (!FixtureMouse.Encode(table).SequenceEqual(expected)) throw new InvalidDataException("Fixture write vector");
        }
        finally { await registry.UninstallAsync(pack.Id); }
    }

    private static void CheckRefreshDuringDiscovery(DevicePackWorkspace registry)
    {
        var doc = ProfileDocument.CreateDefault();
        PackMouseEditor? sibling = null;
        Action? onFirstScan = null;
        using var runtime = new PackMouseRuntime(registry, session => new(session, new(), () => doc,
            _ => doc.ActiveProfileName, () => default, _ => throw new InvalidOperationException("Discovery saved a profile")),
            () => onFirstScan?.Invoke(), _ => { });
        onFirstScan = () =>
        {
            onFirstScan = null;
            sibling = runtime.Editors()[1];
            runtime.Editors()[0].Session.Dispose();
            runtime.Refresh();
            runtime.Refresh();
        };
        runtime.Refresh();
        if (runtime.Rows.Count != 2 || runtime.Editors().Any(mouse => mouse.Session.Closed) ||
            !runtime.Editors().Contains(sibling) || runtime.Editors().Any(mouse => mouse.Session.Fixture!.Trace.Count != 1))
            throw new InvalidOperationException("Overlapping refresh dropped a replacement or reopened its sibling");
    }
}
#endif
