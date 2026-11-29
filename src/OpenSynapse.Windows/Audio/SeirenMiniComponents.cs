using System.Security.Cryptography;
using Microsoft.Win32;
using OpenSynapse.Core.Audio;
using OpenSynapse.Core.Storage;
using OpenSynapse.Windows.Devices;

namespace OpenSynapse.Windows.Audio;

internal static class SeirenMiniComponents
{
    // PID 056A manifest: RzNativeDLL1386 1.0.3.0 and NormalDriver_PID056ADrv 5.59.3.0.
    internal const string NativeName = "RzNative_056a_v1.0.3.0.dll";
    internal const string NativeUrl = "https://app-assets.razer.com/files/synapse/devices/1386/1.0.3.0/" + NativeName;
    internal const long NativeLength = 652936;
    internal const string NativeHash = "2C578011D5835E9A0AC5DD6B08A735F1BC90FF7880755D23CAF62967969F6111";
    internal const string DriverClass = @"CLSID\{A9610BC6-BBA8-4613-A8F9-D99C64A7316C}\InprocServer32";
    internal const long DriverLength = 304944;
    internal const string DriverHash = "8811CB490E3D5B1938B775B3A9B19B90D219F21C9FD16868D0BC4301CABC7CDE";
    internal static string NativePath => Path.Combine(AppDataPaths.Combine("Components"), "SeirenMini", NativeName);

    internal static string? DriverPath()
    {
        using var key = Registry.ClassesRoot.OpenSubKey(DriverClass);
        return key?.GetValue(null) as string;
    }

    internal static FileStream OpenVerified(string? path, long length, string hash)
    {
        if (string.IsNullOrWhiteSpace(path)) throw new FileNotFoundException("SeirenMiniDriverMissing");
        var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        try
        {
            if (stream.Length != length || !CryptographicOperations.FixedTimeEquals(
                    SHA256.HashData(stream), Convert.FromHexString(hash)))
                throw new InvalidDataException("SeirenMiniComponentInvalid");
            return stream;
        }
        catch { stream.Dispose(); throw; }
    }

    internal static string? Check()
    {
        try { using var driver = OpenVerified(DriverPath(), DriverLength, DriverHash); }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        { return "SeirenMiniDriverMissing"; }
        try { using var native = OpenVerified(NativePath, NativeLength, NativeHash); }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        { return "SeirenMiniNativeMissing"; }
        return null;
    }

    internal static async Task<string?> InstallAsync(
        IProgress<SeirenMiniInstallProgress>? progress, CancellationToken token)
    {
        var temporary = NativePath + "." + Guid.NewGuid().ToString("N") + ".download";
        try
        {
            await RazerDriverDownloader.DownloadAsync(NativeUrl, temporary,
                new NativeProgress(progress), token).ConfigureAwait(false);
            using (OpenVerified(temporary, NativeLength, NativeHash)) { }
            File.Move(temporary, NativePath, overwrite: true);
            if (Check() == "SeirenMiniDriverMissing")
            {
                var package = new ThxInstallerPackage(
                    "https://app-assets.razer.com/files/synapse/devices/1386/1.0.0.0/PID056ADrv_v5.59.3.0.exe",
                    1023024, "BD7C754E6CF05D90ED93E407F70C0BCBD2D714FC6A5D81DF57905F4DF3593266", "/S /LAUNCH");
                var result = await ThxComponentInstaller.InstallAsync(package, token,
                    progress: new DriverProgress(progress)).ConfigureAwait(false);
                if (result.Error is not null) return result.Error;
                if (result.RebootRequired) return "SeirenMiniReconnectRequired";
            }
            return Check();
        }
        finally
        {
            try { File.Delete(temporary); }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) { }
        }
    }

    private sealed class NativeProgress(IProgress<SeirenMiniInstallProgress>? target) : IProgress<RazerDriverDownloadProgress>
    {
        public void Report(RazerDriverDownloadProgress value) =>
            target?.Report(new(value.BytesReceived, value.TotalBytes, value.BytesPerSecond));
    }
    private sealed class DriverProgress(IProgress<SeirenMiniInstallProgress>? target) : IProgress<ThxInstallProgress>
    {
        public void Report(ThxInstallProgress value) =>
            target?.Report(new(value.BytesReceived, value.TotalBytes, value.BytesPerSecond, value.Installing));
    }
}
