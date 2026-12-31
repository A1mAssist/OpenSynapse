using Microsoft.Win32;
using OpenSynapse.Windows.Lifecycle;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace OpenSynapse.Setup;

internal sealed class MsiPackage
{
    private const string Arp = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall";
    private const string Name = "OpenSynapse";
    // The machine product family is stable across Velopack builds. ProductCode is not.
    private const string Family = "{AF3FAFD9-93E3-53D1-B3D0-DA319DEC5FD9}";
    public string Code { get; private set; }
    public Version Version { get; private set; }
    public string Folder { get; private set; }
    public bool LegacyClose { get; private set; }

    public static MsiPackage Read(string path, string expectedCode, Version expectedVersion = null)
    {
        var properties = Properties(path, out var legacyClose);
        string Get(string key) => properties.TryGetValue(key, out var value) ? value : null;
        if (Get("ProductName") != Name || Get("UpgradeCode") != Family ||
            Get("ApplicationFolderName") != Name || Get("ALLUSERS") != "1" ||
            properties.ContainsKey("MSIINSTALLPERUSER") ||
            !Guid.TryParseExact(Get("ProductCode"), "B", out var product) || product == Guid.Empty ||
            !Guid.TryParseExact(expectedCode, "B", out var expected) || product != expected ||
            !Version.TryParse(Get("ProductVersion"), out var version) || version.Build < 0 ||
            expectedVersion != null && !SameRelease(version, expectedVersion))
            throw new InvalidDataException("安装包的产品、版本或安装范围不匹配，请重新下载安装包。");
        return new MsiPackage { Code = product.ToString("B").ToUpperInvariant(), Version = version, LegacyClose = legacyClose };
    }

    private static bool SameRelease(Version a, Version b) => a.ToString(3) == b.ToString(3) &&
        Math.Max(0, a.Revision) == Math.Max(0, b.Revision);

    internal static Version NewerDisplayVersion(Version current, string value) =>
        Version.TryParse(value?.Split('-', '+')[0], out var candidate) && candidate.CompareTo(current) > 0
            ? candidate : current;

