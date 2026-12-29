using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using Microsoft.Win32.SafeHandles;
using OpenSynapse.Windows.Audio;
using OpenSynapse.Windows.Input;

namespace OpenSynapse.Windows.DevicePacks;

/// <summary>One fixed helper, one mapping, no AppContainer capabilities or inherited application handles.</summary>
internal static class PackSdkSandbox
{
    private const int JobFlags = 0x2000 | 0x100 | 8; // Kill on close, process memory, active process count.
    private const int MemoryLimit = 256 * 1024 * 1024;

    internal static bool IsWorker()
    {
        // TokenIsAppContainer (29) and TokenCapabilities (30), with room for an empty TOKEN_GROUPS.
        return ProcessIntegrityLevel.Current() == 0x1000 &&
            GetTokenInformation(-4, 29, out var container, 4, out _) && container.Count == 1 &&
            GetTokenInformation(-4, 30, out var capabilities, Marshal.SizeOf<Groups>(), out _) && capabilities.Count == 0 &&
            QueryInformationJobObject(0, 9, out var limits, Marshal.SizeOf<Limits>(), 0) &&
            (limits.Flags & JobFlags) == JobFlags && limits.Active == 1 && limits.ProcessBytes == MemoryLimit;
    }

    internal static int Run(SafeMemoryMappedFileHandle mapping, CancellationToken cancellation)
    {
        if (ProcessIntegrityLevel.Current() != ProcessIntegrityLevel.Medium) throw new UnauthorizedAccessException("sdk.host");
        cancellation.ThrowIfCancellationRequested();
        using var job = CreateJobObjectW(0, null);
        Require(!job.IsInvalid);
        var limits = new Limits { Flags = JobFlags, Active = 1, ProcessBytes = MemoryLimit };
        Require(SetInformationJobObject(job, 9, in limits, Marshal.SizeOf<Limits>()));
        var name = $"OpenSynapse.Sdk.{Guid.NewGuid():N}";
        Marshal.ThrowExceptionForHR(CreateAppContainerProfile(name, name, name, 0, 0, out var sid));
        try
        {
            using var child = Start(job, mapping, sid);
            return Wait(child, job, cancellation);
        }
        finally
        {
            FreeSid(sid);
            Marshal.ThrowExceptionForHR(DeleteAppContainerProfile(name));
        }
    }

    private static int Wait(SafeProcessHandle child, SafeFileHandle job, CancellationToken cancellation)
    {
        using var stop = cancellation.Register(job.Dispose);
        var result = WaitForSingleObject(child, 4000);
        if (result == 258)
        {
            job.Dispose(); // KILL_ON_JOB_CLOSE. Do not reuse a timed-out mapping or helper.
            Require(WaitForSingleObject(child, 1000) == 0);
            throw new TimeoutException("sdk.deadline");
        }
        Require(result == 0);
        cancellation.ThrowIfCancellationRequested();
        Require(GetExitCodeProcess(child, out var code));
        return code;
    }

    private static SafeProcessHandle Start(SafeFileHandle job, SafeMemoryMappedFileHandle mapping, nint sid)
    {
        nint bytes = 0;
        _ = InitializeProcThreadAttributeList(0, 3, 0, ref bytes);
        var startup = new Startup { Size = Marshal.SizeOf<Startup>(), Attributes = Marshal.AllocHGlobal(bytes) };
        var initialized = false;
        var values = Marshal.AllocHGlobal(Marshal.SizeOf<SecurityCapabilities>() + 2 * IntPtr.Size);
        try
        {
            Require(InitializeProcThreadAttributeList(startup.Attributes, 3, 0, ref bytes));
            initialized = true;
            var directory = HelperDirectory(sid);
            var path = Path.Combine(directory, ThxAudioHelperProtocol.ExecutableName);
            // Only the temporary duplicate is inheritable, and only during creation, never while waiting.
            Require(DuplicateHandle(-1, mapping, -1, out var inherited, 6, true, 0));
            using var duplicate = inherited;
            var section = duplicate.DangerousGetHandle();
            Marshal.WriteIntPtr(values, section);
            Marshal.WriteIntPtr(values, IntPtr.Size, job.DangerousGetHandle());
            Marshal.StructureToPtr(new SecurityCapabilities { Sid = sid }, values + 2 * IntPtr.Size, false);
            Add(0x20002, values, IntPtr.Size); // HANDLE_LIST
            Add(0x2000D, values + IntPtr.Size, IntPtr.Size); // JOB_LIST, applied before code can run
            Add(0x20009, values + 2 * IntPtr.Size, Marshal.SizeOf<SecurityCapabilities>());
            var args = new StringBuilder($"\"{path}\" {PackSdkClient.WorkerSwitch} {section}");
            var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            var root = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            var environment = $"DOTNET_EnableDiagnostics=0\0LOCALAPPDATA={local}\0SystemRoot={root}\0TEMP={local}\0TMP={local}\0\0";
            Require(CreateProcessW(path, args, 0, 0, true, 0x08080400, environment, directory, ref startup, out var info));
            using var thread = new SafeWaitHandle(info.Thread, ownsHandle: true);
            return new SafeProcessHandle(info.Process, ownsHandle: true);
        }
        finally
        {
            if (initialized) DeleteProcThreadAttributeList(startup.Attributes);
            Marshal.FreeHGlobal(startup.Attributes);
            Marshal.FreeHGlobal(values);
            GC.KeepAlive(job);
        }

        void Add(nint key, nint value, int size) =>
            Require(UpdateProcThreadAttribute(startup.Attributes, 0, key, value, size, 0, 0));
    }

