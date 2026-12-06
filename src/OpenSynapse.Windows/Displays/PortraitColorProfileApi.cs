using System.Globalization;
using System.Runtime.InteropServices;
using System.Security.Cryptography.X509Certificates;
using OpenSynapse.Windows.Devices;

namespace OpenSynapse.Windows.Displays;

internal static class PortraitColorProfileApi
{
    private static readonly object Gate = new();
    // CTR owns a native window/thread. Like BladeDLL, keep the verified library loaded
    // for process lifetime rather than unloading code which might still own a thread.
    private static IntPtr _library;

    internal static void LoadProfiles(
        string path, Func<IReadOnlyList<string>> installedProfiles, Action requireSameDisplay)
    {
        lock (Gate)
        {
            if (RuntimeInformation.ProcessArchitecture != Architecture.X64)
                throw new PlatformNotSupportedException("The original Portrait CTR component requires an x64 process.");
            if (_library == IntPtr.Zero)
            {
                if (!File.Exists(path))
                    throw new FileNotFoundException(
                        "Missing original factory component: " + path +
                        ". Obtain Blade10Tools from the verified Razer package: " +
                        PortraitCalibrationRecovery.OfficialComponentUri +
                        ". Install it through the original Razer recovery process, then retry.", path);
                RazerDriverInstaller.VerifyPackage(path, requireRazerPublisher: false);
#pragma warning disable SYSLIB0057
                using var signer = new X509Certificate2(X509Certificate.CreateFromSignedFile(path));
#pragma warning restore SYSLIB0057
                if (!string.Equals(signer.GetNameInfo(X509NameType.SimpleName, false),
                        "Portrait Displays, Inc.", StringComparison.Ordinal))
                    throw new InvalidDataException("The local CTR component is not signed by Portrait Displays, Inc.");
                _library = NativeLibrary.Load(path, typeof(PortraitColorProfileApi).Assembly,
                    DllImportSearchPath.UseDllDirectoryForDependencies | DllImportSearchPath.System32);
            }

            var start = Export<SimpleCall>("Start");
            var stop = Export<SimpleCall>("Stop");
            var status = Export<IntResultCall>("GetCTRStatus");
            var getNames = Export<NamesCall>("GetProfileNames");
            var setMode = Export<SetModeCall>("SetDisplayMode");
            Exception? failure = null;
            try
            {
                requireSameDisplay();
                Check(start(), "Start");
                Check(status(out var state), "GetCTRStatus");
                if (state != 2)
                    throw new InvalidOperationException("Portrait calibration is not ready (status " + state + ").");
                var names = Marshal.PtrToStringAnsi(getNames(out var error));
                Check(error, "GetProfileNames");
                if (string.IsNullOrWhiteSpace(names))
                    throw new InvalidDataException("Portrait returned no factory color profiles.");
                foreach (var entry in ParseProfileNames(names))
                {
                    requireSameDisplay();
                    if (installedProfiles().Contains(entry.Name, StringComparer.OrdinalIgnoreCase)) continue;
                    Check(setMode(entry.Mode), "SetDisplayMode(" + entry.Name + ")");
                    if (!installedProfiles().Contains(entry.Name, StringComparer.OrdinalIgnoreCase))
                        throw new InvalidOperationException("Portrait did not install a valid local " + entry.Name + ".");
                }
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
                failure = exception;
                throw;
            }
            finally
            {
                if (status(out var state) == 0 && state is 2 or 4)
                {
                    var result = stop();
                    if (result != 0)
                        throw new InvalidOperationException(
                            (failure is null ? string.Empty : failure.Message + " ") +
                            "Portrait Stop failed (" + result + ").", failure);
                }
            }
        }
    }

    internal static IReadOnlyList<(uint Mode, string Name)> ParseProfileNames(string text)
    {
        var result = new List<(uint, string)>();
        foreach (var item in text.Split(',', StringSplitOptions.RemoveEmptyEntries))
        {
            var fields = item.Split(':', 2);
            if (fields.Length != 2 ||
                !uint.TryParse(fields[0], NumberStyles.None, CultureInfo.InvariantCulture, out var mode) ||
                !PortraitCalibrationRecovery.FactoryProfiles.Contains(fields[1], StringComparer.OrdinalIgnoreCase))
                throw new InvalidDataException("Portrait returned an unrecognized factory profile entry.");
            result.Add((mode, fields[1]));
        }
        if (result.Count != PortraitCalibrationRecovery.FactoryProfiles.Length ||
            result.Select(item => item.Item1).Distinct().Count() != result.Count ||
            result.Select(item => item.Item2).Distinct(StringComparer.OrdinalIgnoreCase).Count() != result.Count)
            throw new InvalidDataException("Portrait returned an incomplete or duplicate factory profile list.");
        return result;
    }

    private static T Export<T>(string name) where T : Delegate =>
        Marshal.GetDelegateForFunctionPointer<T>(NativeLibrary.GetExport(_library, name));

    private static void Check(int error, string operation)
    {
        if (error == 0) return;
        var reason = error switch
        {
            -1 => "this panel is not supported by the installed factory component",
            -3 => "the original Native.bin is missing",
            -7 => "the factory component is not ready",
            -11 or -12 => "turn HDR off before restoring SDR factory profiles",
            _ => "factory component error " + error,
        };
        throw new InvalidOperationException("Portrait " + operation + ": " + reason + ".");
    }

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate int SimpleCall();
    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate int IntResultCall(out int result);
    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate IntPtr NamesCall(out int error);
    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate int SetModeCall(uint mode);
}
