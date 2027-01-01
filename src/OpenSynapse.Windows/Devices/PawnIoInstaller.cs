using System.Diagnostics;
using System.Security.Cryptography.X509Certificates;
using Microsoft.Win32;
using OpenSynapse.Core.Devices;
using OpenSynapse.Core.Storage;
using OpenSynapse.Windows.Lifecycle;

namespace OpenSynapse.Windows.Devices;

internal static class PawnIoInstaller
{
    private static readonly DeviceRebootMarkerStore Restart = new(AppDataPaths.Combine("pawnio-reboot-pending.json"));

    internal static RazerDriverPackage? Package(ushort productId) =>
        !BladeModelCapabilities.AllowsControlWrites(productId) ? null :
        new(productId.ToString("X4"), productId.ToString("X4"), "PawnIO", "2.2.0.0", 3410960,
            "https://github.com/namazso/PawnIO.Setup/releases/download/2.2.0/PawnIO_setup.exe");

    internal static bool Supports(ushort productId) => Package(productId) is not null &&
        (RazerAmdOverClockInstaller.Package(productId) is not null || productId is 0x0270 or 0x028C
            ? CpuVendor.IsAmd(out _) : RazerIntelXtu.IsIntel);

    // PawnIO is machine-wide; a second Blade must also observe its pending restart.
    internal static bool RestartPending(ushort productId) =>
        Package(productId) is not null && Restart.IsPending(0, clearStale: false);

    internal static bool IsInstalled
    {
        get
        {
            if (!PawnIoAvailability.IsInstalled && RyzenSmuSession.FindPawnIoLibrary() is null) return false;
            using var service = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\PawnIO");
            if (service?.GetValue("ImagePath") is not string path || service.GetValue("Type") is not int type || type != 1)
                return false;
            path = Environment.ExpandEnvironmentVariables(path).Trim('"');
            if (path.StartsWith(@"\SystemRoot\", StringComparison.OrdinalIgnoreCase))
                path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), path[12..]);
            if (path.StartsWith(@"\??\", StringComparison.Ordinal)) path = path[4..];
            return Path.IsPathFullyQualified(path) && File.Exists(path);
        }
    }

    internal static async Task<RazerDriverInstallResult> InstallAsync(ushort productId,
        IProgress<RazerDriverInstallProgress>? progress, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!Supports(productId) || Package(productId) is not { } package)
            return new(false, RazerDriverInstallFailure.InvalidPackage);
        if (RestartPending(productId)) return new(true, RequiresRestart: true);
        if (IsInstalled) return new(true);
        var folder = AppDataPaths.Combine("Temp", "pawnio-" + Guid.NewGuid().ToString("N"));
        var path = Path.Combine(folder, "PawnIO_setup.exe");
        var retain = false;
        Directory.CreateDirectory(folder);
        try
        {
            progress?.Report(new(RazerDriverInstallStage.Downloading, package.Name));
            await RazerDriverDownloader.DownloadAsync(package.Url, path,
                progress is null ? null : new DownloadProgress(progress), token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            if (IsInstalled) return new(true);
            using var locked = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            Verify(package, path);
            token.ThrowIfCancellationRequested();
            progress?.Report(new(RazerDriverInstallStage.Installing, package.Name));
            var result = await RazerDriverInstaller.RunInstallerAsync(path, elevated: true,
                CancellationToken.None, arguments: "-install -silent").ConfigureAwait(false);
            retain = result.StopUnconfirmed;
            if (result.RequiresRestart) Restart.MarkPending(0);
            if (!result.Success || result.RequiresRestart) return result;
            return IsInstalled ? result : new(false, RazerDriverInstallFailure.StartFailed,
                Error: "The PawnIO library or kernel driver was not installed.");
        }
        finally
        {
            if (!retain)
            {
                try { Directory.Delete(folder, recursive: true); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }
    }

    internal static void Verify(RazerDriverPackage package, string path)
    {
        RazerDriverInstaller.VerifyPackage(path, requireRazerPublisher: false);
#pragma warning disable SYSLIB0057
        using var signer = new X509Certificate2(X509Certificate.CreateFromSignedFile(path));
#pragma warning restore SYSLIB0057
        var info = FileVersionInfo.GetVersionInfo(path);
        if (signer.GetNameInfo(X509NameType.SimpleName, forIssuer: false) != "namazso.eu" ||
            new FileInfo(path).Length != package.Size || info.ProductName != package.Name ||
            info.ProductVersion != package.Version || info.CompanyName != "namazso")
            throw new InvalidDataException("Unexpected PawnIO installer publisher, product or version.");
    }

    private sealed class DownloadProgress(IProgress<RazerDriverInstallProgress> target) : IProgress<RazerDriverDownloadProgress>
    {
        public void Report(RazerDriverDownloadProgress value) => target.Report(new(
            RazerDriverInstallStage.Downloading, "PawnIO", value.BytesReceived, value.TotalBytes, value.BytesPerSecond));
    }
}
