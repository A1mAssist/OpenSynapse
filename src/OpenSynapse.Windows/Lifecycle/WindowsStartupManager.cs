using Microsoft.Win32;
using System;
using System.IO;

namespace OpenSynapse.Windows.Lifecycle;

public sealed class WindowsStartupManager
{
    internal const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    internal const string ValueName = "OpenSynapse";

    public bool IsEnabled(string executablePath)
    {
        using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: false);
        return key?.GetValue(ValueName) is string actual &&
               (StringComparer.OrdinalIgnoreCase.Equals(actual, FormatCommand(executablePath, silent: false)) ||
                StringComparer.OrdinalIgnoreCase.Equals(actual, FormatCommand(executablePath, silent: true)));
    }

    public bool IsSilentEnabled(string executablePath)
    {
        using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: false);
        return key?.GetValue(ValueName) is string actual &&
               StringComparer.OrdinalIgnoreCase.Equals(actual, FormatCommand(executablePath, silent: true));
    }

    public void SetEnabled(bool enabled, string executablePath, bool silent = false)
    {
        var command = FormatCommand(executablePath, silent);
        using var key = Registry.CurrentUser.CreateSubKey(RunKeyPath, writable: true)
            ?? throw new InvalidOperationException("Unable to open the current-user startup registry key.");
        if (enabled)
        {
            key.SetValue(ValueName, command, RegistryValueKind.String);
        }
        else
        {
            key.DeleteValue(ValueName, throwOnMissingValue: false);
        }
    }

    /// <summary>
    /// Re-applies a persisted startup intent. The MSI is an early major upgrade:
    /// the old product's uninstall hook removes the Run value before the new
    /// product's install hook runs, so the registry alone cannot carry the choice
    /// across versions.
    /// </summary>
    public static void EnsureRegistration(bool enabled, bool silent, string executablePath)
    {
        if (!enabled)
        {
            Remove();
            return;
        }

        var command = FormatCommand(executablePath, silent);
        using var key = Registry.CurrentUser.CreateSubKey(RunKeyPath, writable: true)
            ?? throw new InvalidOperationException("Unable to open the current-user startup registry key.");
        if (key.GetValue(ValueName) is string actual &&
            StringComparer.OrdinalIgnoreCase.Equals(actual, command))
        {
            return;
        }

        key.SetValue(ValueName, command, RegistryValueKind.String);
    }

    /// <summary>Removes the current user's startup entry, if present.</summary>
    public static void Remove()
    {
        using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: true);
        key?.DeleteValue(ValueName, throwOnMissingValue: false);
    }

    /// <summary>
    /// Points an existing OpenSynapse startup entry at the current executable
    /// when the registered per-user executable no longer exists.
    /// </summary>
    public static bool TryRepairStaleRegistration(string executablePath)
    {
        var fullPath = ExecutablePath(executablePath);
        using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: true);
        if (key?.GetValue(ValueName) is not string registration ||
            !TryParseRegistration(registration, out var registeredPath, out var silent) ||
            PathsEqual(registeredPath, fullPath) ||
            !IsOpenSynapseExecutable(registeredPath))
        {
            return false;
        }

        var legacyRoot = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "OpenSynapse");
        if (!IsUnderDirectory(registeredPath, legacyRoot) && File.Exists(registeredPath))
        {
            return false;
        }

        key.SetValue(ValueName, FormatCommand(fullPath, silent), RegistryValueKind.String);
        return true;
    }

    internal static bool TryParseRegistration(
        string registration,
        out string executablePath,
        out bool silent)
    {
        executablePath = string.Empty;
        silent = false;
        var command = registration.Trim();
        if (command.Length == 0)
        {
            return false;
        }

        string remainder;
        if (command[0] == '"')
        {
            var endQuote = command.IndexOf('"', 1);
            if (endQuote <= 1)
            {
                return false;
            }

            executablePath = command.Substring(1, endQuote - 1);
            remainder = command.Substring(endQuote + 1).Trim();
        }
        else
        {
            var separator = command.IndexOf(' ');
            executablePath = separator < 0 ? command : command.Substring(0, separator);
            remainder = separator < 0 ? string.Empty : command.Substring(separator + 1).Trim();
        }

        if (remainder.Length == 0)
        {
            return true;
        }

        if (!StringComparer.OrdinalIgnoreCase.Equals(remainder, "--silent"))
        {
            executablePath = string.Empty;
            return false;
        }

        silent = true;
        return true;
    }

    private static bool IsOpenSynapseExecutable(string path)
    {
        var name = Path.GetFileName(path);
        return StringComparer.OrdinalIgnoreCase.Equals(name, "OpenSynapse.App.exe") ||
            StringComparer.OrdinalIgnoreCase.Equals(name, "OpenSynapse.exe");
    }

    private static bool PathsEqual(string left, string right)
    {
        try
        {
            return StringComparer.OrdinalIgnoreCase.Equals(
                Path.GetFullPath(left),
                Path.GetFullPath(right));
        }
        catch (Exception exception) when (
            exception is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return false;
        }
    }

    private static bool IsUnderDirectory(string path, string directory)
    {
        try
        {
            var fullPath = Path.GetFullPath(path);
            var prefix = Path.GetFullPath(directory).TrimEnd(Path.DirectorySeparatorChar) +
                Path.DirectorySeparatorChar;
            return fullPath.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception exception) when (
            exception is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return false;
        }
    }

    private static string ExecutablePath(string executablePath)
    {
        if (executablePath == null) throw new ArgumentNullException(nameof(executablePath));
        if (string.IsNullOrWhiteSpace(executablePath)) throw new ArgumentException(nameof(executablePath));
        return Path.GetFullPath(executablePath.Trim());
    }

    internal static string FormatCommand(string executablePath, bool silent)
    {
        var command = $"\"{ExecutablePath(executablePath)}\"";
        return silent ? $"{command} --silent" : command;
    }
}
