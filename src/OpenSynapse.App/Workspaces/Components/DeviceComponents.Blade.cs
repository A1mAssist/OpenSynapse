using OpenSynapse.App.Runtime;
using OpenSynapse.Core.Devices;
using OpenSynapse.Windows.Devices;
using OpenSynapse.Windows.Displays;

namespace OpenSynapse.App.ViewModels;

internal static partial class DeviceComponents
{
    private static DeviceDescriptor? ConnectedBlade(MainViewModel model) => model.IsLiteMode ? null : model.CurrentDeviceDescriptors
        .FirstOrDefault(d => d.VendorId == 0x1532 && d.Access == DeviceAccessState.Available &&
            d.Capability == DeviceCapabilityState.PendingValidation && DeviceProtocolFamilies.IsBlade(d.ProtocolFamily) &&
            RazerDeviceRegistry.BuiltIn.Find(d.VendorId, d.ProductId)?.ProtocolFamily == d.ProtocolFamily);

    internal static async Task<IReadOnlyList<ComponentOption>> ScanBladeAsync(MainViewModel model, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (ConnectedBlade(model) is not { } blade) return [];
        var pid = blade.ProductId;
        var name = model.Devices.FirstOrDefault(row => row.Id == blade.Id)?.Name ?? blade.Name;
        bool Present() => ConnectedBlade(model) is { } current && current.ProductId == pid && current.Id == blade.Id;
        var options = new List<ComponentOption>();
        if (BladeFnRuntime.HasMapping(pid))
            options.Add(await CheckOptionAsync(ComponentKind.BladeFilter, name, Present,
                ct => CheckFilterAsync(blade, ct), (_, ct) => InstallFilterAsync(model.Blade, blade, ct),
                token, model.Blade.FilterDriverProgress));

        var amd = CpuVendor.IsAmd(out _);
        var intel = !amd && RazerIntelXtu.IsIntel;
        if (SupportsPawnIo(pid, amd, intel))
        {
            if (File.Exists(Path.Combine(AppContext.BaseDirectory, amd ? "RyzenSMU.bin" : "IntelMSR.bin")))
            {
                options.Add(await CheckOptionAsync(ComponentKind.PawnIo, name, Present,
                    ct => Task.Run(() => CheckPawnIo(pid, amd), ct),
                    (report, ct) => InstallCpuAsync(model.CpuPower, pid, ComponentKind.PawnIo, report, ct), token));
            }
            else options.Add(new(ComponentKind.PawnIo, name, ComponentStatus.Unavailable,
                Detail: AppStrings.Text("CpuPowerLimitModuleMissing")));
        }
        if (amd && RazerAmdOverClockInstaller.Package(pid) is not null)
            options.Add(await CheckOptionAsync(ComponentKind.Amd, name, Present,
                ct => Task.Run(() => CheckAmd(pid), ct),
                (report, ct) => InstallCpuAsync(model.CpuPower, pid, ComponentKind.Amd, report, ct), token));
        else if (intel && IntelXtuPlatform.For(pid) is { } platform)
            options.Add(await CheckOptionAsync(ComponentKind.Xtu, name, Present,
                ct => Task.Run(() => CheckXtu(pid, platform), ct),
                (report, ct) => InstallCpuAsync(model.CpuPower, pid, ComponentKind.Xtu, report, ct), token));

        // A normal color read starts CTR and can temporarily change the selected ICC profile.
        if (WindowsBladeDisplayColorController.UsesFactoryEngine(pid) || model.Display.CanInstallColor || BladeFactoryCalibration.HasData)
            options.Add(await CheckOptionAsync(ComponentKind.Color, name, Present,
                ct => Task.Run(CheckColor, ct), (report, ct) => !model.Display.CanRefreshColor
                    ? Task.FromResult(new ComponentResult(ComponentStatus.Unavailable)) : InstallColorAsync(report, ct), token));
        token.ThrowIfCancellationRequested();
        return Present() ? options : [];
    }

    // Earlier Ryzen Blades use the SMU module for sensors, not Razer AMD OverClock.
    private static bool SupportsPawnIo(ushort pid, bool amd, bool intel) => BladeModelCapabilities.AllowsControlWrites(pid) &&
        (RazerAmdOverClockInstaller.Package(pid) is not null || pid is 0x0270 or 0x028C ? amd : intel);

    private static ComponentResult DriverRestart() => new(ComponentStatus.Restart, AppStrings.Text("RazerDriverRestartRequired"));

