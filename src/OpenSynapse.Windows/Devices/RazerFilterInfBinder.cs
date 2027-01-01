using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using Microsoft.Win32;
using OpenSynapse.Windows.Lifecycle;

namespace OpenSynapse.Windows.Devices;

internal enum RazerFilterBindStatus
{
    Applied,
    NoStagedInf,
    Failed,
}

internal sealed record RazerFilterBindResult(RazerFilterBindStatus Status, string? Error, bool RequiresRestart = false)
{
    internal bool Applied => Status == RazerFilterBindStatus.Applied;
}

internal readonly record struct RazerPnpUtilResult(int ExitCode, string StandardOutput, string StandardError);

internal readonly record struct RazerFilterAttachmentState(
    bool AnyAttached,
    int KeyboardInstances,
    int AttachedKeyboardInstances)
{
    internal bool KeyboardAttached => KeyboardInstances == AttachedKeyboardInstances;

    internal bool IsAttached => AnyAttached && KeyboardAttached;
}

/// <summary>
/// The vendor package stages RzDevU_&lt;pid&gt;_*.inf into the DriverStore when it
/// runs silently, but a staged filter INF is not attached to any device and a
/// reboot cannot attach it. Installing the staged INF against the present nodes
/// is what writes UpperFilters and creates the RAZER\DeviceContol child.
/// </summary>
internal static partial class RazerFilterInfBinder
{
    private static string WindowsInfDirectory => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.Windows),
        "INF");

    internal static IReadOnlyList<string> FindStagedInfs(ushort productId) =>
        FindStagedInfs(productId, WindowsInfDirectory);

    internal static IReadOnlyList<string> FindStagedInfs(ushort productId, string infDirectory)
    {
        if (!Directory.Exists(infDirectory))
        {
            return [];
        }

        var windowsInf = string.Equals(
            infDirectory,
            WindowsInfDirectory,
            StringComparison.OrdinalIgnoreCase);
        var searchPattern = windowsInf ? "oem*.inf" : "*.inf";
        var searchOption = windowsInf
            ? SearchOption.TopDirectoryOnly
            : SearchOption.AllDirectories;
        var candidates = GetCandidateProductIds(productId);
        var matches = new List<string>();
        foreach (var path in Directory.EnumerateFiles(infDirectory, searchPattern, searchOption))
        {
            try
            {
                var contents = File.ReadAllText(path);
                // The base device INF also names the Pid_XXXX hardware id; only
                // RzDev filter INFs are safe to attach with pnputil.
                if (!contents.Contains("RzDev", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                if (candidates.Any(candidate =>
                        contents.Contains($"Pid_{candidate:X4}", StringComparison.OrdinalIgnoreCase) ||
                        contents.Contains($"; RzDevU_{candidate:X4}_", StringComparison.OrdinalIgnoreCase)))
                {
                    matches.Add(path);
                }
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                continue;
            }
        }

        // The vendor package can exit 0 after only unpacking its INFs under
        // Program Files, so DriverStore has no oem*.inf to find. pnputil accepts
        // the vendor copies directly, which is the only path left on that host.
        if (matches.Count == 0 &&
            string.Equals(infDirectory, WindowsInfDirectory, StringComparison.OrdinalIgnoreCase))
        {
            matches.AddRange(FindVendorInfs(productId));
        }

        return matches;
    }

    internal static IReadOnlyList<string> FindVendorInfs(
        ushort productId,
        IEnumerable<string>? baseDirectories = null)
    {
        var matches = new List<string>();
        var roots = baseDirectories?.ToArray() ?? new[]
        {
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
        };
        foreach (var candidate in GetCandidateProductIds(productId))
        {
            var folder = $"PID{candidate:X4}Drv";
            foreach (var baseDirectory in roots)
            {
                if (string.IsNullOrEmpty(baseDirectory))
                {
                    continue;
                }

                var root = Path.Combine(baseDirectory, "Razer", folder, "Drivers");
                if (!Directory.Exists(root))
                {
                    continue;
                }

                try
                {
                    matches.AddRange(Directory.EnumerateFiles(
                        root,
                        $"RzDevU_{candidate:X4}_*.inf",
                        SearchOption.AllDirectories));
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                {
                    continue;
                }
            }
        }

        return matches;
    }

    /// <summary>
    /// Installed files alone do not prove a reboot is pending; require device status.
    /// </summary>
    internal static bool IsLowerFilterPendingRestart(IReadOnlyList<ushort> productIds)
    {
        ArgumentNullException.ThrowIfNull(productIds);
        return FindInstances(productIds).Any(WindowsHidDiscovery.RequiresDeviceRestart);
    }

    internal static bool HasLowerFilterInf(ushort productId, string? infDirectory = null) =>
        FindStagedInfs(productId, infDirectory ?? WindowsInfDirectory).Any(IsLowerFilterInf) ||
        (infDirectory is null && FindVendorInfs(productId).Any(IsLowerFilterInf));

    internal static bool IsLowerFilterInf(string infPath)
    {
        try
        {
            return File.ReadAllText(infPath)
                .Contains("LowerFilters", StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    internal static async Task<RazerFilterBindResult> ApplyAsync(
        ushort productId,
        CancellationToken cancellationToken,
        string? infDirectory = null)
    {
        var infs = FindStagedInfs(productId, infDirectory ?? WindowsInfDirectory)
            .Where(static inf => !IsVirtualConsumerInf(inf))
            .ToArray();
        if (infs.Length == 0)
        {
            return new(RazerFilterBindStatus.NoStagedInf, null);
        }

        try
        {
            var startInfo = new ProcessStartInfo
            {
                FileName = Path.Combine(Environment.SystemDirectory, "cmd.exe"),
                Arguments = CommandLine(infs),
                UseShellExecute = true,
                Verb = "runas",
                WindowStyle = ProcessWindowStyle.Hidden,
            };

            var process = await InstallerProcess.RunAsync(startInfo, TimeSpan.FromMinutes(2), cancellationToken).ConfigureAwait(false);
            // The command aggregates failures (bit 0) and restart requests (bit 1).
            return new(
                process.ExitCode is 0 or 2 ? RazerFilterBindStatus.Applied : RazerFilterBindStatus.Failed,
                process.ExitCode is 0 or 2 ? null : $"Driver binding returned {process.ExitCode}. {process.StandardError}",
                RequiresRestart: process.ExitCode is 2 or 3);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Win32Exception exception) when (exception.NativeErrorCode == 1223)
        {
            return new(RazerFilterBindStatus.Failed, "The driver binder was cancelled.");
        }
        catch (Exception exception) when (exception is Win32Exception or IOException or UnauthorizedAccessException)
        {
            return new(RazerFilterBindStatus.Failed, exception.Message);
        }
    }

    /// <summary>
    /// Runs inside the machine-wide service, which is already elevated, so the
    /// same bind needs no UAC prompt.
    /// </summary>
    internal static async Task<RazerFilterBindResult> ApplyDirectAsync(
        ushort productId,
        CancellationToken cancellationToken,
        string? infDirectory = null,
        Func<string, bool, CancellationToken, Task<RazerPnpUtilResult>>? runPnpUtil = null)
    {
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        budget.CancelAfter(TimeSpan.FromMinutes(2));
        var token = budget.Token;
        var infs = FindStagedInfs(productId, infDirectory ?? WindowsInfDirectory)
            .Where(static inf => !IsVirtualConsumerInf(inf))
            .ToArray();
        if (infs.Length == 0)
        {
            return new(RazerFilterBindStatus.NoStagedInf, null);
        }

        var requiresRestart = false;
        runPnpUtil ??= RunPnpUtilWithOutputAsync;
        try
        {
            var exitCodes = new List<string>(infs.Length);
            var succeeded = true;
            foreach (var inf in infs)
            {
                var add = await runPnpUtil(inf, false, token)
                    .ConfigureAwait(false);
                exitCodes.Add(DescribePnpUtilResult(inf, install: false, add));
                requiresRestart |= add.ExitCode is 3010 or 1641;
                if (add.ExitCode is InstallerProcess.TimedOut or InstallerProcess.Cancelled or InstallerProcess.Unconfirmed or 1618)
                    return new(RazerFilterBindStatus.Failed, string.Join("; ", exitCodes), requiresRestart);
                if (!RazerDriverInstaller.IsSuccessfulExitCode(add.ExitCode))
                {
                    succeeded = false;
                    continue;
                }

                var install = await runPnpUtil(inf, true, token).ConfigureAwait(false);
                for (var attempt = 0; install.ExitCode == 259 && attempt < 3; attempt++)
                {
                    // A filter install can re-enumerate the HID children; retry
                    // ERROR_NO_MORE_ITEMS without treating it as success.
                    await Task.Delay(TimeSpan.FromSeconds(2), token).ConfigureAwait(false);
                    install = await runPnpUtil(inf, true, token).ConfigureAwait(false);
                }
                exitCodes.Add(DescribePnpUtilResult(inf, install: true, install));
                requiresRestart |= install.ExitCode is 3010 or 1641;
                if (install.ExitCode is InstallerProcess.TimedOut or InstallerProcess.Cancelled or InstallerProcess.Unconfirmed or 1618)
                    return new(RazerFilterBindStatus.Failed, string.Join("; ", exitCodes), requiresRestart);

                succeeded &= RazerDriverInstaller.IsSuccessfulExitCode(install.ExitCode);
            }

            return succeeded
                ? new(RazerFilterBindStatus.Applied, null, requiresRestart)
                : new(RazerFilterBindStatus.Failed, ClipOutput(string.Join("; ", exitCodes), 3500), requiresRestart);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            return new(RazerFilterBindStatus.Failed, "Driver binding exceeded its execution budget.", requiresRestart);
        }
        catch (Exception exception) when (
            exception is Win32Exception or IOException or InvalidOperationException or
                UnauthorizedAccessException)
        {
            return new(RazerFilterBindStatus.Failed, exception.Message, requiresRestart);
        }
    }

    private static async Task<int> RunPnpUtilAsync(
        string inf,
        bool install,
        CancellationToken cancellationToken) =>
        (await RunPnpUtilWithOutputAsync(inf, install, cancellationToken).ConfigureAwait(false)).ExitCode;

    private static async Task<RazerPnpUtilResult> RunPnpUtilWithOutputAsync(
        string inf,
        bool install,
        CancellationToken cancellationToken)
    {
        var outputEncoding = PnpUtilOutputEncoding;
        var startInfo = new ProcessStartInfo
        {
            FileName = Path.Combine(Environment.SystemDirectory, "pnputil.exe"),
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = outputEncoding,
            StandardErrorEncoding = outputEncoding,
            WindowStyle = ProcessWindowStyle.Hidden,
        };
        startInfo.ArgumentList.Add("/add-driver");
        startInfo.ArgumentList.Add(inf);
        if (install)
        {
            startInfo.ArgumentList.Add("/install");
        }

        var process = await InstallerProcess.RunAsync(startInfo, TimeSpan.FromSeconds(90), cancellationToken).ConfigureAwait(false);
        return new(process.ExitCode, process.StandardOutput, process.StandardError);
    }

    internal static Encoding PnpUtilOutputEncoding
    {
        get
        {
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
            return Encoding.GetEncoding((int)GetOEMCP());
        }
    }

    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern uint GetOEMCP();

    private static string DescribePnpUtilResult(string inf, bool install, RazerPnpUtilResult result)
    {
        var description = $"{DescribeInf(inf)} /add-driver{(install ? " /install" : "")} returned {result.ExitCode}";
        if (RazerDriverInstaller.IsSuccessfulExitCode(result.ExitCode)) return description;
        return $"{description}; stdout={ClipOutput(result.StandardOutput.Trim(), 256)}; stderr={ClipOutput(result.StandardError.Trim(), 256)}";
    }

    // The service's 4096-character limit includes JSON escapes for localized output.
    private static string ClipOutput(string value, int length)
    {
        var low = 0;
        var high = Math.Min(value.Length, length);
        while (low < high)
        {
            var middle = (low + high + 1) / 2;
            if (JsonEncodedText.Encode(value.AsSpan(0, middle)).EncodedUtf8Bytes.Length <= length)
                low = middle;
            else high = middle - 1;
        }
        return low == value.Length ? value : value[..low] + "…";
    }

    /// <summary>
    /// The virtual consumer node is created by the lower filter after that
    /// filter is installed. Trying to install its INF against the present
    /// device returns ERROR_NO_MORE_ITEMS and must not fail the whole bind.
    /// </summary>
    internal static bool IsVirtualConsumerInf(string infPath)
    {
        try
        {
            return File.ReadAllText(infPath)
                .Contains(@"RZVIRTUAL\", StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static IReadOnlyList<ushort> GetCandidateProductIds(ushort productId) =>
        RazerDriverPackageCatalog.TryGetEntry(productId, out var entry)
            ? RazerDriverPackageCatalog.GetCandidateProductIds(productId, entry)
            : [productId];

    private const string HidEnumPath = @"SYSTEM\CurrentControlSet\Enum\HID";

    /// <summary>
    /// True when every keyboard collection of the present product carries a RzDev
    /// filter from the candidate list. The candidate list includes the wired
    /// sibling, so its filter name is accepted; stale registry instances of that
    /// sibling are not counted.
    /// </summary>
    internal static bool IsAttached(
        IReadOnlyList<ushort> productIds,
        RegistryKey? enumRoot = null,
        IReadOnlySet<ushort>? presentProductIds = null,
        IReadOnlySet<(ushort ProductId, int InterfaceNumber)>? coveredInterfaces = null,
        IReadOnlySet<string>? presentInstanceIds = null) =>
        InspectAttachment(
            productIds,
            enumRoot,
            presentProductIds,
            coveredInterfaces,
            presentInstanceIds: presentInstanceIds).IsAttached;

    internal static RazerFilterAttachmentState InspectAttachment(
        IReadOnlyList<ushort> productIds,
        RegistryKey? enumRoot = null,
        IReadOnlySet<ushort>? presentProductIds = null,
        IReadOnlySet<(ushort ProductId, int InterfaceNumber)>? coveredInterfaces = null,
        RegistryKey? usbEnumRoot = null,
        IReadOnlySet<string>? presentInstanceIds = null)
    {
        ArgumentNullException.ThrowIfNull(productIds);
        var ownsRoot = enumRoot is null;
        var root = enumRoot ?? Registry.LocalMachine.OpenSubKey(HidEnumPath);
        if (root is null)
        {
            return default;
        }

        var usbRoot = usbEnumRoot;
        var ownsUsbRoot = false;
        if (usbRoot is null && enumRoot is null)
        {
            usbRoot = Registry.LocalMachine.OpenSubKey(UsbEnumPath);
            ownsUsbRoot = usbRoot is not null;
        }

        var anyAttached = false;
        var keyboardInstances = 0;
        var attachedKeyboardInstances = 0;
        var filters = productIds.Select(static id => $"RzDev_{id:X4}").ToArray();
        try
        {
            foreach (var productId in productIds)
            {
                if (presentProductIds is not null && !presentProductIds.Contains(productId))
                {
                    continue;
                }

                var productHasCoverage = coveredInterfaces?.Any(
                    entry => entry.ProductId == productId) == true;
                foreach (var (deviceName, instanceName) in InstanceNames(root, productId))
                {
                    if (!IsPresentInstance(presentInstanceIds, deviceName, instanceName) ||
                        (productHasCoverage &&
                         TryGetInterfaceNumber(deviceName, out var interfaceNumber) &&
                         !coveredInterfaces!.Contains((productId, interfaceNumber))))
                    {
                        continue;
                    }

                    using var instance = root.OpenSubKey($@"{deviceName}\{instanceName}");
                    if (instance is null)
                    {
                        continue;
                    }

                    var attached = HasInputFilter(instance, deviceName, instanceName, productId, filters, usbRoot, ownsRoot);
                    anyAttached |= attached;
                    if (!IsKeyboardInstance(instance))
                    {
                        continue;
                    }

                    keyboardInstances++;
                    if (attached)
                    {
                        attachedKeyboardInstances++;
                    }
                }
            }
        }
        finally
        {
            if (ownsRoot)
            {
                root.Dispose();
            }
            if (ownsUsbRoot)
            {
                usbRoot!.Dispose();
            }
        }

        return new RazerFilterAttachmentState(
            anyAttached,
            keyboardInstances,
            attachedKeyboardInstances);
    }

    private const string KeyboardClassGuid =
        "{4D36E96B-E325-11CE-BFC1-08002BE10318}";

    private static bool HasFilter(
        RegistryKey instance,
        string filter,
        string valueName = "UpperFilters")
    {
        if (ContainsFilter(instance.GetValue(valueName), filter))
        {
            return true;
        }

        using var parameters = instance.OpenSubKey("Device Parameters");
        return ContainsFilter(parameters?.GetValue(valueName), filter);
    }

    /// <summary>
    /// The package binds the DKM lower filter to the USB composite function, not
    /// to each HID collection, so the keyboard collection under it keeps its own
    /// UpperFilters empty. Treat the parent function's LowerFilters as coverage;
    /// otherwise a healthy stack is reported as a missing filter.
    /// </summary>
    private static bool HasLowerFilterOnParent(
        string deviceName,
        string filter,
        RegistryKey usbEnumRoot)
    {
        var collection = deviceName.IndexOf("&Col", StringComparison.OrdinalIgnoreCase);
        var functionName = collection < 0 ? deviceName : deviceName[..collection];
        using var function = usbEnumRoot.OpenSubKey(functionName);
        if (function is null)
        {
            return false;
        }

        foreach (var instanceName in function.GetSubKeyNames())
        {
            using var instance = function.OpenSubKey(instanceName);
            if (instance is not null && HasFilter(instance, filter, "LowerFilters"))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsKeyboardInstance(RegistryKey instance)
    {
        if (instance.GetValue("ClassGUID") is string classGuid &&
            string.Equals(classGuid, KeyboardClassGuid, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (instance.GetValue("HardwareID") is string[] hardwareIds)
        {
            foreach (var hardwareId in hardwareIds)
            {
                if (hardwareId.Contains("HID_DEVICE_SYSTEM_KEYBOARD", StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static bool ContainsFilter(object? value, string filter) =>
        value switch
        {
            string[] names => names.Any(name =>
                name.Contains(filter, StringComparison.OrdinalIgnoreCase)),
            string name => name.Contains(filter, StringComparison.OrdinalIgnoreCase),
            _ => false,
        };

    private static string DescribeInf(string path)
    {
        var fileName = Path.GetFileName(path);
        try
        {
            foreach (var line in File.ReadLines(path).Take(20))
            {
                var marker = line.IndexOf("RzDevU_", StringComparison.OrdinalIgnoreCase);
                if (marker < 0)
                {
                    continue;
                }

                var original = line[marker..].Trim();
                return string.Equals(original, fileName, StringComparison.OrdinalIgnoreCase)
                    ? fileName
                    : $"{fileName} ({original})";
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
        }

        return fileName;
    }

    internal static string CommandLine(IReadOnlyList<string> infs)
    {
        const char quote = '"';
        // Every argument is a local INF path: either the Windows INF directory
        // or the verified package cache. No caller-controlled text reaches the
        // command line.
        // Register first; a successful 3010 must not skip the remaining INFs.
        var pnputil = string.Concat(quote, Path.Combine(Environment.SystemDirectory, "pnputil.exe"), quote);
        var register = infs.Select(inf => string.Concat(
            pnputil, " /add-driver ", quote, inf, quote));
        var bind = infs.Select(inf => string.Concat(
            pnputil, " /add-driver ", quote, inf, quote, " /install"));
        var steps = register.Concat(bind).Select(command => command +
            " & set \"rzExit=!errorlevel!\"" +
            " & (if !rzExit! equ 3010 (set \"rzRestart=1\") else if !rzExit! equ 1641 (set \"rzRestart=1\") else if !rzExit! neq 0 (set \"rzFailed=1\"))");
        return string.Concat("/d /v:on /s /c ", quote,
            "set \"rzRestart=0\" & set \"rzFailed=0\" & ", string.Join(" & ", steps),
            " & set /a \"rzResult=rzFailed+2*rzRestart\" >nul & exit /b !rzResult!", quote);
    }
}