    public static MsiPackage Installed()
    {
        MsiPackage installed = null;
        var legacyClose = false;
        string location = null;
        string cache = null;
        Version display = null;
        foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
        {
            using var hive = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view);
            using var root = hive.OpenSubKey(Arp);
            if (root == null) continue;
            foreach (var id in root.GetSubKeyNames())
            {
                var arp = id == "MSI:" + Name;
                if (!arp && !Guid.TryParseExact(id, "B", out _)) continue;
                using var key = root.OpenSubKey(id);
                if (key?.GetValue("DisplayName") as string != Name) continue;
                if (arp)
                {
                    var path = key.GetValue("InstallLocation") as string;
                    if (!string.IsNullOrWhiteSpace(path)) location ??= path;
                    display = NewerDisplayVersion(display, key.GetValue("DisplayVersion") as string);
                    continue;
                }
                if (!Equals(key.GetValue("WindowsInstaller"), 1)) continue;
                var cached = new StringBuilder(1024);
                var size = (uint)cached.Capacity;
                var status = MsiGetProductInfoEx(id, null, 4, "LocalPackage", cached, ref size);
                if (status == 1605) continue; // Orphaned uninstall key, not a registered machine product.
                Check(status);
                var product = Read(cached.ToString(), id);
                legacyClose |= product.LegacyClose;
                product.Folder = key.GetValue("InstallLocation") as string;
                if (installed == null || product.Version > installed.Version)
                {
                    installed = product;
                    cache = cached.ToString();
                }
            }
        }
        if (installed == null)
        {
            if ((location != null || display != null) && !IsOrphan(location, MachineUninstall.Folder))
                throw new InvalidDataException("缺少 Windows Installer 产品记录，请先修复原安装。");
            return null;
        }
        installed.LegacyClose = legacyClose;
        installed.Folder = ResolveFolder(installed.Folder, location, () => RegisteredFolder(cache, installed.Code));
        // In-app updates can be newer than the cached MSI.
        if (display != null && display.Build >= 0 && display > installed.Version) installed.Version = display;
        return installed;
    }

    internal static string ResolveFolder(string product, string entry, Func<string> registeredFolder) =>
        !string.IsNullOrWhiteSpace(product) ? product : !string.IsNullOrWhiteSpace(entry) ? entry : registeredFolder();

    internal static bool IsOrphan(string location, string folder)
    {
        if (location != null && !SameFolder(location, folder)) return false;
        try
        {
            if ((File.GetAttributes(folder) & FileAttributes.ReparsePoint) != 0) return false;
            using var entries = Directory.EnumerateFileSystemEntries(folder).GetEnumerator();
            return !entries.MoveNext();
        }
        catch (FileNotFoundException) { return true; }
        catch (DirectoryNotFoundException) { return true; }
    }

    // Older bundles wrote InstallLocation only to Velopack's separate uninstall entry.
    // Ask Windows Installer for this verified product's root file key paths, even if files were removed.
    private static string RegisteredFolder(string cache, string code)
    {
        Check(MsiOpenDatabase(cache, IntPtr.Zero, out var db));
        uint view = 0;
        try
        {
            Check(MsiDatabaseOpenView(db, "SELECT `File`.`FileName`, `Component`.`ComponentId` FROM `File`, `Component` " +
                "WHERE `Component`.`Component` = `File`.`Component_` AND `Component`.`KeyPath` = `File`.`File` " +
                "AND `Component`.`Directory_` = 'INSTALLFOLDER'", out view));
            Check(MsiViewExecute(view, 0));
            while (true)
            {
                var status = MsiViewFetch(view, out var record);
                if (status == 259) return null;
                Check(status);
                try
                {
                    var file = Field(record, 1);
                    var path = new StringBuilder(1024);
                    var size = (uint)path.Capacity;
                    var state = MsiGetComponentPathEx(code, Field(record, 2), null, 4, path, ref size);
                    if (state is not (2 or 3) || path.Length == 0) continue; // ABSENT or LOCAL, machine context only.
                    var keyPath = path.ToString();
                    if (string.Equals(Path.GetFileName(keyPath), file.Substring(file.LastIndexOf('|') + 1), StringComparison.OrdinalIgnoreCase))
                        return Path.GetDirectoryName(keyPath);
                }
                finally { MsiCloseHandle(record); }
            }
        }
        finally
        {
            if (view != 0) MsiCloseHandle(view);
            MsiCloseHandle(db);
        }
    }

    private static bool SameFolder(string path, string folder) =>
        string.Equals(path?.TrimEnd('\\', '/'), folder, StringComparison.OrdinalIgnoreCase);

    internal static string Blocked(bool uninstall, string folder, string previousFolder,
        string previousCode, Version previousVersion, string code, Version target)
    {
        if (previousCode == null) return uninstall ? "找不到已安装的 OpenSynapse。" : null;
        if (!SameFolder(previousFolder, folder)) return "无法确认原安装位置。请用原版安装包修复后重试，无需删除个人设置。";
        if (uninstall) return null;
        if (previousVersion > target && !SameRelease(previousVersion, target)) return "已安装更新版本，不能降级。";
        return string.Equals(code, previousCode, StringComparison.OrdinalIgnoreCase) ? "此版本已经安装，无需重复安装。" : null;
    }

    private static Dictionary<string, string> Properties(string path, out bool legacyClose)
    {
        var result = new Dictionary<string, string>();
        Check(MsiOpenDatabase(path, IntPtr.Zero, out var db));
        uint view = 0;
        try
        {
            // RemoveExistingProducts also executes the cached MSI's action. Older versions close by name alone.
            Check(MsiDatabaseOpenView(db, "SELECT `Target` FROM `CustomAction` WHERE `Action` = 'CloseOpenSynapseApp'", out view));
            Check(MsiViewExecute(view, 0));
            var found = MsiViewFetch(view, out var action);
            legacyClose = false;
            if (found != 259)
            {
                Check(found);
                try { legacyClose = !Field(action, 1).Contains("ExecutablePath LIKE"); }
                finally { MsiCloseHandle(action); }
            }
            MsiCloseHandle(view);
            Check(MsiDatabaseOpenView(db, "SELECT `Property`, `Value` FROM `Property`", out view));
            Check(MsiViewExecute(view, 0));
            while (true)
            {
                var status = MsiViewFetch(view, out var record);
                if (status == 259) return result;
                Check(status);
                try { result.Add(Field(record, 1), Field(record, 2)); }
                finally { MsiCloseHandle(record); }
            }
        }
        finally
        {
            if (view != 0) MsiCloseHandle(view);
            MsiCloseHandle(db);
        }
    }

    private static string Field(uint record, uint index)
    {
        var length = MsiRecordDataSize(record, index) + 1;
        var value = new StringBuilder(checked((int)length));
        Check(MsiRecordGetString(record, index, value, ref length));
        return value.ToString();
    }

    internal static void Check(uint code)
    {
        if (code != 0) throw new Win32Exception((int)code);
    }

    [DllImport("msi.dll", CharSet = CharSet.Unicode)]
    private static extern int MsiGetComponentPathEx(string product, string component, string sid, uint context, StringBuilder path, ref uint size);
    [DllImport("msi.dll", CharSet = CharSet.Unicode)]
    private static extern uint MsiGetProductInfoEx(string product, string sid, uint context, string property, StringBuilder value, ref uint size);
    [DllImport("msi.dll", CharSet = CharSet.Unicode)]
    private static extern uint MsiOpenDatabase(string path, IntPtr mode, out uint db);
    [DllImport("msi.dll", CharSet = CharSet.Unicode)]
    private static extern uint MsiDatabaseOpenView(uint db, string query, out uint view);
    [DllImport("msi.dll")]
    private static extern uint MsiViewExecute(uint view, uint record);
    [DllImport("msi.dll")]
    private static extern uint MsiViewFetch(uint view, out uint record);
    [DllImport("msi.dll")]
    private static extern uint MsiRecordDataSize(uint record, uint index);
    [DllImport("msi.dll", CharSet = CharSet.Unicode)]
    private static extern uint MsiRecordGetString(uint record, uint field, StringBuilder value, ref uint size);
    [DllImport("msi.dll")]
    private static extern uint MsiCloseHandle(uint handle);
}
