using System.Diagnostics;
using OpenSynapse.Core.Devices;
using OpenSynapse.Core.Storage;
using OpenSynapse.Windows.Lifecycle;

namespace OpenSynapse.Windows.Devices;

internal static class RazerIntelXtuInstaller
{
    private const string Source = "https://app-assets.razer.com/files/synapse/devices/common/blades/";
    private static readonly DeviceRebootMarkerStore Restart = new(AppDataPaths.Combine("xtu-reboot-pending.json"));
    internal static bool RestartPending(ushort productId) => Restart.IsPending(productId, clearStale: false);

    internal static RazerDriverPackage[] Packages(ushort productId)
    {
        if (IntelXtuPlatform.For(productId) is not { } platform) return [];
        var pid = productId.ToString("X4");
        RazerDriverPackage Package(string name, string version, long size) =>
            new(pid, pid, name, version, size, $"{Source}{name}-v{version}.exe");
        var sizes = productId switch
        {
            0x02C7 => (3098040, 1600080),
            0x02E1 => (5790608, 1390072),
            _ => (4201112, 1602600),
        };
        return [Package("RazerXTU", platform.XtuVersion, sizes.Item1),
            Package("RazerIntelOverClock", platform.ComponentVersion, sizes.Item2)];
    }

    internal static async Task<RazerDriverInstallResult> InstallAsync(ushort productId,
        IProgress<RazerDriverInstallProgress> progress, CancellationToken token)
    {
        if (!RazerIntelXtu.IsIntel || IntelXtuPlatform.For(productId) is not { } platform)
            return new(false, RazerDriverInstallFailure.InvalidPackage);
        if (RestartPending(productId)) return new(true, RequiresRestart: true);

        var installed = RazerIntelXtu.Components(platform);
        var pending = new List<(RazerDriverPackage Package, string Path)>();
        foreach (var package in Packages(productId))
        {
            if (package.Name == "RazerXTU" ? installed.Service : installed.Sdk) continue;
            var path = await RazerDriverInstaller.EnsurePackageAsync(package, progress, token).ConfigureAwait(false);
            Verify(package, path);
            pending.Add((package, path));
        }

        var reboot = false;
        foreach (var (package, path) in pending)
        {
            token.ThrowIfCancellationRequested();
            installed = RazerIntelXtu.Components(platform);
            if (package.Name == "RazerXTU" ? installed.Service : installed.Sdk) continue;
            progress.Report(new(RazerDriverInstallStage.Installing, package.Name));
            using var locked = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            Verify(package, path);
            // These are standalone NSIS installers, not HID lower-filter packages.
            var result = await RazerDriverInstaller.RunInstallerAsync(path, elevated: true, CancellationToken.None)
                .ConfigureAwait(false);
            reboot |= result.RequiresRestart;
            if (result.RequiresRestart) Restart.MarkPending(productId);
            if (!result.Success) return result with { RequiresRestart = reboot };
        }
        if (!reboot && RazerIntelXtu.Components(platform) != (true, true))
            return new(false, RazerDriverInstallFailure.StartFailed, Error: $"{platform.ServiceName} / Intel SDK {platform.SdkVersion}");
        return new(true, RequiresRestart: reboot);
    }

    internal static void Verify(RazerDriverPackage package, string path)
    {
        RazerDriverInstaller.VerifyPackage(path);
        var info = FileVersionInfo.GetVersionInfo(path);
        // The XTU service wrappers have an unexpanded NSIS version string.
        if (new FileInfo(path).Length != package.Size || info.ProductName != package.Name ||
            (package.Name == "RazerIntelOverClock" && info.ProductVersion != package.Version))
            throw new InvalidDataException($"Unexpected {package.Name} {package.Version} installer.");
    }
}
