using OpenSynapse.Core.Audio;
using OpenSynapse.Windows.Audio;

namespace OpenSynapse.App.ViewModels;

internal static partial class DeviceComponents
{
    internal static async Task<IReadOnlyList<ComponentOption>> ScanAudioAsync(MainViewModel model, CancellationToken token,
        IReadOnlySet<ushort>? added = null)
    {
        token.ThrowIfCancellationRequested();
        var options = new List<ComponentOption>();
        var devices = model.ConnectedDevices.Where(d => d.Source is RazerHeadsetAudioDeviceRowViewModel
                or BlackSharkDeviceRowViewModel or RazerHidKrakenDeviceRowViewModel)
            .Where(d => added is null || added.Contains(d.ProductId)).DistinctBy(d => d.ProductId).ToArray();
        foreach (var device in devices)
        {
            token.ThrowIfCancellationRequested();
            var pid = device.ProductId;
            var id = MainViewModel.DeviceSourceIdentity(device.Source, device.Name);
            bool Present() => model.ConnectedDevices.Any(d => d.ProductId == pid && d.Source.GetType() == device.Source.GetType() &&
                StringComparer.OrdinalIgnoreCase.Equals(id, MainViewModel.DeviceSourceIdentity(d.Source, d.Name)));
            if (pid == SeirenMiniComponents.ProductId && device.Source is RazerHeadsetAudioDeviceRowViewModel mic)
            {
                options.Add(await CheckOptionAsync(ComponentKind.Seiren, device.Name, Present,
                    ct => Task.Run(() => CheckSeiren(mic.Connection.ContainerId), ct), InstallSeirenAsync, token));
            }
            else if (ThxHeadsetAdmission.IsSupported(pid))
                options.Add(await CheckOptionAsync(ComponentKind.Thx, device.Name, Present,
                    ct => Task.Run(() => HeadsetStatus(ThxHeadsetAdmission.CheckComponents(pid)), ct),
                    (report, ct) => InstallHeadsetAsync(pid, report, ct), token));
        }

        if (added is null && ConnectedBlade(model) is { } blade)
        {
            var pid = blade.ProductId;
            ThxAudioProfile? profile;
            try { profile = await Task.Run(() => ThxAudioAdmission.ResolveHostProfile(), token); }
            catch (Exception e) when (ComponentError(e)) { return options; }
            if (profile?.UsbProductId == pid.ToString("X4"))
                options.Add(await CheckOptionAsync(ComponentKind.Thx,
                    model.Devices.FirstOrDefault(row => row.Id == blade.Id)?.Name ?? blade.Name,
                    () => ConnectedBlade(model) is { } current && current.Id == blade.Id && current.ProductId == pid,
                    ct => Task.Run(() => CheckBladeThx(pid, profile), ct),
                    InstallBladeThxAsync, token));
        }
        return options;
    }

    private static ComponentResult ThxRestart() => new(ComponentStatus.Restart, AppStrings.Text("ThxStatusRebootRequired"));

    private static ComponentResult HeadsetStatus(ThxHeadsetStatus status)
    {
        if (status.RebootRequired) return ThxRestart();
        return status.Availability switch
        {
            ThxHeadsetAvailability.Available => new(ComponentStatus.Installed),
            ThxHeadsetAvailability.InstalledButInactive => new(ComponentStatus.Installed, AppStrings.Text(
                status.ErrorCode == "ThxServiceStopped" ? "ThxHintServiceStopped" : "ThxStatusNativeFailure")),
            ThxHeadsetAvailability.NativeMissing => new(ComponentStatus.Missing, AppStrings.Text("ThxStatusNativeMissing")),
            ThxHeadsetAvailability.ServiceMissing => new(status.ErrorCode == "ThxServiceBroken"
                ? ComponentStatus.Repair : ComponentStatus.Missing, AppStrings.Text("ThxStatusServiceMissing")),
            _ => new(ComponentStatus.Unavailable),
        };
    }

    private static IProgress<ThxInstallProgress> ThxProgress(ReportDownload report) => new Progress<ThxInstallProgress>(p =>
        report(p.BytesReceived, p.TotalBytes, p.BytesPerSecond, p.Installing));

    private static async Task<ComponentResult> InstallHeadsetAsync(ushort pid, ReportDownload report, CancellationToken token)
    {
        var progress = ThxProgress(report);
        var status = await Task.Run(() => ThxHeadsetAdmission.InstallComponentsAsync(pid, token, progress), token);
        var result = HeadsetStatus(status);
        return result.Status is ComponentStatus.Installed or ComponentStatus.Restart ? result : ThxFailure(status.ErrorCode);
    }

    private static ComponentResult ThxFailure(string? error)
    {
        var detail = RazerHeadsetAudioViewModel.ThxInstallError(error);
        return new(ComponentStatus.Failed, detail.Length > 0 ? detail : AppStrings.Text(
            error == "ThxServiceStopped" ? "ThxHintServiceStopped" : "RazerHeadsetThxIncomplete"));
    }

