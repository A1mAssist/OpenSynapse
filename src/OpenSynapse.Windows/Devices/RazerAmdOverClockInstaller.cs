using System.Diagnostics;
using OpenSynapse.Core.Storage;
using OpenSynapse.Windows.Lifecycle;

namespace OpenSynapse.Windows.Devices;

internal static class RazerAmdOverClockInstaller
{
    private const string Source = "https://app-assets.razer.com/files/synapse/devices/common/blades/";
    private static readonly DeviceRebootMarkerStore Restart = new(AppDataPaths.Combine("amd-overclock-reboot-pending.json"));

    internal static bool RestartPending(ushort productId) => Restart.IsPending(productId, clearStale: false);

    internal static RazerDriverPackage? Package(ushort productId)
    {
        var (version, size) = productId switch
        {
            0x029D or 0x02B6 => ("1.0.1.0", 616120),
            0x02C5 or 0x02C6 => ("1.0.4.0", 679280),
            _ => (null, 0),
        };
        var pid = productId.ToString("X4");
        return version is null ? null : new(pid, pid, "RazerAMDOverClock", version, size,
            $"{Source}RazerAMDOverClockSetup-v{version}.exe");
    }

    internal static bool IsInstalled(ushort productId)
    {
        if (Package(productId) is not { } package || !RazerAmdPowerLimitController.IsInstalled) return false;
        var folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Razer", "RazerAMDOverClock");
        // The vendor installer stages these files; the SDK loads its driver when used, not during setup.
        return new[] { "AMDRyzenMasterDriver.inf", "AMDRyzenMasterDriver.cat", "AMDRyzenMasterDriver.sys" }
            .All(file => File.Exists(Path.Combine(folder, file))) &&
            (package.Version != "1.0.1.0" || File.Exists(Path.Combine(folder, "RM1.dat")));
    }

    internal static async Task<RazerDriverInstallResult> InstallAsync(ushort productId,
        IProgress<RazerDriverInstallProgress>? progress, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (Package(productId) is not { } package || !CpuVendor.IsAmd(out _))
            return new(false, RazerDriverInstallFailure.InvalidPackage);
        if (RestartPending(productId)) return new(true, RequiresRestart: true);
        if (IsInstalled(productId)) return new(true);

        var path = await RazerDriverInstaller.EnsurePackageAsync(package, progress, token).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        if (IsInstalled(productId)) return new(true);
        using var locked = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        Verify(package, path);
        progress?.Report(new(RazerDriverInstallStage.Installing, package.Name));
        // Both official packages are NSIS-3 Unicode installers; /S keeps their driver setup silent.
        var result = await RazerDriverInstaller.RunInstallerAsync(path, elevated: true, CancellationToken.None)
            .ConfigureAwait(false);
        if (result.RequiresRestart) Restart.MarkPending(productId);
        if (!result.Success || result.RequiresRestart) return result;
        return IsInstalled(productId) ? result : new(false, RazerDriverInstallFailure.StartFailed,
            Error: "The Razer AMD OverClock libraries or Ryzen Master driver files were not installed.");
    }

    internal static void Verify(RazerDriverPackage package, string path)
    {
        RazerDriverInstaller.VerifyPackage(path);
        var info = FileVersionInfo.GetVersionInfo(path);
        if (new FileInfo(path).Length != package.Size || info.ProductName != package.Name ||
            info.ProductVersion != package.Version)
            throw new InvalidDataException($"Unexpected {package.Name} {package.Version} installer.");
    }
}
