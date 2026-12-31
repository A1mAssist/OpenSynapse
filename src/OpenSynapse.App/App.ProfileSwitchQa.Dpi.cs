#if DEBUG
using OpenSynapse.App.Views;
using OpenSynapse.Core.Profiles;
using OpenSynapse.Core.Sensors;
using OpenSynapse.Windows.Devices;
using OpenSynapse.Windows.Protocols;
using Cap = OpenSynapse.Windows.Devices.RazerHidBackendCapability;
using static OpenSynapse.Windows.Devices.RazerHidDeviceConnectionSiblings;

namespace OpenSynapse.App;

public partial class App
{
    internal static async Task CheckDpiProfileReplayQaAsync()
    {
        await DpiTableStorageQa.RunAsync();
        static void Check(bool condition, string error)
        {
            if (!condition) throw new InvalidOperationException("DPI replay: " + error);
        }
        static RazerHidDeviceConnection Mouse(ushort pid, bool readable = false, string instance = "qa-mouse")
        {
            var caps = new HashSet<Cap> { Cap.DpiStagesRead, Cap.DpiStagesWrite, Cap.DpiWrite };
            if (readable) caps.Add(Cap.DpiRead);
            return new(RazerHidDeviceCatalog.BuiltIn.Find(0x1532, pid)!, "qa-dpi", instance,
                RazerHidEndpointState.Resolved, caps, new Dictionary<RazerHidLedZone, RazerHidLightingZoneCapabilities>(), null);
        }
        var hid = new DpiStagesQaTransport();
        var connection = Mouse(0x00E6);
        var service = new RazerHidDeviceService(RazerHidDeviceCatalog.BuiltIn, hid);
        var machine = new MachineSettings();
        await ReadMouseSerialsAsync(service, [connection], default);
        var current = Reconcile([], [connection], machine, out var learned);
        Check(learned && connection.MouseSerial == "QA-MOUSE-A", "wireless firmware serial not discovered");
        var rescan = Mouse(0x00E6);
        await ReadMouseSerialsAsync(service, [rescan], default);
        Check(ReferenceEquals(connection, Reconcile(current, [rescan], machine, out learned).Single()) && !learned,
            "unchanged discovery replaced the active connection");
        var cable = Mouse(0x00E5, instance: "cable");
        var otherMouse = Mouse(0x00E6, instance: "other");
        otherMouse.MouseSerial = "QA-MOUSE-B";
        Check(Collapse([connection, cable]).Length == 2, "matched on model alone");
        await ReadMouseSerialsAsync(service, [cable], default);
        Check(Collapse([connection, cable, otherMouse]).SequenceEqual([cable, otherMouse]) &&
            ResolveMouseConnection([connection, otherMouse], connection.ToDescriptor()) == connection &&
            ResolveMouseConnection([connection, otherMouse], connection.ToDescriptor() with { InstanceId = null }) is null,
            "same-model mice were merged or ambiguously targeted");
        var razer = new RazerHidProfileApplier(service, _ => connection);
        Check(razer.Accepts(connection.ToDescriptor()) && !razer.Accepts(connection.ToDescriptor() with
        {
            ProtocolFamily = Core.Devices.DeviceProtocolFamilies.DevicePack,
        }), "Razer claimed a pack endpoint");
        var coordinator = new DeviceProfileApplyCoordinator([razer]);
        var document = ProfileDocument.CreateDefault();
        var home = document.ActiveProfileName;
        ProfileCatalog.Create(document, "Game");
        const PowerSourceKind battery = PowerSourceKind.Battery, ac = PowerSourceKind.FullPowerAdapter;
        MouseDpiReplayKind Source(PowerSourceKind? last, PowerSourceKind now, bool manual = false, bool wake = false) =>
            ProfileResolver.GetMouseDpiReplay(document, last, now, manual, wake);
        Check(Source(null, ac) == MouseDpiReplayKind.Startup && Source(ac, ac) == MouseDpiReplayKind.Reconnect &&
            Source(battery, ac) == MouseDpiReplayKind.Reconnect && Source(ac, ac, wake: true) == MouseDpiReplayKind.Wake &&
            Source(ac, ac, manual: true) == MouseDpiReplayKind.Explicit, "incorrect trigger classification");
        var fixedDpi = new MouseProfileSettings { DpiX = 1600, DpiY = 1600 };
        document.Profiles[home].OnBattery.Viper = fixedDpi;
        Check(Source(ac, battery) == MouseDpiReplayKind.Power && Source(battery, ac) == MouseDpiReplayKind.Power,
            "power-specific DPI must apply in both directions");
        var table = new ViperDpiStagesProfile { ActiveStage = 3, SynchronizeActiveDpi = true,
            Stages = [new() { Number = 1, X = 400, Y = 400 }, new() { Number = 2, X = 800, Y = 800 },
                new() { Number = 3, X = 1250, Y = 1250 }] };
        var settings = new MouseProfileSettings { DpiStages = table, DpiX = 800, DpiY = 800 };
        void Bind(string name, MouseProfileSettings mouse) => document.Profiles[name].Devices[
            ProfileResolver.GetDeviceKey(connection.ToDescriptor())] = new() { Viper = mouse };
        Task<DeviceProfileApplySummary> Apply(MouseDpiReplayKind source, string? name = null) => coordinator.ApplyAsync(
            DeviceProfileSelection.For(document, name ?? home), [connection.ToDescriptor()], ac, mouseDpiReplay: source);
        Bind(home, settings);
        Bind("Game", fixedDpi);
        var startup = await Apply(MouseDpiReplayKind.Startup);
        Check(startup.Succeeded && hid.Stages.ActiveStage == 3 && (hid.X, hid.Y) == (1250, 1250) && hid.LiveReads == 0 &&
            startup.Devices.Single().Items.Any(i => i.Key == "mouse.dpi" && i.Status == ProfileSettingApplyStatus.AppliedUnverified),
            "startup must synchronize the active row, not stale XY: " + string.Join("; ", startup.Errors));
        var writes = hid.Writes;
        Check((await Apply(MouseDpiReplayKind.Explicit)).Succeeded && hid.Writes == writes, "identical replay wrote hardware");
        hid.Stages = hid.Stages with { ActiveStage = 1 };
        hid.X = hid.Y = 400;
        var wirelessKey = ProfileResolver.GetDeviceKey(connection.ToDescriptor());
        foreach (var next in new[] { cable, rescan })
        {
            var retired = connection;
            current = Reconcile(current, [next, otherMouse], machine, out _);
            connection = current.Single(c => c.MouseSerial == "QA-MOUSE-A");
            Check(retired.IsDisconnected && retired.GetAcknowledgedDpi(1) is null && otherMouse.DpiSiblingKey is null,
                "stale connection or sibling leak");
            if (connection == cable)
            {
                var active = document.Profiles[home];
                Check(cable.DpiFallbackKey(active) == wirelessKey, "same verified mouse did not share DPI");
                active.ExcludedDeviceKeys.Add(wirelessKey);
                Check(cable.DpiFallbackKey(active) is null, "excluded wireless settings leaked");
                active.ExcludedDeviceKeys.Remove(wirelessKey);
                var desc = cable.ToDescriptor();
                var dpi = cable.ResolveDpiProfile(new(document, desc, battery, ProfileResolver.Resolve(document, desc, battery)));
                Check(ProfileResolver.GetDpiTarget(dpi) == (1600, 1600), "sibling overrode power-specific DPI");
                Bind(home, new() { DpiX = 1550, DpiY = 1550 });
                Check(cable.DpiFallbackKey(active) is null, "sibling overrode explicit local values");
                active.Devices.Remove(ProfileResolver.GetDeviceKey(desc));
            }
            Check((await Apply(MouseDpiReplayKind.Reconnect)).Succeeded && (await Apply(MouseDpiReplayKind.Reconnect, "Game")).Succeeded &&
                (await Apply(MouseDpiReplayKind.Wake)).Succeeded && hid.Writes == writes && hid.Stages.ActiveStage == 1 && hid.X == 400,
                "replug/wake overwrote native DPI");
        }
        Check((await Apply(MouseDpiReplayKind.Rule, "Game")).Succeeded && hid.X == 1600, "game DPI not applied");
        writes = hid.Writes;
        Check((await Apply(MouseDpiReplayKind.Rule, "Game")).Succeeded && hid.Writes == writes, "rule retry repeated the same DPI");
        hid.Stages = hid.Stages with { ActiveStage = 2 };
        hid.X = hid.Y = 800;
        Check((await Apply(MouseDpiReplayKind.Rule, "Game")).Succeeded && hid.X == 1600, "physical switch masked by a stale acknowledgement");
        hid.X = hid.Y = 400;
        Check((await Apply(MouseDpiReplayKind.Explicit, "Game")).Succeeded && hid.X == 1600, "stale fixed-DPI acknowledgement");
        Check((await Apply(MouseDpiReplayKind.Rule)).Succeeded && hid.X == 1250 && document.ActiveProfileName == home,
            "rule exit must restore the original profile without changing the global selection");
        var rePaired = Mouse(0x00E6);
        rePaired.MouseSerial = "QA-MOUSE-C";
        var isolated = Reconcile([], [rePaired], machine, out _).Single();
        var receiver = isolated.ToDescriptor();
        Check(isolated.PairedDpiKey is not null &&
            !ProfileResolver.HasDpi(isolated.ResolveDpiProfile(new(document, receiver, ac,
                ProfileResolver.Resolve(document, receiver, ac)))), "re-pairing inherited the previous mouse's DPI");

        table.SynchronizeActiveDpi = false;
        settings.DpiX = settings.DpiY = null;
        document.Profiles[home].Global.Viper = fixedDpi;
        table.ActiveStage = 2;
        Check((await Apply(MouseDpiReplayKind.Explicit)).Succeeded && hid.Stages.ActiveStage == 2 && hid.X == 1250,
            "legacy table-only replay inherited unrelated global DPI");
        settings.DpiX = 1350; settings.DpiY = 1450;
        Check((await Apply(MouseDpiReplayKind.Explicit)).Succeeded && (hid.X, hid.Y) == (1350, 1450) && hid.LiveReads == 0,
            "independent DPI must coexist with a table");
        table.SynchronizeActiveDpi = true;
        table.ActiveStage = 0;
        writes = hid.Writes;
        Check(!(await Apply(MouseDpiReplayKind.Explicit)).Succeeded && hid.Writes == writes,
            "invalid active stage must not fall through to fixed DPI");
        table.ActiveStage = 3;
        hid.FailNext = "stage-readback";
        Check(!(await Apply(MouseDpiReplayKind.Explicit)).Succeeded && (hid.X, hid.Y) == (1350, 1450),
            "failed table verification must stop the live write");
        connection = Mouse(0x00A6, readable: true);
        hid.X = hid.Y = 1400;
        Bind(home, settings);
        hid.FailNext = "live-readback";
        Check(!(await Apply(MouseDpiReplayKind.Explicit)).Succeeded && hid.Stages.ActiveStage == 2 &&
            (hid.X, hid.Y) == (1400, 1400) && hid.LiveReads > 0, "mismatch did not restore both values");
        writes = hid.Writes;
        var descriptor = connection.ToDescriptor();
        var other = descriptor with { InstanceId = "other-mouse" };
        var shared = await coordinator.ApplyAsync(document, [other, descriptor], ac, mouseDpiReplay: MouseDpiReplayKind.Reconnect);
        Check(shared.Devices.Count == 2 && shared.Devices[0].Status == ProfileDeviceApplyStatus.Skipped && hid.Writes == writes,
            "receiver path merged distinct instances");
        var mismatch = await coordinator.ApplyAsync(document, [other], ac);
        Check(mismatch.Devices.Single().Status == ProfileDeviceApplyStatus.Skipped && hid.Writes == writes,
            "a different mouse sharing the same PID and path was allowed to write");
        var old = connection;
        var replaced = new DeviceProfileApplyCoordinator([new RazerHidProfileApplier(service, device =>
        {
            if (hid.Writes != writes && ReferenceEquals(old, connection))
            {
                connection = Reconcile([old], [Mouse(0x00A6, readable: true, instance: "new")], machine, out _).Single();
            }
            return connection;
        })]);
        Check(!(await replaced.ApplyAsync(document, [descriptor], ac)).Succeeded && hid.Writes == writes + 1,
            "an old transaction continued or compensated on a replacement connection");
    }
}
#endif
