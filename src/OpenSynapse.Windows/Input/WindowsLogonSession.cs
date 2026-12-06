using System.Runtime.InteropServices;
using System.Security.Principal;
using Microsoft.Win32.SafeHandles;

namespace OpenSynapse.Windows.Input;

internal static class WindowsLogonSession
{
    internal static string? ReadId()
    {
        using var identity = WindowsIdentity.GetCurrent(TokenAccessLevels.Query);
        // WindowsIdentity.Groups omits the logon SID; request it from the token directly.
        const int tokenLogonSid = 28;
        _ = GetTokenInformation(identity.AccessToken, tokenLogonSid, IntPtr.Zero, 0, out var length);
        if (length == 0) return null;
        var buffer = Marshal.AllocHGlobal(length);
        try
        {
            if (!GetTokenInformation(identity.AccessToken, tokenLogonSid, buffer, length, out _) ||
                Marshal.ReadInt32(buffer) != 1) return null;
            var sid = Marshal.ReadIntPtr(buffer, IntPtr.Size);
            return new SecurityIdentifier(sid).Value;
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetTokenInformation(
        SafeAccessTokenHandle token,
        int tokenInformationClass,
        IntPtr tokenInformation,
        int tokenInformationLength,
        out int returnLength);
}
