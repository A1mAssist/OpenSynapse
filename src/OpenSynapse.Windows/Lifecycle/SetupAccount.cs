using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Threading;

namespace OpenSynapse.Windows.Lifecycle;

internal static class SetupAccount
{
    // The wizard commits HKCU only after MSI succeeds. Its hooks run before that point.
    internal const string WizardSession = @"Local\OpenSynapse.Setup.InProgress";

    internal static bool WizardOwnsStartup()
    {
        try
        {
            if (!Mutex.TryOpenExisting(WizardSession, out var marker)) return false;
            marker.Dispose();
            return true;
        }
        catch (UnauthorizedAccessException) { return true; }
    }

    // UAC may have switched accounts. Use this session (including RDP), not the active console.
    public static bool IsInteractiveUser()
    {
        try
        {
            using var process = Process.GetCurrentProcess();
            var session = process.SessionId;
            if (session == 0) return false;
            var user = Query(session, 5); // WTSUserName
            var domain = Query(session, 7); // WTSDomainName
            if (string.IsNullOrWhiteSpace(user) || string.IsNullOrWhiteSpace(domain)) return false;
            using var identity = WindowsIdentity.GetCurrent();
            return new NTAccount(domain, user).Translate(typeof(SecurityIdentifier)).Equals(identity.User);
        }
        catch (Exception) { return false; }
    }

    private static string Query(int session, int field)
    {
        if (!WTSQuerySessionInformation(IntPtr.Zero, session, field, out var buffer, out _)) return string.Empty;
        try { return Marshal.PtrToStringUni(buffer) ?? string.Empty; }
        finally { WTSFreeMemory(buffer); }
    }

    [DllImport("wtsapi32.dll", CharSet = CharSet.Unicode)]
    private static extern bool WTSQuerySessionInformation(IntPtr server, int session, int field, out IntPtr buffer, out int bytes);

    [DllImport("wtsapi32.dll")]
    private static extern void WTSFreeMemory(IntPtr buffer);
}
