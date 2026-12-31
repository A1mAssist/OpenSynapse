#if DEBUG
using OpenSynapse.App.ViewModels;
using OpenSynapse.App.Views;
using OpenSynapse.Core.DevicePacks;
using OpenSynapse.Core.Profiles;
using OpenSynapse.Core.Sensors;
using OpenSynapse.Windows.DevicePacks;
using OpenSynapse.Windows.Devices;

namespace OpenSynapse.App;

internal static class PackMouseReplayQa
{
    internal static async Task RunAsync()
    {
        var pack = DevicePackImportQa.ReadSixStage();
        await CheckStartupEditAsync(pack);
        var wire = new FixtureMouse("A");
        var endpoint = FixtureMouse.Endpoint(pack.Name, "A") with { Open = () => wire };
        using var session = new PackMouseSession(pack, endpoint, 1, _ => { });
        await session.RefreshAsync();
        var document = ProfileDocument.CreateDefault();
        var profile = document.Profiles[document.ActiveProfileName];
        var key = ProfileResolver.GetDeviceKey(session.Device);
        var current = true;
        Task<DeviceProfileApplySummary> Replay(MouseDpiReplayKind replay,
            PowerSourceKind power = PowerSourceKind.FullPowerAdapter, PowerSourceKind? previous = null) =>
            new DeviceProfileApplyCoordinator([new PackMouseProfileApplier(session, () => current, previous)])
                .ApplyAsync(document, [session.Device], power, mouseDpiReplay: replay);

        using var sample = new FixtureMouse("A");
        var table = (await sample.ReadAsync(default)).Stages!.ToProfile();
        table.ActiveStage = 4;
        profile.Global.Viper.DpiStages = table;
        profile.Global.Viper.PollingRateHertz = 1000;
        profile.Devices["0000:0000"] = new() { Viper = new() { DpiStages = table } };
        profile.Devices["0000:0000:fixture-B"] = new() { Viper = new() { PollingRateHertz = 125 } };
        await Replay(MouseDpiReplayKind.Startup);
        await Replay(MouseDpiReplayKind.Rule);
        if (!wire.Trace.SequenceEqual(["read:3:500"])) throw new InvalidOperationException("Inherited an unowned mouse profile");
        var saved = new MouseProfileSettings { DpiStages = table, DpiX = 600, DpiY = 700 };
        profile.Devices[key] = new() { Viper = saved };
        var hid = new DpiStagesQaTransport();
        var razer = new RazerHidProfileApplier(new(RazerHidDeviceCatalog.BuiltIn, hid),
            _ => throw new InvalidOperationException("Razer resolved a pack descriptor"));
        var owner = new PackMouseProfileApplier(session, () => current);
        foreach (var order in new IDeviceProfileApplier[][] { [razer, owner], [owner, razer] })
        {
            var replay = await new DeviceProfileApplyCoordinator(order).ApplyAsync(document, [session.Device],
                PowerSourceKind.FullPowerAdapter, mouseDpiReplay: MouseDpiReplayKind.Startup);
            if (!replay.Succeeded || replay.Devices.Single().Items.Count != 1 || hid.Writes != 0)
                throw new InvalidOperationException("Mouse ownership depends on applier order");
        }
        var unchanged = await Replay(MouseDpiReplayKind.Explicit);
        if (unchanged.Devices.Single().Items is not [{ Changed: false, Status: ProfileSettingApplyStatus.Applied }] ||
            !wire.Trace.SequenceEqual(["read:3:500", "table:4", "read:4:500"]))
            throw new InvalidOperationException("Startup or matching stage replay wrote unrelated settings");

        // A physical change takes precedence on re-probe, wake, and a power transition affecting only Hz.
        var physical = (await sample.ReadAsync(default)).Stages!;
        await wire.WriteTableAsync(physical with { ActiveStage = 6 }, default);
        wire.Trace.Clear();
        saved.PollingRateHertz = 500;
        profile.OnBattery.Viper.PollingRateHertz = 250;
        await Replay(MouseDpiReplayKind.Reconnect);
        await Replay(MouseDpiReplayKind.Wake);
        await Replay(MouseDpiReplayKind.Power, PowerSourceKind.Battery, PowerSourceKind.FullPowerAdapter);
        await Replay(MouseDpiReplayKind.Power, PowerSourceKind.FullPowerAdapter, PowerSourceKind.Battery);
        if (!wire.Trace.SequenceEqual(["read:6:500", "read:6:500", "rate:250", "read:6:250", "rate:500", "read:6:500"]))
            throw new InvalidOperationException("A rate-only power change reset the physical selection");

        wire.Trace.Clear();
        table.SynchronizeActiveDpi = false;
        if ((await Replay(MouseDpiReplayKind.Explicit)).Succeeded) throw new InvalidOperationException("Lost independent XY");
        table.SynchronizeActiveDpi = true;
        table.ActiveStage = 7;
        if ((await Replay(MouseDpiReplayKind.Rule)).Succeeded || wire.Trace.Count != 0 || table.ActiveStage != 7)
            throw new InvalidOperationException("Invalid synchronized table fell back to XY or changed the profile");
        table.ActiveStage = 4;
        table.RememberedStages[5].X = 99999;
        if ((await Replay(MouseDpiReplayKind.Rule)).Succeeded || wire.Trace.Count != 0)
            throw new InvalidOperationException("A profile with incompatible remembered rows was replayed");
        table.RememberedStages[5].X = 6400;
        table.SynchronizeActiveDpi = false;
        saved.DpiX = saved.DpiY = null;
        saved.PollingRateHertz = 125;
        session.Changed += () => current = false;
        var changed = await Replay(MouseDpiReplayKind.Rule);
        if (changed.Succeeded || !wire.Trace.SequenceEqual(["table:4", "read:4:500"]) ||
            changed.Devices.Single().Items.Last().Error != "PackScopeChanged")
            throw new InvalidOperationException("A scope change leaked a subsequent request");
        current = true;
        profile.ExcludedDeviceKeys.Add(key);
        await Replay(MouseDpiReplayKind.Startup);
        using var unapproved = new PackMouseSession(pack with { ProtocolId = "unapproved" },
            FixtureMouse.Endpoint(pack.Name, "A"), 2, _ => { });
        if (wire.Trace.Count != 2 || PackMouseProfileApplier.SupportsReplay(unapproved) ||
            new PackMouseProfileApplier(session, () => true).Accepts(session.Device with { }))
            throw new InvalidOperationException("Excluded, unapproved or stale mouse was eligible");
    }

