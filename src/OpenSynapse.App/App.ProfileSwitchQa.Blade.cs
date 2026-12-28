#if DEBUG
using System.Reflection;
using OpenSynapse.App.ViewModels;
using OpenSynapse.Core.Devices;
using OpenSynapse.Core.Profiles;
using OpenSynapse.Core.Sensors;

namespace OpenSynapse.App;

public partial class App
{
    private static async Task CheckBladeProfileSwitchQaAsync()
    {
        var reader = DispatchProxy.Create<IRazerDeviceTelemetryReader, BladeRuleQaReader>();
        var hardware = (BladeRuleQaReader)reader;
        await using var main = new MainViewModel(
            DispatchProxy.Create<IDeviceDiscovery, ProfileSwitchQaNoIo>(), reader,
            DispatchProxy.Create<IPerformanceMonitor, ProfileSwitchQaNoIo>(),
            powerSourceProvider: new FixedPowerSourceProvider(), bladeLightingController: new ReadmeQaBladeLightingController());
        var blade = new DeviceDescriptor("qa-blade", "Blade", 0x1532, 0x02E0, DeviceAccessState.Available,
            DeviceCapabilityState.PendingValidation, 91, 1, 2, "blade-671", DeviceCategory.Laptop);
        var document = ProfileDocument.CreateDefault();
        ProfileCatalog.Rename(document, document.ActiveProfileName, "Daily");
        ProfileCatalog.Create(document, "Game");
        ProfileCatalog.Select(document, "Daily");
        var daily = document.Profiles["Daily"].Global.Blade;
        var gaming = document.Profiles["Game"].Global.Blade;
        daily.PerformanceMode = (byte)BladePerformanceMode.Balanced;
        daily.ChargeLimitPercent = 80;
        gaming.PerformanceMode = (byte)BladePerformanceMode.Performance;
        gaming.ChargeLimitPercent = 95;
        Set(main, "_profile", document);
        using (var stop = new CancellationTokenSource())
        {
            var watch = main.Refresh.RunBladeTouchpadWatchLoopAsync(stop.Token);
            var timer = (PeriodicTimer)typeof(RefreshWorkspace).GetField("_touchpadTimer",
                BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(main.Refresh)!;
            Check(timer.Period == Timeout.InfiniteTimeSpan, "touchpad polling without a Blade");
            var scan = new DeviceSnapshot([blade], DateTimeOffset.UtcNow);
            main.Refresh.PublishDiscovery(scan);
            Check(timer.Period == TimeSpan.FromSeconds(1), "touchpad did not resume on discovery");
            var row = main.Devices.Single();
            main.Refresh.PublishDiscovery(scan with { Devices = [blade with { }] });
            Check(ReferenceEquals(row, main.Devices.Single()), "unchanged scan replaced the device row");
            main.Refresh.PublishDiscovery(DeviceSnapshot.Empty());
            Check(timer.Period == Timeout.InfiniteTimeSpan && main.Devices.Count == 0, "removed Blade still active");
            stop.Cancel();
            await watch;
            main.Refresh.PublishDiscovery(scan);
        }
        main.Blade.UpdateDevice(blade, "QA");
        var coordinator = new DeviceApplicationSwitchCoordinator();
        var game = Path.GetFullPath("C:/Games/blade-qa.exe");
        var rules = new DeviceApplicationRuleDocument(1, true, [new("blade", "Game", game, true) { ApplyLighting = false }]);
        main.Refresh.ConfigureDeviceApplicationSwitch(coordinator, () => rules, () => { });
        Task Switch(bool playing) => main.Refresh.SwitchDeviceProfilesAsync(playing ? game : null, default);
        await Switch(true);
        Check(hardware.Mode == BladePerformanceMode.Performance && hardware.Charge == 95, "game profile");
        var reads = hardware.Reads;
        await Switch(true);
        Check(hardware.Reads == reads, "unchanged rule read hardware");
        await Switch(false);
        Check(hardware.Mode == BladePerformanceMode.Balanced && hardware.Charge == 80, "stale restore");
        hardware.RejectCharge = true;
        await Switch(true);
        Check(coordinator.States.Values.Single().Status == DeviceApplicationSwitchStatus.ApplyFailed, "wrong readback accepted");
        reads = hardware.Reads;
        await Switch(true);
        Check(hardware.Reads == reads, "partial write triggered an immediate rule retry");
        hardware.RejectCharge = false;
        await Switch(false);
        Check(hardware.Mode == BladePerformanceMode.Balanced, "partial apply invalidated fallback");
        gaming.PerformanceMode = (byte)BladePerformanceMode.Custom;
        gaming.CpuBoostMode = (byte)BladeCpuBoostMode.High;
        gaming.GpuBoostMode = (byte)BladeGpuBoostMode.High;
        await Switch(true);
        Check(hardware.Cpu == BladeCpuBoostMode.High && hardware.Gpu == BladeGpuBoostMode.High &&
            hardware.Mode == BladePerformanceMode.Custom, "Custom reset its boost levels");
        hardware.Charge = 65;
        await Switch(false);
        Check(hardware.Charge == 80 && document.ActiveProfileName == "Daily", "external change or manual profile");

        var live = new RazerDeviceLiveTelemetry(BladePerformanceMode.Balanced, BladeFanMode.Automatic,
            3000, 2620, 2480, null, null, null, false, [], DateTimeOffset.UtcNow)
        {
            BladeSettings = new(95, true, hardware.Cpu, hardware.Gpu, null, null, null, null, null),
        };
        main.Blade.ApplyLiveTelemetry(live);
        main.RefreshLocalization();
        Check(main.Blade.ChargeLimitText == "95%" && main.Blade.ConfirmedPerformanceMode == BladePerformanceMode.Balanced &&
            main.Blade.CurrentFanCpuRpm == 2620, "language change replayed stale telemetry");

        var boost = BladePerformanceMode.Hyperboost;
        main.Blade.SetPadlessHyperBoostAccepted(false);
        Check(!main.Blade.CanOfferPerformanceModeFromTray(boost), "tray bypassed pad warning");
        main.Blade.SetPadlessHyperBoostAccepted(true);
        main.Blade.ApplyProfileShortcuts([BladePerformanceMode.Balanced, boost], daily);
        hardware.Watts = 100;
        Check(!await main.Blade.VerifyHyperBoostPowerAsync(default) && !main.Blade.CanApplyPerformanceModeFromTray(boost),
            "low power allowed HyperBoost");
        var writes = hardware.ModeWrites;
        await main.Blade.CyclePerformanceModeAsync();
        Check(hardware.ModeWrites == writes, "low power shortcut rewrote the same fallback");
        hardware.Watts = 250;
        await main.Blade.CyclePerformanceModeAsync();
        Check(hardware.Mode == boost && main.Blade.CanApplyPerformanceModeFromTray(boost), "shortcut skipped a new full adapter");
        hardware.Watts = 100;
        Check(!await main.Blade.ApplyActivePerformanceModeAsync(boost, default) && !main.Blade.CanApplyPerformanceModeFromTray(boost),
            "shortcut used stale full power");
        hardware.Watts = 250;
        Check(await main.Blade.VerifyHyperBoostPowerAsync(default), "tray did not recover after adapter change");
        hardware.Watts = -1;
        Check(!await main.Blade.VerifyHyperBoostPowerAsync(default) && !main.Blade.CanApplyPerformanceModeFromTray(boost),
            "adapter failure retained old evidence");
        Check(!await main.Blade.VerifyHyperBoostPowerAsync(new CancellationToken(true)), "cancelled check accepted");

        hardware.Watts = 250;
        await Switch(true);
        main.Blade.ApplyLiveTelemetry(live with { BladePerformanceMode = BladePerformanceMode.Custom });
        main.Blade.PerformancePowerProfileIndex = 3;
        main.Blade.CpuBoostIndex = main.Blade.GpuBoostIndex = 0;
        await main.Blade.ApplyCpuBoostAsync();
        await main.Blade.ApplyGpuBoostAsync();
        var battery = document.Profiles["Game"].OnBattery.Blade;
        Check(hardware.Cpu == BladeCpuBoostMode.High && hardware.Gpu == BladeGpuBoostMode.High &&
            battery.CpuBoostMode == (byte)BladeCpuBoostMode.Low && battery.GpuBoostMode == (byte)BladeGpuBoostMode.Low,
            "inactive power editor touched the running hardware or wrong profile");
        var selection = main.Blade.PerformanceModeIndex;
        Check(await main.Blade.ApplyActivePerformanceModeAsync(BladePerformanceMode.Balanced, default) &&
            main.Blade.PerformanceModeIndex == selection && main.Blade.PerformancePowerProfileIndex == 3 &&
            document.Profiles["Game"].PluggedIn.Blade.PerformanceMode == (byte)BladePerformanceMode.Balanced &&
            document.Profiles["Daily"].PluggedIn.Blade.PerformanceMode == (byte)boost && document.ActiveProfileName == "Daily",
            "active shortcut overwrote the battery editor or manual profile");

        static void Check(bool ok, string reason)
        {
            if (!ok) throw new InvalidOperationException("Blade rule QA: " + reason);
        }
        static void Set(object target, string name, object value) =>
            target.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(target, value);
    }

    public class BladeRuleQaReader : ProfileSwitchQaNoIo
    {
        internal int Reads, ModeWrites, Charge = 80;
        internal int Watts = 250;
        internal bool RejectCharge;
        internal BladePerformanceMode Mode = BladePerformanceMode.Balanced;
        internal BladeCpuBoostMode Cpu = BladeCpuBoostMode.High;
        internal BladeGpuBoostMode Gpu = BladeGpuBoostMode.High;

        protected override object? Invoke(MethodInfo? method, object?[]? args)
        {
            switch (method?.Name)
            {
                case nameof(IRazerDeviceTelemetryReader.ReadAsync):
                    Reads++;
                    return ValueTask.FromResult(new RazerDeviceTelemetry(null, Mode, BladeFanMode.Automatic,
                        null, Charge, null, null, null, null, null, [], DateTimeOffset.UtcNow,
                        BladeCpuBoostMode: Cpu, BladeGpuBoostMode: Gpu, BladeAdapterPower: new(14, 14, 250, 250)));
                case nameof(IRazerDeviceTelemetryReader.ReadBladeAdapterPowerAsync):
                    if (Watts < 0) throw new IOException("QA failed adapter check");
                    return ValueTask.FromResult<BladeAdapterPowerSnapshot?>(new(14, 14, Watts, 250));
                case nameof(IRazerDeviceTelemetryReader.SetBladePerformanceModeFastAsync):
                case nameof(IRazerDeviceTelemetryReader.SetBladePerformanceModeAsync):
                    ModeWrites++;
                    Mode = (BladePerformanceMode)args![1]!;
                    if (Mode == BladePerformanceMode.Custom) (Cpu, Gpu) = (BladeCpuBoostMode.Low, BladeGpuBoostMode.Low);
                    return ValueTask.FromResult(Mode);
                case nameof(IRazerDeviceTelemetryReader.SetBladeCpuBoostModeAsync):
                    return ValueTask.FromResult(Cpu = (BladeCpuBoostMode)args![1]!);
                case nameof(IRazerDeviceTelemetryReader.SetBladeGpuBoostModeAsync):
                    return ValueTask.FromResult(Gpu = (BladeGpuBoostMode)args![1]!);
                case nameof(IRazerDeviceTelemetryReader.SetBladeChargeLimitAsync):
                    if (!RejectCharge) Charge = (int)args![1]!;
                    return ValueTask.FromResult(Charge);
                default: return base.Invoke(method, args);
            }
        }
    }
}
#endif
