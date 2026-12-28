#if !PREVIEW
using OpenSynapse.Windows.Lifecycle;
using System;
using System.IO;
using System.Linq;
using System.Management;
using System.Reflection;
using System.Threading;

namespace OpenSynapse.Setup;

internal sealed class MachineInstall : IDisposable
{
    private static readonly string Programs = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
    private static readonly string Folder = MachineUninstall.Folder;
    // Keep the MSI and the running uninstaller on the protected installation volume, even when TEMP is on D:.
    private static readonly string Work = Path.Combine(Programs, "OpenSynapse.Setup");
    private static readonly Assembly Assembly = typeof(MachineInstall).Assembly;
    public WizardContext Context { get; } = new WizardContext { Folder = Folder };

    public static MachineInstall Open(bool uninstall)
    {
        var session = new MachineInstall();
        try
        {
            var context = session.Context;
#if UNINSTALLER
            if (!string.Equals(Assembly.Location, MachineUninstall.Executable, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("请从 Windows 设置的“已安装的应用”中卸载 OpenSynapse。");
            uninstall = true;
#endif
            context.Uninstall = uninstall;
            var installed = MsiPackage.Installed();
            context.PreviousCode = installed?.Code;
            context.Upgrade = !uninstall && installed != null;
            context.Version = uninstall && installed != null ? installed.Version : Assembly.GetName().Version;
            if (!uninstall)
            {
                PrepareWork();
                context.Msi = Path.Combine(Work, Guid.NewGuid().ToString("N") + ".msi");
                using var payload = Assembly.GetManifestResourceStream("Payload.setup")
                    ?? throw new InvalidDataException("安装包缺少 MSI，请重新下载。");
                using (var output = new FileStream(context.Msi, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    payload.CopyTo(output);
                var code = Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().Single(x => x.Key == "ProductCode").Value;
                context.ProductCode = MsiPackage.Read(context.Msi, code, context.Version).Code;
            }
            context.Blocked = CheckState(context, installed);
            context.Personal = SetupAccount.IsInteractiveUser();
            if (!uninstall && context.Blocked == null)
            {
                context.Startup = context.Personal ? UserIntegration.ReadStartup(Folder) : StartupIntent.Unknown;
                context.Desktop = installed != null && (Shortcut(Environment.SpecialFolder.CommonDesktopDirectory) ||
                    context.Personal && Shortcut(Environment.SpecialFolder.DesktopDirectory));
            }
            return session;
        }
        catch { session.Dispose(); throw; }
    }

    private static bool Shortcut(Environment.SpecialFolder folder)
    {
        var path = Environment.GetFolderPath(folder);
        return path.Length != 0 && (File.Exists(Path.Combine(path, "OpenSynapse.lnk")) ||
            File.Exists(Path.Combine(path, "OpenSynapse.App.lnk")));
    }

    private static string CheckState(WizardContext context, MsiPackage installed)
    {
        if (context.PreviousCode != installed?.Code) return "安装状态已变化，请重新打开向导。";
        return MsiPackage.Blocked(context.Uninstall, Folder, installed?.Folder, installed?.Code,
            installed?.Version, context.ProductCode, context.Version);
    }

    private static void PrepareWork()
    {
        if (Programs.Length == 0 || (Directory.CreateDirectory(Work).Attributes & FileAttributes.ReparsePoint) != 0)
            throw new IOException("无法使用安装临时目录。");
        foreach (var file in Directory.EnumerateFiles(Work, "OpenSynapseUninstall-*.exe"))
        {
            if (!Guid.TryParseExact(Path.GetFileNameWithoutExtension(file).Substring("OpenSynapseUninstall-".Length), "N", out _)) continue;
            try { File.Delete(file); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    private static string Running()
    {
        using var search = new ManagementObjectSearcher("SELECT Name,ExecutablePath,CommandLine,SessionId FROM Win32_Process WHERE " +
            "Name='OpenSynapse.App.exe' OR Name='OpenSynapse.exe' OR Name='OpenSynapse.RecoveryHost.exe' OR " +
            "Name='OpenSynapse.ChromaBroker.exe' OR Name='OpenSynapse.ThxHelper.exe' OR Name='OpenSynapse.XtuHelper.exe' OR Name='Update.exe'");
        using var matches = search.Get();
        foreach (ManagementObject process in matches)
        {
            using (process)
            {
                var name = process["Name"] as string;
                var path = process["ExecutablePath"] as string;
                if (string.IsNullOrWhiteSpace(path)) return "无法确认 " + name + " 的运行位置，请稍后重试。";
                if (!Path.GetFullPath(path).StartsWith(Folder + "\\", StringComparison.OrdinalIgnoreCase)) continue;
                // The existing MSI action stops the machine service and scheduled macro agent.
                if (name == "OpenSynapse.App.exe" && process["CommandLine"] is string command &&
                    (command.Contains(" --macro-agent") || Equals(process["SessionId"], 0u) && command.Contains(" --open-synapse-service"))) continue;
                return name == "OpenSynapse.App.exe" || name == "OpenSynapse.exe"
                    ? "请从托盘退出 OpenSynapse，等待设置保存后重试。" : name + " 仍在运行，请等待后台任务结束后重试。";
            }
        }
        return null;
    }

    public static InstallResult Run(WizardContext context, bool desktop, StartupIntent intent, bool delete, CancellationToken token)
    {
        using var operation = new Mutex(false, SetupAccount.WizardSession, out var created);
        if (!created) return new InstallResult(false, "另一个 OpenSynapse 向导正在运行，请稍后重试。");
        var blocked = context.Blocked ?? CheckState(context, MsiPackage.Installed()) ?? Running();
        if (blocked != null) return new InstallResult(false, blocked);
        token.ThrowIfCancellationRequested();
        var log = Path.Combine(Path.GetTempPath(), "OpenSynapseSetup-" + Guid.NewGuid().ToString("N") + ".log");
        UninstallMove move = null;
        var success = false;
        InstallResult result;
        try
        {
            if (context.Uninstall && Assembly.Location.StartsWith(Folder + "\\", StringComparison.OrdinalIgnoreCase))
            {
                PrepareWork();
                Directory.SetCurrentDirectory(Environment.SystemDirectory);
                var current = new UninstallMove(Assembly.Location, Work);
                current.StepAside();
                move = current;
            }
            result = MsiOperation.Execute(context, desktop, log, token);
            success = result.Success;
        }
        finally
        {
            if (!success) move?.ReturnHome();
        }
        if (!success) return result;
        try { move?.ScheduleDelete(); }
        catch (Exception ex)
        {
            try { File.AppendAllText(log, Environment.NewLine + "Uninstaller cleanup: " + ex.Message); }
            catch (Exception) { /* The product is already removed. */ }
        }
        var message = UserIntegration.Complete(context, intent, delete);
        return new InstallResult(true, result.Message + message, result.Code, log, restart: result.Restart);
    }

    public static void LaunchFromDesktop(string folder)
    {
        var app = Path.Combine(folder, @"current\OpenSynapse.App.exe");
        if (!File.Exists(app)) throw new FileNotFoundException();
        // Ask the interactive desktop to launch instead of inheriting the elevated installer's token.
        dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("Shell.Application", true));
        object location = 0, root = null;
        int handle;
        dynamic desktop = shell.Windows().FindWindowSW(ref location, ref root, 8, out handle, 1);
        desktop.Document.Application.ShellExecute(app, "", Path.GetDirectoryName(app), "open", 1);
    }

    public void Dispose()
    {
        try
        {
            if (Context.Msi == null) return;
            File.Delete(Context.Msi);
            Directory.Delete(Work);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
#endif
