using Microsoft.Win32;
using OpenSynapse.Core.Storage;
using OpenSynapse.Windows.Lifecycle;
using System;
using System.Collections.Generic;
using System.IO;
using System.Web.Script.Serialization;

namespace OpenSynapse.Setup;

internal static class UserIntegration
{
    private const string Enabled = "StartWithWindows";
    private const string Silent = "StartSilent";

    internal static StartupIntent Resolve(object registration, Dictionary<string, object> settings)
    {
        var silent = false;
        if (registration != null && (registration is not string value ||
            !WindowsStartupManager.TryParseRegistration(value, out var path, out silent) ||
            !string.Equals(Path.GetFileName(path), "OpenSynapse.App.exe", StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(Path.GetFileName(path), "OpenSynapse.exe", StringComparison.OrdinalIgnoreCase)))
            return StartupIntent.Unknown;
        var enabled = registration != null;
        if (settings.TryGetValue(Enabled, out var intent) && intent != null)
        {
            if (intent is not bool on) return StartupIntent.Unknown;
            enabled = on;
            if (settings.TryGetValue(Silent, out var quiet) && quiet is not bool) return StartupIntent.Unknown;
            silent = quiet is true;
        }
        return !enabled ? StartupIntent.Off : silent ? StartupIntent.Silent : StartupIntent.On;
    }

    private static Dictionary<string, object> Read(string path)
    {
        try { RequirePlain(File.GetAttributes(path)); }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return new Dictionary<string, object>();
        }
        return new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(File.ReadAllText(path))
            ?? throw new InvalidDataException("无法读取启动设置。");
    }

    internal static void SaveIntent(string path, StartupIntent intent)
    {
        if (intent == StartupIntent.Unknown) return;
        var settings = Read(path);
        if (settings.Count == 0 && intent == StartupIntent.Off) return;
        var enabled = intent != StartupIntent.Off;
        var silent = intent == StartupIntent.Silent;
        if (settings.TryGetValue(Enabled, out var old) && Equals(old, enabled) &&
            settings.TryGetValue(Silent, out var quiet) && Equals(quiet, silent)) return;
        settings[Enabled] = enabled;
        settings[Silent] = silent;
        var temporary = path + ".tmp-" + Guid.NewGuid().ToString("N");
        Directory.CreateDirectory(Path.GetDirectoryName(path));
        try
        {
            using (var writer = new StreamWriter(new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None)))
                writer.Write(new JavaScriptSerializer().Serialize(settings));
            if (File.Exists(path)) File.Replace(temporary, path, null);
            else File.Move(temporary, path);
        }
        finally { File.Delete(temporary); }
    }

    internal static void RequirePlain(FileAttributes attributes)
    {
        if ((attributes & FileAttributes.ReparsePoint) != 0)
            throw new IOException("设置目录含链接，已停止处理。");
    }

#if !PREVIEW
    private static string DataRoot()
    {
        var path = AppDataPaths.ProductionRoot;
        if (!Path.IsPathRooted(path)) throw new IOException("无法确认本地设置目录。");
        for (var directory = new DirectoryInfo(path); directory != null; directory = directory.Parent)
            if (directory.Exists) RequirePlain(directory.Attributes);
        return path;
    }

    public static StartupIntent ReadStartup(string folder)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(WindowsStartupManager.RunKeyPath);
            var value = key?.GetValue(WindowsStartupManager.ValueName);
            if (value is string command && WindowsStartupManager.TryParseRegistration(command, out var path, out _) &&
                File.Exists(path) && !Path.GetFullPath(path).StartsWith(folder + "\\", StringComparison.OrdinalIgnoreCase))
                return StartupIntent.Unknown;
            return Resolve(value, Read(Path.Combine(DataRoot(), "behavior.json")));
        }
        catch (Exception) { return StartupIntent.Unknown; }
    }

    // Only called after MSI commits. Personal integration errors never change its outcome.
    public static string Complete(WizardContext context, StartupIntent intent, bool delete)
    {
        if (!context.Personal || !SetupAccount.IsInteractiveUser()) return "无法确认登录账户，未修改个人设置。";
        if (!context.Uninstall && intent == StartupIntent.Unknown) return "未能确认开机启动设置，未覆盖原设置。";
        var message = "";
        try
        {
            if (context.Uninstall)
            {
                using var run = Registry.CurrentUser.OpenSubKey(WindowsStartupManager.RunKeyPath);
                if (run?.GetValue(WindowsStartupManager.ValueName) is string command &&
                    WindowsStartupManager.TryParseRegistration(command, out var target, out _) &&
                    Path.GetFullPath(target).StartsWith(context.Folder + "\\", StringComparison.OrdinalIgnoreCase))
                    WindowsStartupManager.Remove();
            }
            else
            {
                var app = Path.Combine(context.Folder, @"current\OpenSynapse.App.exe");
                if (!File.Exists(app)) return "未找到应用，请重启后在设置中确认开机启动。";
                SaveIntent(Path.Combine(DataRoot(), "behavior.json"), intent);
                WindowsStartupManager.EnsureRegistration(intent != StartupIntent.Off, intent == StartupIntent.Silent, app);
            }
        }
        catch (Exception) { message = "未能更新开机启动设置。"; }
        if (context.DeleteSettings(!delete))
        {
            try
            {
                var root = new DirectoryInfo(DataRoot());
                if (root.Exists) DeletePlain(root);
            }
            catch (Exception) { message += "未完全清理设置，请检查 " + AppDataPaths.ProductionRoot; }
        }
        return message;
    }

    private static void DeletePlain(DirectoryInfo directory)
    {
        RequirePlain(directory.Attributes);
        foreach (var entry in directory.EnumerateFileSystemInfos())
        {
            RequirePlain(entry.Attributes);
            if (entry is DirectoryInfo child) DeletePlain(child);
            else entry.Delete();
        }
        directory.Delete();
    }
#endif
}
