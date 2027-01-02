using Microsoft.Win32.SafeHandles;
using System;
using System.Diagnostics;
using System.IO;
using System.Management;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace OpenSynapse.Setup;

internal sealed class SetupShutdown
{
    private readonly string _folder;
    private readonly int _session;
    private readonly bool _legacyClose;
    private string _blocked;
    private bool _otherApp;
    private int _app;
    private string _pending;

    internal SetupShutdown(string folder, int session, bool legacyClose)
    {
        _folder = folder;
        _session = session;
        _legacyClose = legacyClose;
    }

    private static bool IsAppPath(string folder, string path) =>
        string.Equals(path, Path.Combine(folder, @"current\OpenSynapse.App.exe"), StringComparison.OrdinalIgnoreCase) ||
        string.Equals(path, Path.Combine(folder, "OpenSynapse.App.exe"), StringComparison.OrdinalIgnoreCase);

    internal void Observe(int pid, string name, string path, string command, int session,
        Func<int, (string Path, bool Exited)> readPath = null)
    {
        const StringComparison ignoreCase = StringComparison.OrdinalIgnoreCase;
        var app = name.Equals("OpenSynapse.App.exe", ignoreCase);
        var broker = name.Equals("OpenSynapse.ChromaBroker.exe", ignoreCase);
        var update = name.Equals("Update.exe", ignoreCase);
        if (string.IsNullOrWhiteSpace(path))
        {
            var actual = (readPath ?? ReadProcessPath)(pid);
            if (actual.Exited) return;
            path = actual.Path;
        }
        var local = !string.IsNullOrWhiteSpace(path) && Path.GetFullPath(path).StartsWith(_folder + "\\", ignoreCase);
        if (update && (local || command?.IndexOf("--rootDir \"" + _folder + "\"", ignoreCase) >= 0))
        {
            _blocked = "OpenSynapse 正在更新，请等待更新完成后重试。";
            return;
        }
        if (string.IsNullOrWhiteSpace(path))
        {
            _blocked = "无法确认 " + name + " 的运行位置，请稍后重试。";
            return;
        }
        if (!local)
        {
            if (app && session == _session) _otherApp = true;
            if (_legacyClose && !update) _blocked = "旧版卸载程序无法区分其他副本，请保存并退出其他 OpenSynapse 后重试。";
            return;
        }
        if (session == 0 && (broker || app && command?.Contains(" --open-synapse-service") == true) ||
            app && command?.Contains(" --macro-agent") == true) return;
        if (!app) { _pending = name; return; }
        if (session != _session || _app != 0 || !IsAppPath(_folder, path))
            _blocked = "其他会话或副本正在使用 OpenSynapse，请保存并退出后重试。";
        else _app = pid;
    }

    internal static (string Path, bool Exited) ReadProcessPath(int pid)
    {
        // WMI may omit ExecutablePath; query the image without reading process modules.
        using var process = OpenProcess(0x101000, false, pid); // QUERY_LIMITED_INFORMATION | SYNCHRONIZE
        if (process.IsInvalid) return (null, Marshal.GetLastWin32Error() == 87); // PID no longer exists.
        if (WaitForSingleObject(process, 0) == 0) return (null, true);
        var buffer = new StringBuilder(32768);
        var length = (uint)buffer.Capacity;
        var path = QueryFullProcessImageName(process, 0, buffer, ref length) ? buffer.ToString() : null;
        return (path, WaitForSingleObject(process, 0) == 0);
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern SafeProcessHandle OpenProcess(uint access, bool inherit, int pid);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool QueryFullProcessImageName(SafeProcessHandle process, uint flags, StringBuilder path, ref uint length);

    [DllImport("kernel32.dll")]
    private static extern uint WaitForSingleObject(SafeProcessHandle process, uint milliseconds);

    internal static string Wait(bool installed, Func<SetupShutdown> scan, Action<int> request, CancellationToken token)
    {
        var clock = Stopwatch.StartNew();
        var requested = 0;
        while (true)
        {
            token.ThrowIfCancellationRequested();
            var state = scan(); // Check the entire snapshot for an updater before signaling any window.
            if (state._blocked != null) return state._blocked;
            if (state._app == 0 && state._pending == null) return null;
            if (!installed) return "安装目录仍在使用中，请稍后重试。";
            if (state._app != 0)
            {
                if (state._otherApp || requested != 0 && requested != state._app)
                    return "检测到其他 OpenSynapse 实例，请稍后重试。";
                if (requested == 0)
                {
                    token.ThrowIfCancellationRequested();
                    requested = state._app;
                    request(requested);
                }
                if (clock.ElapsedMilliseconds >= 25000)
                    return "OpenSynapse 尚未退出，请检查是否有待保存的编辑，确认后重试。";
            }
            else if (clock.ElapsedMilliseconds >= 30000)
                return state._pending + " 尚未退出，请等待后台任务结束后重试。";
            token.WaitHandle.WaitOne(250);
        }
    }

#if !PREVIEW
    internal static string Prepare(string folder, MsiPackage installed, CancellationToken token)
    {
        using var self = Process.GetCurrentProcess();
        using var search = new ManagementObjectSearcher("SELECT ProcessId,Name,ExecutablePath,CommandLine,SessionId FROM Win32_Process WHERE " +
            "Name='OpenSynapse.App.exe' OR Name='OpenSynapse.exe' OR Name='OpenSynapse.RecoveryHost.exe' OR " +
            "Name='OpenSynapse.ChromaBroker.exe' OR Name='OpenSynapse.ThxHelper.exe' OR Name='OpenSynapse.XtuHelper.exe' OR Name='Update.exe'");
        return Wait(installed != null, () =>
        {
            var state = new SetupShutdown(folder, self.SessionId, installed?.LegacyClose == true);
            using var matches = search.Get();
            foreach (ManagementObject process in matches)
            {
                using (process)
                    state.Observe((int)(uint)process["ProcessId"], (string)process["Name"], process["ExecutablePath"] as string,
                        process["CommandLine"] as string, (int)(uint)process["SessionId"]);
            }
            return state;
        }, pid => RequestExit(pid, folder, self.SessionId), token);
    }

    private static void RequestExit(int pid, string folder, int session)
    {
        try
        {
            using var app = Process.GetProcessById(pid);
            if (app.HasExited || app.SessionId != session) return;
            var image = ReadProcessPath(pid);
            if (image.Exited || !IsAppPath(folder, image.Path)) return;
            // Local\OpenSynapse.Shutdown follows the tray's save/exit path. A canceled edit must never be killed.
            if (EventWaitHandle.TryOpenExisting(@"Local\OpenSynapse.Shutdown", out var signal))
            {
                using (signal) { if (!app.HasExited) signal.Set(); }
            }
            else if (!app.HasExited) app.CloseMainWindow(); // Legacy UI without a shutdown channel.
        }
        catch (ArgumentException) { } // Exited between the snapshot and opening the process.
        catch (InvalidOperationException) { } // The next scan confirms the exit.
    }
#endif
}