    private static async Task<ComponentResult> CheckFilterAsync(DeviceDescriptor blade, CancellationToken token)
    {
        var pid = blade.ProductId;
        if (RazerDriverRestartState.IsPending(pid, clearStale: false)) return DriverRestart();
        var endpoint = await RazerFilterEndpointDiscovery.DiscoverProduct710ForFeatureAsync(blade.Id, pid, token)
            .ConfigureAwait(false);
        var dkm = RazerFilterInfBinder.IsDkmAttached(pid);
        if (endpoint is not null && dkm) return new(ComponentStatus.Installed);
        if (string.IsNullOrWhiteSpace(RazerDeviceRegistry.BuiltIn.Find(blade.VendorId, pid)?.FilterDriverInstallerUrl) ||
            !RazerDriverPackageCatalog.TryGetEntry(pid, out _)) return new(ComponentStatus.Unavailable);
        return new(endpoint is not null || dkm ? ComponentStatus.Repair : ComponentStatus.Missing);
    }

    private static async Task<ComponentResult> InstallFilterAsync(BladeWorkspace workspace, DeviceDescriptor blade, CancellationToken token)
    {
        if (workspace.BladeProductId != blade.ProductId || !workspace.CanInstallFilterDriver)
            return new(ComponentStatus.Unavailable, workspace.FilterDriverStatusText);
        var result = await workspace.InstallFilterDriverWithResultAsync(token);
        if (result is not { Success: true })
        {
            token.ThrowIfCancellationRequested();
            return new(ComponentStatus.Failed, workspace.FilterDriverStatusText);
        }
        return result.RequiresRestart ? DriverRestart() : new(ComponentStatus.Installed);
    }

    private static ComponentResult CheckXtu(ushort pid, IntelXtuPlatform platform)
    {
        if (RazerIntelXtuInstaller.RestartPending(pid)) return DriverRestart();
        try
        {
            return new(RazerIntelXtu.Components(platform) switch
            {
                (true, true) => ComponentStatus.Installed,
                (false, false) => ComponentStatus.Missing,
                _ => ComponentStatus.Repair,
            });
        }
        catch (Exception e) when (RazerIntelXtu.IsComponentFailure(e))
        {
            // Never offer to overwrite another generation of the Intel service.
            return new(ComponentStatus.Unavailable, AppStrings.Text("CpuXtuUnavailable"));
        }
    }

    private static ComponentResult CheckAmd(ushort pid) => RazerAmdOverClockInstaller.RestartPending(pid)
        ? DriverRestart() : new(RazerAmdOverClockInstaller.IsInstalled(pid) ? ComponentStatus.Installed :
            RazerAmdPowerLimitController.IsInstalled ? ComponentStatus.Repair : ComponentStatus.Missing);

    private static ComponentResult CheckPawnIo(ushort pid, bool amd) => PawnIoInstaller.RestartPending(pid)
        ? DriverRestart() : new(PawnIoInstaller.IsInstalled ? ComponentStatus.Installed :
            (amd ? RyzenSmuSession.FindPawnIoLibrary() is not null : PawnIoAvailability.IsInstalled)
                ? ComponentStatus.Repair : ComponentStatus.Missing);

    private static async Task<ComponentResult> InstallCpuAsync(CpuPowerLimitWorkspace cpu, ushort pid, ComponentKind kind,
        ReportDownload report, CancellationToken token)
    {
        var progress = new Progress<RazerDriverInstallProgress>(p => report(p.BytesReceived, p.TotalBytes,
            p.BytesPerSecond, p.Stage == RazerDriverInstallStage.Installing));
        var result = await (kind switch
        {
            ComponentKind.Amd => cpu.InstallAmdComponentsAsync(pid, progress, token),
            ComponentKind.PawnIo => cpu.InstallPawnIoComponentsAsync(pid, progress, token),
            _ => cpu.InstallXtuComponentsAsync(pid, progress, token),
        });
        if (!result.Success) return new(ComponentStatus.Failed, RazerDriverWorkspace.DescribeFailure(result) +
            (result.RequiresRestart ? Environment.NewLine + AppStrings.Text("RazerDriverRestartRequired") : string.Empty));
        return result.RequiresRestart ? DriverRestart() : new(ComponentStatus.Installed);
    }

    private static ComponentResult CheckColor()
    {
        if (BladeColorComponent.FindLibrary() is not { } library) return new(ComponentStatus.Missing);
        try { BladeColorComponent.RequirePublisher(library); }
        catch (Exception e) when (e is InvalidDataException or System.Security.Cryptography.CryptographicException)
        { return new(ComponentStatus.Repair); }
        return new(ComponentStatus.Installed, BladeFactoryCalibration.HasData ? null : AppStrings.Text("BladeColorCalibrationMissing"));
    }

    private static async Task<ComponentResult> InstallColorAsync(ReportDownload report, CancellationToken token)
    {
        var progress = new Progress<RazerDriverDownloadProgress>(p => report(p.BytesReceived, p.TotalBytes,
            p.BytesPerSecond, p.TotalBytes > 0 && p.BytesReceived == p.TotalBytes));
        await BladeColorComponent.InstallAsync(token, progress);
        return new(ComponentStatus.Installed);
    }
}
