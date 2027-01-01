#if !PREVIEW
using OpenSynapse.Windows.Lifecycle;
using System;
using System.IO;
using System.Linq;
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
                context.Desktop = installed != null &&
                    (!context.Personal || UserIntegration.ReadDesktopShortcut() != false);
            }
            return session;
        }
        catch { session.Dispose(); throw; }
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

    public static InstallResult Run(WizardContext context, bool desktop, StartupIntent intent, bool delete, CancellationToken token, MsiProgress progress)
    {
        using var operation = new Mutex(false, SetupAccount.WizardSession, out var created);
        if (!created) return new InstallResult(false, "另一个 OpenSynapse 向导正在运行，请稍后重试。");
        token.ThrowIfCancellationRequested();
        progress.Report("正在检查安装环境", "目标：" + Folder);
        var installed = MsiPackage.Installed();
        progress.Note("已安装产品：" + (installed?.Code ?? "无") + "；记录位置：" + (installed?.Folder ?? "无"));
        var blocked = context.Blocked ?? CheckState(context, installed);
        if (blocked == null)
        {
            progress.Report("正在关闭运行中的 OpenSynapse", "等待应用保存编辑并退出；不会强制结束应用");
            blocked = SetupShutdown.Prepare(Folder, installed, token);
        }
        if (blocked != null) return new InstallResult(false, blocked);
        token.ThrowIfCancellationRequested();
        var log = progress.Log ?? Path.Combine(Path.GetTempPath(), "OpenSynapseSetup-" + Guid.NewGuid().ToString("N") + ".log");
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
            progress.Report("正在启动 Windows Installer", context.Uninstall ? "产品：" + context.PreviousCode : "安装包：" + context.Msi);
            result = MsiOperation.Execute(context, desktop, log, token, progress);
            progress.Note("Windows Installer 返回：" + result.Code + "；成功：" + result.Success);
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
            progress.Note("卸载器清理：" + ex);
        }
        progress.Report("正在保存个人设置", "处理快捷方式、开机启动和个人设置");
        var message = UserIntegration.Complete(context, intent, desktop, delete, progress);
        if (!string.IsNullOrWhiteSpace(message)) progress.Note(message);
        return new InstallResult(true, result.Message + message, result.Code, log, restart: result.Restart);
    }

    public static void LaunchFromDesktop(string folder)
    {
        var app = Path.Combine(folder, @"current\OpenSynapse.App.exe");
        if (!File.Exists(app)) throw new FileNotFoundException("安装已完成，但未找到程序文件：" + app, app);
        // Ask the interactive desktop to launch instead of inheriting the elevated installer's token.
        dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("Shell.Application", true));
        object location = 0, root = null;
        int handle;
        dynamic desktop = shell.Windows().FindWindowSW(ref location, ref root, 8, out handle, 1);
        if (desktop == null) throw new InvalidOperationException("未取得当前登录用户的桌面。请从开始菜单打开 OpenSynapse。");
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
