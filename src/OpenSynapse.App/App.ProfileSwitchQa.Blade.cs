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
        Set(main, "_deviceDescriptors", new[] { blade });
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

        static void Check(bool ok, string reason)
        {
            if (!ok) throw new InvalidOperationException("Blade rule QA: " + reason);
        }
        static void Set(object target, string name, object value) =>
            target.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(target, value);
    }

    public class BladeRuleQaReader : ProfileSwitchQaNoIo
    {
        internal int Reads, Charge = 80;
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
                case nameof(IRazerDeviceTelemetryReader.SetBladePerformanceModeAsync):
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