    private static string HelperDirectory(nint sid)
    {
        // Self-contained deployments require an AppContainer-readable installation (e.g. Program Files).
        if (File.Exists(Path.Combine(AppContext.BaseDirectory, "hostfxr.dll"))) return AppContext.BaseDirectory;

        // Developer builds are private. Grant only this SID read/execute on a disposable, fixed file set.
        var sandbox = new SecurityIdentifier(sid);
        Marshal.ThrowExceptionForHR(GetAppContainerFolderPath(sandbox.Value, out var profile));
        var folder = new DirectoryInfo(Path.Combine(profile, "Helper"));
        var acl = new DirectorySecurity();
        acl.SetAccessRuleProtection(true, false);
        using var identity = WindowsIdentity.GetCurrent();
        const InheritanceFlags children = InheritanceFlags.ObjectInherit | InheritanceFlags.ContainerInherit;
        acl.AddAccessRule(new(identity.User!, FileSystemRights.FullControl, children, PropagationFlags.None, AccessControlType.Allow));
        acl.AddAccessRule(new(sandbox, FileSystemRights.ReadAndExecute, children, PropagationFlags.None, AccessControlType.Allow));
        folder.Create(acl);
        string[] files = [ThxAudioHelperProtocol.ExecutableName, "OpenSynapse.ThxHelper.runtimeconfig.json",
            "OpenSynapse.ThxHelper.deps.json", "OpenSynapse.ThxHelper.dll", "OpenSynapse.Windows.dll", "OpenSynapse.Core.dll"];
        foreach (var file in files) File.Copy(Path.Combine(AppContext.BaseDirectory, file), Path.Combine(folder.FullName, file));
        return folder.FullName;
    }

    private static void Require(bool success)
    {
        if (!success) throw new Win32Exception(Marshal.GetLastWin32Error());
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Groups { internal int Count; internal nint FirstSid; internal int Attributes; }
    [StructLayout(LayoutKind.Sequential)]
    private struct SecurityCapabilities { internal nint Sid, Capabilities; internal int Count, Reserved; }
    [StructLayout(LayoutKind.Sequential)]
    private struct Startup
    {
        internal int Size;
        internal nint Reserved, Desktop, Title;
        internal int X, Y, Width, Height, Columns, Lines, Fill, Flags;
        internal short Show, ExtraBytes;
        internal nint Extra, Input, Output, Error, Attributes;
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessInfo { internal nint Process, Thread; internal int Pid, Tid; }
    [StructLayout(LayoutKind.Sequential)]
    private struct Limits
    {
        internal long ProcessTime, JobTime;
        internal int Flags;
        internal nuint Minimum, Maximum;
        internal int Active;
        internal nuint Affinity;
        internal int Priority, Schedule;
        internal long Reads, Writes, Others, ReadBytes, WriteBytes, OtherBytes;
        internal nuint ProcessBytes, JobBytes, PeakProcess, PeakJob;
    }

    [DllImport("advapi32.dll")]
    private static extern bool GetTokenInformation(nint token, int type, out Groups data, int length, out int required);
    [DllImport("userenv.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int CreateAppContainerProfile(string name, string title, string description, nint capabilities, int count, out nint sid);
    [DllImport("userenv.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int GetAppContainerFolderPath(string sid, [MarshalAs(UnmanagedType.LPWStr)] out string path);
    [DllImport("userenv.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int DeleteAppContainerProfile(string name);
    [DllImport("advapi32.dll")]
    private static extern nint FreeSid(nint sid);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern SafeFileHandle CreateJobObjectW(nint attributes, string? name);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetInformationJobObject(SafeFileHandle job, int info, in Limits limits, int size);
    [DllImport("kernel32.dll")]
    private static extern bool QueryInformationJobObject(nint job, int info, out Limits limits, int size, nint returned);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool DuplicateHandle(nint source, SafeMemoryMappedFileHandle handle, nint target,
        out SafeFileHandle duplicate, uint access, bool inherit, uint flags);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool InitializeProcThreadAttributeList(nint list, int count, int flags, ref nint size);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool UpdateProcThreadAttribute(nint list, int flags, nint key, nint value, nint size, nint previous, nint required);
    [DllImport("kernel32.dll")]
    private static extern void DeleteProcThreadAttributeList(nint list);
    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern bool CreateProcessW(string app, StringBuilder command, nint process, nint thread, bool inherit,
        uint flags, string environment, string directory, ref Startup startup, out ProcessInfo info);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern uint WaitForSingleObject(SafeProcessHandle child, uint milliseconds);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetExitCodeProcess(SafeProcessHandle child, out int code);
}
