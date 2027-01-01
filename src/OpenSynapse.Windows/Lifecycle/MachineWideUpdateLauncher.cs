using System.Diagnostics;
using System.Globalization;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.Principal;
using Microsoft.Win32.SafeHandles;

namespace OpenSynapse.Windows.Lifecycle;

/// <summary>
/// Uses UAC only to queue the same verified SYSTEM update and normal-user
/// restart tasks as the service. Update.exe must not restart the app elevated.
/// </summary>
internal static class MachineWideUpdateLauncher
{
    internal const string Command = "--apply-machine-update";

    internal static async Task StartAsync(
        string executablePath,
        string packagePath,
        string packageVersion,
        int waitPid)
    {
        var startInfo = CreateStartInfo(
            executablePath,
            packagePath,
            packageVersion,
            waitPid);
        using var process = Process.Start(startInfo)
            ?? throw new InvalidOperationException("The elevated OpenSynapse update request did not start.");
        await process.WaitForExitAsync().ConfigureAwait(false);
        if (process.ExitCode != 0)
            throw new InvalidOperationException(
                $"The elevated OpenSynapse update request failed (exit code {process.ExitCode}). Please retry.");
    }

    internal static ProcessStartInfo CreateStartInfo(
        string executablePath,
        string packagePath,
        string packageVersion,
        int waitPid)
    {
        if (waitPid <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(waitPid));
        }

        var executable = FullPath(executablePath, nameof(executablePath));
        var package = FullPath(packagePath, nameof(packagePath));
        if (string.IsNullOrWhiteSpace(packageVersion))
            throw new ArgumentException("An update version is required.", nameof(packageVersion));
        if (!File.Exists(executable))
        {
            throw new FileNotFoundException("The installed OpenSynapse executable was not found.", executable);
        }

        if (!File.Exists(package))
        {
            throw new FileNotFoundException("The downloaded update package was not found.", package);
        }

        var info = new ProcessStartInfo(executable)
        {
            UseShellExecute = true,
            Verb = "runas",
            WorkingDirectory = Path.GetDirectoryName(executable)!,
            WindowStyle = ProcessWindowStyle.Hidden,
        };
        info.ArgumentList.Add(Command);
        info.ArgumentList.Add(package);
        info.ArgumentList.Add(packageVersion);
        info.ArgumentList.Add(waitPid.ToString(CultureInfo.InvariantCulture));
        return info;
    }

    internal static SecurityIdentifier ReadRequestingUser(int processId)
    {
        using var caller = Process.GetProcessById(processId);
        using var current = Process.GetCurrentProcess();
        if (caller.SessionId == 0 || caller.SessionId != current.SessionId ||
            !string.Equals(caller.MainModule?.FileName, Environment.ProcessPath, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("The update requester is not this installation's interactive app.");
        if (!OpenProcessToken(caller.SafeHandle, 0x0008, out var token))
            throw new Win32Exception(Marshal.GetLastWin32Error());
        using (token)
        using (var identity = new WindowsIdentity(token.DangerousGetHandle()))
            return identity.User ?? throw new InvalidOperationException("The update requester has no user SID.");
    }

    private static string FullPath(string value, string parameterName)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Contains('"'))
        {
            throw new ArgumentException("A valid path is required.", parameterName);
        }

        return Path.GetFullPath(value);
    }

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool OpenProcessToken(
        SafeProcessHandle process, uint access, out SafeAccessTokenHandle token);
}