    private static async Task CheckStartupEditAsync(DevicePack pack)
    {
        var doc = ProfileDocument.CreateDefault();
        var gate = new DeviceOperationGate();
        var saves = 0;
        PackMouseEditor Open(string id) => new(new(pack, FixtureMouse.Endpoint(pack.Name, id), 1, _ => { }),
            gate, () => doc, _ => doc.ActiveProfileName, () => default, _ => Task.FromResult(++saves == 1));
        using var first = Open("A");
        using var second = Open("B");
        foreach (var mouse in new[] { first, second })
        {
            await mouse.RefreshAsync();
            doc.Profiles[doc.ActiveProfileName].Devices[ProfileResolver.GetDeviceKey(mouse.Device)] =
                new() { Viper = new() { PollingRateHertz = 250 } };
        }
        var replay = new PackMouseProfileReplay(() => [first, second], () => doc, _ => doc.ActiveProfileName, () => default);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        async Task ScanAsync()
        {
            await gate.WaitAsync();
            try
            {
                await release.Task;
                replay.Begin(MouseDpiReplayKind.Startup, null, default, false);
                var result = await replay.ApplyLoadedAsync(new(0, []), default, null, new(), default);
                if (!result.Succeeded || result.AppliedCount != 1) throw new InvalidOperationException("Wrong startup owner");
            }
            finally { gate.Release(); }
        }
        var scan = ScanAsync();
        var edit = first.ApplyAsync(first.BeginEdit(), null, 125);
        if (edit.IsCompleted) throw new InvalidOperationException("Edit bypassed the discovery gate");
        release.SetResult();
        await scan;
        if (!await edit || saves != 1 || !first.Session.Fixture!.Trace.SequenceEqual(["read:3:500", "rate:125", "read:3:125"]) ||
            !second.Session.Fixture!.Trace.SequenceEqual(["read:2:500", "rate:250", "read:2:250"]))
            throw new InvalidOperationException("Startup overwrote a queued edit or skipped its sibling");
    }

    internal static async Task CheckAckReplayAsync(DevicePack pack, ProfileDocument doc)
    {
        const PowerSourceKind power = PowerSourceKind.Battery;
        var endpoint = FixtureMouse.Endpoints(pack).Single();
        var store = new ProfileStore(Path.Combine(Path.GetTempPath(), $"ack-{Guid.NewGuid():N}.json"));
        try
        {
            await store.SaveAsync(doc.Clone());
            doc = await store.LoadAsync();
        }
        finally { File.Delete(store.FilePath); }

        var wire = new DualMouse();
        using var mouse = new PackMouseEditor(new(pack, endpoint with { Open = () => wire }, 2, _ => { }), new(),
            () => doc, _ => doc.ActiveProfileName, () => power, _ => throw new InvalidOperationException("Replay tried to save"));
        await mouse.RefreshAsync();
        if (mouse.State.CurrentDpi is not null || mouse.Session.Error is not null)
            throw new InvalidOperationException("Profile data presented as a reading or an ACK from a new session");
        var replay = new PackMouseProfileReplay(() => [mouse], () => doc, _ => doc.ActiveProfileName, () => power);
        foreach (var source in new[] { MouseDpiReplayKind.Startup, MouseDpiReplayKind.Reconnect })
        {
            replay.Begin(source, power, power, false);
            var applied = await replay.ApplyLoadedAsync(new(0, []), power, null, new(), default);
            if (!applied.Succeeded || applied.AppliedCount != (source == MouseDpiReplayKind.Startup ? 1 : 0) ||
                mouse.State.CurrentDpi is not null || mouse.StatusText != AppStrings.Text("PackAck"))
                throw new InvalidOperationException("Unverified replay lost its status or count");
        }
        if (!wire.Trace.SequenceEqual(["read", "read", "dpi:1250:1750", "read"]))
            throw new InvalidOperationException("An unrelated read repeated the ACK-only write");
        wire.Slot++;
        await mouse.RefreshAsync();
        if (mouse.Session.Error is not null) throw new InvalidOperationException("ACK leaked across slots");
    }
}
#endif
