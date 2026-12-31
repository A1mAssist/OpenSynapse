#if DEBUG
using System.Reflection;
using System.Text.Json;
using OpenSynapse.App.ViewModels;
using OpenSynapse.Core.Devices;
using OpenSynapse.Core.Profiles;
using OpenSynapse.Core.Sensors;
using OpenSynapse.Windows.DevicePacks;

namespace OpenSynapse.App;

internal static class PackMouseRuleQa
{
    private sealed class EnvironmentState : IPowerSourceProvider, IActiveApplicationProvider
    {
        public string? ExecutablePath { get; set; }
        public bool? IsPluggedIn { get; set; } = true;
        public int? BatteryPercent => null;
        public bool? IsCharging => null;
        internal PowerSourceKind Power => PowerSourceResolver.Resolve(IsPluggedIn, null);
    }

    internal static async Task CheckLoadedAsync(MainViewModel main, PowerSourceKind power, int changed)
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        var begin = typeof(RefreshWorkspace).GetMethod("BeginMouseProfileReplay", hidden)!;
        var apply = typeof(RefreshWorkspace).GetMethod("ApplyLoadedProfileAsync", hidden)!;
        var telemetry = new RazerDeviceTelemetry(null, null, null, null, null, null, null, null, null, null, [], DateTimeOffset.UtcNow);
        begin.Invoke(main.Refresh, [power]);
        var result = await (Task<ProfileApplyResult?>)apply.Invoke(main.Refresh,
            [telemetry, power, CancellationToken.None, main.Refresh.ResolveRuleTargetInstanceIds()])!;
        if (result?.Succeeded != true || result.AppliedCount != changed)
            throw new InvalidOperationException($"Unexpected replay count: {result?.AppliedCount} ({string.Join("; ", result?.Errors ?? [])})");
    }

    internal static async Task RunAsync()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        var game = Path.GetFullPath("C:/Games/pack-mouse-qa.exe");
        var desktop = Path.GetFullPath("C:/desktop.exe");
        var environment = new EnvironmentState { ExecutablePath = game };
        await using var main = new MainViewModel(
            DispatchProxy.Create<IDeviceDiscovery, App.ProfileSwitchQaNoIo>(),
            DispatchProxy.Create<IRazerDeviceTelemetryReader, App.ProfileSwitchQaNoIo>(),
            DispatchProxy.Create<IPerformanceMonitor, App.ProfileSwitchQaNoIo>(),
            powerSourceProvider: environment, activeApplicationProvider: environment, liteMode: true);
        var doc = (ProfileDocument)typeof(MainViewModel).GetField("_profile", hidden)!.GetValue(main)!;
        var gate = (DeviceOperationGate)typeof(MainViewModel).GetField("_deviceOperationGate", hidden)!.GetValue(main)!;
        var manual = doc.ActiveProfileName;
        var daily = doc.Profiles[manual];
        var gaming = doc.Profiles["Gaming"] = new();
        var pack = DevicePackImportQa.ReadSixStage();
        var a = new FixtureMouse("A");
        var b = new FixtureMouse("B");
        var rules = new DeviceApplicationSwitchCoordinator();
        var ruleDoc = new DeviceApplicationRuleDocument(1, true,
            [new("qa-packs", "Gaming", game, true) { ApplyLighting = false }]);
        main.Refresh.ConfigureDeviceApplicationSwitch(rules, () => ruleDoc, () => { });
        main.Refresh.SetRuleLighting = (_, _) => throw new InvalidOperationException("Mouse-only rule entered lighting");
        PackMouseEditor Open(string id, FixtureMouse wire, int generation) => new(new PackMouseSession(pack,
            FixtureMouse.Endpoint(pack.Name, id) with { Open = () => wire }, generation, _ => { }),
            gate, () => doc, main.Refresh.GetDeviceProfileName, () => environment.Power,
            _ => throw new InvalidOperationException("Replay attempted a save"));
        using var first = Open("A", a, 1);
        using var second = Open("B", b, 2);
        await first.RefreshAsync();
        await second.RefreshAsync();
        using var row = new PackMouseViewModel(first);
        var live = new[] { first, second };
        main.Refresh.AttachPackMice(() => live);
        var key = ProfileResolver.GetDeviceKey(first.Device);
        var excluded = ProfileResolver.GetDeviceKey(second.Device);
        using var sample = new FixtureMouse("A");
        foreach (var (profile, stage, rate) in new[] { (daily, 6, 500), (gaming, 4, 1000) })
        {
            var table = (await sample.ReadAsync(default)).Stages!.ToProfile();
            table.ActiveStage = (byte)stage;
            profile.Devices[key] = new() { Viper = new() { DpiStages = table, PollingRateHertz = rate } };
            profile.Devices[excluded] = new() { Viper = new() { DpiStages = table, PollingRateHertz = 125 } };
            profile.ExcludedDeviceKeys.Add(excluded);
        }
        gaming.OnBattery.Viper.PollingRateHertz = 250;
        var saved = JsonSerializer.Serialize(doc.Profiles);
        Task Load(int changed) => CheckLoadedAsync(main, environment.Power, changed);
        async Task Switch(string executable, string owner, int stage, int rate)
        {
            environment.ExecutablePath = executable;
            await main.Refresh.SwitchDeviceProfilesAsync(executable, default);
            if (main.Refresh.GetDeviceProfileName(first.Binding) != owner || first.State.PollingRate != rate ||
                row.DpiStages.Single(item => item.IsActive).Number != stage || doc.ActiveProfileName != manual)
                throw new InvalidOperationException($"Wrong mouse scope or controls: {owner}, stage {stage}, {rate} Hz");
        }

        await Load(0); // Only pack mice connected. First foreground rule must precede any manual restore.
        var edit = first.BeginEdit();
        await Switch(game, "Gaming", 4, 1000);
        if (await first.ApplyAsync(edit, null, 125) || !a.Trace.SequenceEqual(["read:3:500", "table:4", "read:4:500", "rate:1000", "read:4:1000"]))
            throw new InvalidOperationException("A stale edit or manual base profile preempted the game");
        environment.IsPluggedIn = false;
        await Load(1);
        await Switch(game, "Gaming", 4, 250);
        await Switch(desktop, manual, 6, 500);
        await Switch(game, "Gaming", 4, 250);
        if (!await main.Refresh.ApplyProfileToDeviceAsync(row, manual, default))
            throw new InvalidOperationException("Manual override failed without Razer HID");
        await Switch(game, manual, 6, 500);
        await Switch(desktop, manual, 6, 500);
        var physical = (await sample.ReadAsync(default)).Stages!;
        await a.WriteTableAsync(physical, default);
        await Load(0);
        var beforeSleep = first.BeginEdit();
        main.Refresh.RequestProfileApply(resuming: true);
        await Load(0);
        if (first.State.Stages?.ActiveStage != 3 || await first.ApplyAsync(beforeSleep, null, 125))
            throw new InvalidOperationException("Wake rewrote the physical row or kept a stale draft");
        main.Refresh.RequestProfileApply();
        await Load(1);
        if (first.State.Stages?.ActiveStage != 6) throw new InvalidOperationException("Explicit profile missed the only mouse");
        using var replacement = Open("A", new FixtureMouse("A"), 3);
        live = [replacement, second];
        if (await main.Refresh.ApplyProfileToDeviceAsync(row, manual, default) ||
            !b.Trace.SequenceEqual(["read:2:500"]) || saved != JsonSerializer.Serialize(doc.Profiles))
            throw new InvalidOperationException("Stale row, excluded device or saved profile changed");
    }
}
#endif
