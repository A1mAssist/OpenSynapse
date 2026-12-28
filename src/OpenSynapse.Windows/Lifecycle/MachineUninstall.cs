#nullable enable
using System;
using System.IO;
using Microsoft.Win32;

namespace OpenSynapse.Windows.Lifecycle;

internal static class MachineUninstall
{
    private const string Arp = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\MSI:OpenSynapse";
    internal static readonly string Folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "OpenSynapse");
    internal static readonly string Executable = Path.Combine(Folder, @"current\OpenSynapseUninstall.exe");

    internal static bool IsLegacyEntry(string? folder, string? command, string? quiet)
    {
        const string prefix = "msiexec.exe /x ";
        return string.Equals(folder?.TrimEnd('\\', '/'), Folder, StringComparison.OrdinalIgnoreCase) &&
            command != null && command.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) &&
            Guid.TryParseExact(command.Substring(prefix.Length), "B", out var code) && code != Guid.Empty &&
            string.Equals(quiet, command + " /qn", StringComparison.OrdinalIgnoreCase);
    }

#if NET
    // Velopack replaces current without re-running the MSI that owns this registration.
    internal static void AfterUpdate(Action<string> log)
    {
        if (!string.Equals(Environment.ProcessPath, Path.Combine(Folder, @"current\OpenSynapse.App.exe"), StringComparison.OrdinalIgnoreCase)) return;
        try
        {
            if (!File.Exists(Executable) || (File.GetAttributes(Executable) & FileAttributes.ReparsePoint) != 0) return;
            using var key = Registry.LocalMachine.OpenSubKey(Arp, writable: true);
            if (key?.GetValue("DisplayName") as string != "OpenSynapse" ||
                !IsLegacyEntry(key.GetValue("InstallLocation") as string, key.GetValue("UninstallString") as string,
                    key.GetValue("QuietUninstallString") as string)) return;
            key.SetValue("UninstallString", "\"" + Executable + "\"");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            log("Could not update the OpenSynapse uninstaller: " + ex.Message);
        }
    }
#endif
}