    private static ComponentResult CheckBladeThx(ushort pid, ThxAudioProfile profile)
    {
        if (ThxComponentInstaller.AudioRestart.IsPending(pid, clearStale: false)) return ThxRestart();
        var status = ThxAudioAdmission.Check().Status;
        if (status.IsAvailable) return new(ComponentStatus.Installed);
        return status.Error switch
        {
            "ThxServiceMissing" => BladeServiceStatus(profile, ThxServiceControl.ReadServiceHealth(profile.ServiceName)),
            "ThxNativeMissing" => new(ComponentStatus.Missing, AppStrings.Text("ThxStatusNativeMissing")),
            // Competing controllers are checked only after both the service and native file pass admission.
            "ThxControllerActive" => new(ComponentStatus.Installed, AppStrings.Text("ThxStatusControllerActive")),
            _ => new(ComponentStatus.Unavailable),
        };
    }

    private static ComponentResult BladeServiceStatus(ThxAudioProfile profile, ThxServiceHealth health) => health switch
    {
        ThxServiceHealth.Stopped => ThxAudioAdmission.HasVerifiedNativeClient(profile)
            ? new(ComponentStatus.Installed, AppStrings.Text("ThxHintServiceStopped"))
            : new(ComponentStatus.Missing, AppStrings.Text("ThxStatusNativeMissing")),
        ThxServiceHealth.ImageMissing when profile.Installer is not null => new(ComponentStatus.Repair, AppStrings.Text("ThxStatusServiceMissing")),
        ThxServiceHealth.Missing when profile.Installer is not null => new(ComponentStatus.Missing, AppStrings.Text("ThxStatusServiceMissing")),
        _ => new(ComponentStatus.Unavailable, AppStrings.Text("ThxStatusServiceMissing")),
    };

    private static async Task<ComponentResult> InstallBladeThxAsync(ReportDownload report, CancellationToken token)
    {
        var progress = ThxProgress(report);
        var status = await Task.Run(() => WindowsThxAudioController.InstallFilesAsync(token, progress), token);
        if (status.RebootRequired) return ThxRestart();
        return status.IsAvailable || status.Error == "ThxControllerActive" ? new(ComponentStatus.Installed) : ThxFailure(status.Error);
    }

    private static ComponentResult SeirenRestart() => new(ComponentStatus.Restart, AppStrings.Text("SeirenMiniReconnectRequired"));

    private static ComponentResult CheckSeiren(string? containerId)
    {
        if (!Guid.TryParse(containerId, out var container) || container == Guid.Empty)
            return new(ComponentStatus.Unavailable, AppStrings.Text("SeirenMiniUnavailable"));
        if (ThxComponentInstaller.AudioRestart.IsPending(SeirenMiniComponents.ProductId, clearStale: false)) return SeirenRestart();
        return SeirenMiniComponents.Check() switch
        {
            null => new(ComponentStatus.Installed),
            "SeirenMiniComponentInvalid" => new(ComponentStatus.Repair),
            "SeirenMiniDriverMissing" or "SeirenMiniNativeMissing" => new(ComponentStatus.Missing),
            _ => new(ComponentStatus.Unavailable, AppStrings.Text("SeirenMiniUnavailable")),
        };
    }

    private static async Task<ComponentResult> InstallSeirenAsync(ReportDownload report, CancellationToken token)
    {
        var progress = new Progress<SeirenMiniInstallProgress>(p => report(p.BytesReceived, p.TotalBytes, p.BytesPerSecond, p.Installing));
        var error = await Task.Run(() => SeirenMiniComponents.InstallAsync(progress, token), token);
        if (error is null) return new(ComponentStatus.Installed);
        if (error == "SeirenMiniReconnectRequired") return SeirenRestart();
        return new(ComponentStatus.Failed, AppStrings.Text(error == "ThxInstallerCancelled"
            ? "SettingAutoApplyCancelled" : "SeirenMiniInstallFailed"));
    }

#if DEBUG
    internal static void VerifyBladeAudioComponents()
    {
        if (SupportsPawnIo(0xFFFF, false, true) || SupportsPawnIo(0x02C6, false, true) ||
            SupportsPawnIo(0x02C7, true, false) || !SupportsPawnIo(0x0270, true, false) ||
            AmdPackage(0x0270) is not null || AmdPackage(0x02C7) is not null || AmdPackage(0x02C6) is null)
            throw new InvalidOperationException("Blade CPU components do not match the model and CPU.");

        var nari = ThxHeadsetAdmission.GetProfile(0x051A)!;
        ComponentStatus Nari(ThxServiceHealth service, bool native) =>
            HeadsetStatus(ThxHeadsetAdmission.Evaluate(nari, service, native, passive: true)).Status;
        if (Nari(ThxServiceHealth.Stopped, true) != ComponentStatus.Installed ||
            Nari(ThxServiceHealth.Stopped, false) != ComponentStatus.Missing ||
            Nari(ThxServiceHealth.Running, false) != ComponentStatus.Missing ||
            Nari(ThxServiceHealth.ImageMissing, true) != ComponentStatus.Repair ||
            HeadsetStatus(new(ThxHeadsetAvailability.ServiceMissing, "ThxRebootRequired", true)).Status != ComponentStatus.Restart)
            throw new InvalidOperationException("THX inventory confused an idle service, missing DLL, damaged service or reboot.");
        if (BladeServiceStatus(ThxAudioAdmission.ResolveHostProfile("RZ09-0581")!, ThxServiceHealth.Missing).Status != ComponentStatus.Unavailable ||
            CheckSeiren(Guid.Empty.ToString()).Status != ComponentStatus.Unavailable)
            throw new InvalidOperationException("Offered a component without a supported installer or microphone container.");
    }
#endif
}
