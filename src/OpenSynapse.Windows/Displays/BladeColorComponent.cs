using System.Security.Cryptography.X509Certificates;
using OpenSynapse.Core.Storage;
using OpenSynapse.Windows.Devices;

namespace OpenSynapse.Windows.Displays;

internal static class BladeColorComponent
{
    private const string DownloadUrl =
        "https://app-assets.razer.com/files/synapse/devices/common/blades/Blade10ToolsSetup-v1.0.0.9.exe";

    private static string ComponentDirectory => AppDataPaths.Combine("Components", "BladeColor");

    internal static string? FindLibrary()
    {
        var candidates = new[]
        {
            Path.Combine(ComponentDirectory, "CTR.dll"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Razer", "Blade10Tools", "CTR.dll"),
        };
        return candidates.FirstOrDefault(File.Exists);
    }

    internal static void VerifyLibrary(string path)
    {
        RazerDriverInstaller.VerifyPackage(path, requireRazerPublisher: false);
        RequirePublisher(path);
    }

    // Inventory reads only the embedded certificate. Install and load still require WinVerifyTrust.
    internal static void RequirePublisher(string path)
    {
#pragma warning disable SYSLIB0057
        using var signer = new X509Certificate2(X509Certificate.CreateFromSignedFile(path));
#pragma warning restore SYSLIB0057
        if (signer.GetNameInfo(X509NameType.SimpleName, forIssuer: false) != "Portrait Displays, Inc.")
            throw new InvalidDataException("The Portrait color component has an unexpected publisher.");
    }

    internal static Task InstallAsync(CancellationToken cancellationToken) => InstallAsync(cancellationToken, null);

    internal static async Task InstallAsync(CancellationToken cancellationToken, IProgress<RazerDriverDownloadProgress>? progress)
    {
        var temporary = AppDataPaths.Combine("Temp", $"blade-color-{Guid.NewGuid():N}");
        Directory.CreateDirectory(temporary);
        try
        {
            var package = Path.Combine(temporary, "Blade10ToolsSetup.exe");
            await RazerDriverDownloader.DownloadAsync(DownloadUrl, package, progress, cancellationToken).ConfigureAwait(false);
            using var lockedPackage = new FileStream(package, FileMode.Open, FileAccess.Read, FileShare.Read);
            RazerDriverInstaller.VerifyPackage(package);
            cancellationToken.ThrowIfCancellationRequested();
            // Only extract the independently signed color engine; do not install the other Blade tools.
            var extracted = await RazerDriverInstaller.ExtractPackageAsync(
                package, Path.Combine(temporary, "engine"), ["CTR.dll"], CancellationToken.None).ConfigureAwait(false);
            var library = extracted is null ? null : Path.Combine(extracted, "CTR.dll");
            if (library is null || !File.Exists(library))
                throw new IOException("The official package did not yield a Portrait color engine.");
            using var lockedLibrary = new FileStream(library, FileMode.Open, FileAccess.Read, FileShare.Read);
            VerifyLibrary(library);
            cancellationToken.ThrowIfCancellationRequested();
            Directory.CreateDirectory(ComponentDirectory);
            var pending = Path.Combine(ComponentDirectory, $"CTR-{Guid.NewGuid():N}.tmp");
            try
            {
                File.Copy(library, pending);
                VerifyLibrary(pending);
                File.Move(pending, Path.Combine(ComponentDirectory, "CTR.dll"), overwrite: true);
            }
            finally
            {
                File.Delete(pending);
            }
        }
        finally
        {
            Directory.Delete(temporary, recursive: true);
        }
    }
}
