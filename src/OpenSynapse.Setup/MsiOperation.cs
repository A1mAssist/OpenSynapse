using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;

namespace OpenSynapse.Setup;

// The MSI worker publishes a single value for the wizard's existing render loop.
internal sealed class MsiProgress
{
    private long _total;
    private long _completed;
    private int _perAction;
    private volatile int _percent = -1;
    internal int Percent => _percent;

    internal void ActionStart() => _perAction = 0;
    internal void ActionData()
    {
        if (_perAction > 0) Update(2, _perAction);
    }

    internal void Update(int kind, int ticks, int flag = 0, int phase = 0)
    {
        switch (kind)
        {
            case 0: // Reset. Script generation and rollback are not forward execution.
                _total = flag == 0 && phase == 0 ? ticks : 0;
                _completed = _perAction = 0;
                break;
            case 1: // Each ACTIONDATA record advances this action by the specified ticks.
                _perAction = flag == 1 ? ticks : 0;
                return;
            case 2 when ticks > 0 && _total > 0: _completed += ticks; break;
            case 3 when ticks > 0 && _total > 0: _total += ticks; break;
            default: return;
        }
        _percent = _total > 0 ? (int)Math.Min(99, 100 * _completed / _total) : -1;
    }
}

internal static class MsiOperation
{
    internal static string Arguments(bool desktop) => "REBOOT=ReallySuppress" + (desktop ? " DESKTOPSHORTCUT=1" : "");

    internal static int Respond(bool upgrade, bool canceled, uint message)
    {
        if (!upgrade && canceled) return 2; // IDCANCEL
        return (message >> 24) is 5 or 25 ? 1 : 0; // FilesInUse / RMFilesInUse
    }

    internal static InstallResult Result(uint code, bool uninstall, string log)
    {
        if (code == 0) return new InstallResult(true, null, log: log);
        if (code is 3010 or 1641) return new InstallResult(true, "请重启电脑以完成操作。", code, log, restart: true);
        var reason = code switch
        {
            1602 => "已取消。",
            1605 => "找不到已安装的产品，请刷新应用列表。",
            1618 => "另一个安装正在进行，请稍后重试。",
            1619 => "无法打开安装包，请重新下载。",
            1625 => "系统策略阻止了安装，请联系管理员。",
            1638 => "此产品已安装，无需重复安装。",
            1603 => Diagnose(log),
            _ => null
        };
        return new InstallResult(false, reason ?? (uninstall ? "卸载" : "安装") + $"失败（{code}），请查看日志。", code, log, code == 1602);
    }

    private static string Diagnose(string log)
    {
        try
        {
            foreach (var line in File.ReadLines(log))
            {
                if (line.Contains("Error 1925")) return "安装权限不足，请确认管理员权限。";
                if (line.Contains("Error 112.") || line.Contains("Error 1307")) return "磁盘空间不足，请先释放空间。";
                if (line.Contains("Error 1601")) return "Windows Installer 服务不可用，请重启后重试。";
                if (line.Contains("Error 1303") || line.Contains("Error 1304") || line.Contains("Error 1305"))
                    return "无法访问安装文件，请检查占用和文件夹权限。";
            }
        }
        catch (Exception) { /* Keep the original MSI error. */ }
        return null;
    }

#if !PREVIEW
    public static InstallResult Execute(WizardContext context, bool desktop, string log, CancellationToken token, MsiProgress progress)
    {
        const uint messages = 0x02000000 | 0x1000 | 0x400 | 0x200 | 0x100 | 0x20;
        Handler callback = (_, message, record) =>
        {
            switch (message >> 24)
            {
                case 8: progress.ActionStart(); break;
                case 9: progress.ActionData(); break;
                case 10 when record != 0:
                    var kind = MsiRecordGetInteger(record, 1);
                    progress.Update(kind, MsiRecordGetInteger(record, 2),
                        kind == 0 || kind == 1 ? MsiRecordGetInteger(record, 3) : 0,
                        kind == 0 ? MsiRecordGetInteger(record, 4) : 0);
                    break;
            }
            return Respond(context.Upgrade, token.IsCancellationRequested, message);
        };
        MsiPackage.Check(MsiEnableLog(0x1fff, log, 0));
        var previous = MsiSetInternalUI(2, IntPtr.Zero);
        uint code;
        try
        {
            MsiPackage.Check(MsiSetExternalUIRecord(callback, messages, IntPtr.Zero, IntPtr.Zero));
            code = context.Uninstall
                ? MsiConfigureProductEx(context.PreviousCode, 0, 2, Arguments(false)) // INSTALLSTATE_ABSENT
                : MsiInstallProduct(context.Msi, Arguments(desktop));
        }
        finally
        {
            MsiSetExternalUIRecord(null, 0, IntPtr.Zero, IntPtr.Zero);
            GC.KeepAlive(callback);
            MsiSetInternalUI(previous, IntPtr.Zero);
            MsiEnableLog(0, null, 0);
        }
        return Result(code, context.Uninstall, log);
    }

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int Handler(IntPtr context, uint message, uint record);

    [DllImport("msi.dll", CharSet = CharSet.Unicode)]
    private static extern uint MsiInstallProduct(string path, string command);
    [DllImport("msi.dll", CharSet = CharSet.Unicode)]
    private static extern uint MsiConfigureProductEx(string code, int level, int state, string command);
    [DllImport("msi.dll", CharSet = CharSet.Unicode)]
    private static extern uint MsiEnableLog(uint mode, string path, uint attributes);
    [DllImport("msi.dll")]
    private static extern int MsiRecordGetInteger(uint record, uint field);
    [DllImport("msi.dll")]
    private static extern uint MsiSetInternalUI(uint level, IntPtr window);
    [DllImport("msi.dll")]
    private static extern uint MsiSetExternalUIRecord(Handler callback, uint messages, IntPtr context, IntPtr previous);
#endif
}
