using System.ComponentModel;
using System.Diagnostics;
using System.ServiceProcess;
using System.Text;
using System.Text.Json;
using Microsoft.Win32;
using OpenSynapse.Core.Devices;
using OpenSynapse.Windows.Audio;
using OpenSynapse.Windows.Lifecycle;

namespace OpenSynapse.Windows.Devices;

internal static partial class RazerIntelXtu
{
    internal static readonly string SdkDirectory = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Razer", "Razer IntelOverClock");
    private static readonly string Host = Path.Combine(AppContext.BaseDirectory, "OpenSynapse.XtuHelper.exe");

    internal static bool IsIntel => System.Runtime.Intrinsics.X86.X86Base.IsSupported &&
        System.Runtime.Intrinsics.X86.X86Base.CpuId(0, 0) is
            { Ebx: 0x756e6547, Edx: 0x49656e69, Ecx: 0x6c65746e };

    internal static (bool Service, bool Sdk) Components(IntelXtuPlatform platform)
    {
        const string services = @"SYSTEM\CurrentControlSet\Services\";
        using var key = Registry.LocalMachine.OpenSubKey(services + platform.ServiceName);
        if (key is not null)
        {
            var path = ThxServiceControl.ResolveServiceImagePath(key.GetValue("ImagePath") as string);
            if (!string.Equals(Path.GetFileName(path), "XtuService.exe", StringComparison.OrdinalIgnoreCase) ||
                !File.Exists(path))
                throw new InvalidDataException($"{platform.ServiceName}: XtuService.exe missing or invalid.");
            CheckVersion(platform, path);
        }
        else
        {
            // Do not install the other generation over a standalone Intel XTU service.
            var other = platform.PerCore ? "XTU3SERVICE" : "XtuService";
            using var conflict = Registry.LocalMachine.OpenSubKey(services + other);
            if (conflict is not null)
                throw new InvalidDataException($"{other} installed; expected {platform.ServiceName} {platform.SdkVersion}.");
        }

        var sdk = Path.Combine(SdkDirectory, "IntelOverclockingSDK.dll");
        var common = Path.Combine(SdkDirectory, "XtuCommon.dll");
        var hasSdk = File.Exists(sdk);
        var hasCommon = File.Exists(common);
        if (hasSdk) CheckVersion(platform, sdk);
        if (hasCommon) CheckVersion(platform, common);
        return (key is not null, hasSdk && hasCommon);
    }

    internal static void CheckVersion(IntelXtuPlatform platform, string path)
    {
        var version = FileVersionInfo.GetVersionInfo(path).FileVersion;
        if (version != platform.SdkVersion)
            throw new InvalidDataException($"{Path.GetFileName(path)}: {version ?? "?"} ≠ {platform.SdkVersion}");
    }

    internal static bool IsComponentFailure(Exception error) => error is IOException or InvalidDataException or
        UnauthorizedAccessException or InvalidOperationException or Win32Exception or JsonException or
        System.Security.SecurityException or System.Security.Cryptography.CryptographicException;

    private static bool ProtectedLoadDirectory(string path)
    {
        // The Framework loader probes both the application base and LoadFrom dependencies.
        static bool ProtectedContents(DirectoryInfo directory) => directory.EnumerateFileSystemInfos().All(item =>
            OpenSynapseServiceConfiguration.IsProtectedFileSystemEntry(item) &&
            (item is not DirectoryInfo child || ProtectedContents(child)));
        var root = new DirectoryInfo(path);
        return OpenSynapseServiceConfiguration.IsProtectedProgramFilePath(root) && ProtectedContents(root);
    }

    internal static Process StartHost(IntelXtuRequest request, CancellationToken token, bool viaService = false)
    {
        var platform = IntelXtuPlatform.For(request.ProductId) ?? throw new InvalidDataException("Unsupported Blade.");
        if (viaService && (request.Monitor || !IsIntel || !File.Exists(Host) || !File.Exists(Host + ".config") ||
            !ProtectedLoadDirectory(AppContext.BaseDirectory) || !ProtectedLoadDirectory(SdkDirectory)))
            throw new UnauthorizedAccessException("Repair the OpenSynapse and Razer XTU machine installations.");
        if (Components(platform) != (true, true))
            throw new InvalidOperationException("Missing XTU service or SDK.");
        using var service = new ServiceController(platform.ServiceName);
        if (service.Status != ServiceControllerStatus.Running)
            throw new InvalidOperationException($"{platform.ServiceName}: {service.Status}");
        RazerDriverInstaller.VerifyPackage(Path.Combine(SdkDirectory, "IntelOverclockingSDK.dll"),
            requireRazerPublisher: false);

        var utf8 = new UTF8Encoding(false);
        var start = new ProcessStartInfo(Host)
        {
            WorkingDirectory = SdkDirectory,
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardInputEncoding = utf8, StandardOutputEncoding = utf8, StandardErrorEncoding = utf8,
        };
        if (viaService)
        {
            start.ArgumentList.Add("--machine-service");
            start.Environment["PATH"] = Environment.SystemDirectory;
        }
        token.ThrowIfCancellationRequested();
        return Process.Start(start) ?? throw new IOException("Cannot launch OpenSynapse.XtuHelper.");
    }
}
