using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace OpenSynapse.Setup;

// The MSI worker publishes a single value for the wizard's existing render loop.
internal sealed class MsiProgress
{
    private long _total;
    private long _completed;
    private int _perAction;
    private volatile int _percent = -1;
    private readonly Queue<string> _history = new Queue<string>();
    private readonly bool _uninstall;
    private bool _planning;
    private bool _rollback;
    private string _action;
    private string _description;
    private volatile string _stage = "正在准备安装";
    private volatile string _detail = "正在检查安装环境";
    internal MsiProgress(bool uninstall = false, string log = null) { _uninstall = uninstall; Log = log; }
    internal int Percent => _percent;
    internal string Log { get; }
    internal string DiagnosticLog => Log == null ? null : Path.ChangeExtension(Log, "wizard.log");
    internal string Stage => _stage;
    internal string Detail => _detail;
    internal string Action => _action;
    internal string History { get { lock (_history) return string.Join(Environment.NewLine, _history); } }
    internal string Latest
    {
        get
        {
            lock (_history)
            {
                string latest = null;
                foreach (var line in _history) latest = line;
                return latest;
            }
        }
    }

    internal void Report(string stage, string detail = null, bool resetProgress = true)
    {
        if (resetProgress) _percent = -1;
        if (resetProgress) _action = null;
        _stage = stage;
        _detail = detail ?? stage;
        Note(stage + (detail == null ? "" : " · " + detail));
    }

    internal void Note(string message)
    {
        if (string.IsNullOrWhiteSpace(message)) return;
        var line = DateTime.Now.ToString("HH:mm:ss.fff") + "  " + message;
        lock (_history)
        {
            _history.Enqueue(line);
            while (_history.Count > 100) _history.Dequeue();
            if (DiagnosticLog == null) return;
            try { File.AppendAllText(DiagnosticLog, line + Environment.NewLine); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    internal void ActionStart(string action = null, string description = null)
    {
        _perAction = 0;
        if (action == null) return;
        _action = action;
        _description = description;
        ReportAction();
    }

    private void ReportAction()
    {
        var stage = _rollback ? "正在回滚更改" : _planning ? "正在准备安装事务" : _action switch
        {
            "FindRelatedProducts" => "正在检测已有版本",
            "CostInitialize" or "FileCost" or "CostFinalize" => "正在检查磁盘空间",
            "LaunchConditions" or "InstallValidate" or "ValidateProductID" => "正在验证安装环境",
            "InstallInitialize" => "正在准备安装更改",
            "RemoveExistingProducts" => "正在卸载旧版本",
            "RemoveFiles" or "RemoveFolders" => _uninstall ? "正在移除程序文件" : "正在移除旧版文件",
            "InstallFiles" or "MoveFiles" or "DuplicateFiles" => "正在复制程序文件",
            "InstallOpenSynapseService" or "InstallServices" => "正在注册后台服务",
            "StartServices" => "正在启动后台服务",
            "DeleteServices" => "正在移除后台服务",
            "StopServices" => "正在停止后台服务",
            "CloseOpenSynapseApp" or "CloseOpenSynapseForUninstall" => "正在关闭应用并停止后台服务",
            "SnapshotOpenSynapseObjects" => "正在保存后台服务和任务状态",
            "RollbackOpenSynapseObjects" => "正在恢复后台服务和任务状态",
            "CommitOpenSynapseObjects" => "正在移除后台服务和任务",
            "SetInstallHookData" => "正在准备应用系统集成",
            "SetUninstallHookData" => "正在准备卸载回调",
            "InstallHookDeferred" => "正在配置应用系统集成",
            "UninstallHookDeferred" => "正在清理应用系统集成",
            "CreateShortcuts" => "正在创建快捷方式",
            "SetOpenSynapseLocation" or "PatchChannelDeferred" or "RegisterProduct" or "WriteRegistryValues" or
            "PublishFeatures" or "PublishProduct" or "RegisterUser" => "正在注册应用",
            "InstallFinalize" => "正在提交安装更改",
            _ => _uninstall ? "正在处理卸载事务" : "正在处理安装事务"
        };
        Report(stage, _action + (string.IsNullOrWhiteSpace(_description) ? "" : " · " + _description), resetProgress: false);
    }
    internal void ActionData(string detail = null)
    {
        if (!string.IsNullOrWhiteSpace(detail)) _detail = _action + " · " + detail;
        if (_perAction > 0) Update(2, _perAction);
    }

    internal void Update(int kind, int ticks, int flag = 0, int phase = 0)
    {
        switch (kind)
        {
            case 0: // Reset. Script generation and rollback are not forward execution.
                _planning = phase != 0;
                _rollback = flag != 0;
                _total = flag == 0 && phase == 0 ? ticks : 0;
                _completed = _perAction = 0;
                if (_action != null) ReportAction();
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
        const uint messages = 0x02000000 | 0x1000 | 0x400 | 0x200 | 0x100 | 0x20 | 0x7;
        Handler callback = (_, message, record) =>
        {
            switch (message >> 24)
            {
                case 0: case 1: case 2:
                    progress.Note("MSI message " + (message >> 24) + ": " + MessageText(record));
                    break;
                case 5: case 25:
                    progress.Report("正在等待占用文件的程序退出", RecordText(record, 1));
                    break;
                case 8: progress.ActionStart(RecordText(record, 1), RecordText(record, 2)); break;
                case 9: progress.ActionData(RecordText(record, 1)); break;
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

    private static string RecordText(uint record, uint field)
    {
        if (record == 0) return null;
        uint length = 0;
        var result = MsiRecordGetString(record, field, null, ref length);
        if (result != 0 && result != 234 || length > 65535) return null;
        var text = new StringBuilder((int)++length);
        return MsiRecordGetString(record, field, text, ref length) == 0 ? text.ToString() : null;
    }

    private static string MessageText(uint record)
    {
        uint length = 0;
        var result = MsiFormatRecord(0, record, null, ref length);
        if ((result == 0 || result == 234) && length <= 65535)
        {
            var text = new StringBuilder((int)++length);
            if (MsiFormatRecord(0, record, text, ref length) == 0) return text.ToString();
        }
        return RecordText(record, 0) ?? RecordText(record, 1);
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
    [DllImport("msi.dll", CharSet = CharSet.Unicode)]
    private static extern uint MsiRecordGetString(uint record, uint field, StringBuilder text, ref uint size);
    [DllImport("msi.dll", CharSet = CharSet.Unicode)]
    private static extern uint MsiFormatRecord(uint install, uint record, StringBuilder text, ref uint size);
    [DllImport("msi.dll")]
    private static extern uint MsiSetInternalUI(uint level, IntPtr window);
    [DllImport("msi.dll")]
    private static extern uint MsiSetExternalUIRecord(Handler callback, uint messages, IntPtr context, IntPtr previous);
#endif
}
