using System.ComponentModel;
using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace OpenSynapse.Windows.Input;

/// <summary>
/// Verifies both ends of the macro agent's named pipe.
///
/// The pipe's DACL only keeps other accounts out: a same-user low-integrity
/// process still passes it. The agent therefore verifies that the client runs
/// the same executable at medium integrity or above, and the client verifies
/// that the server runs the same executable at high integrity. A same-name
/// pipe, a copied executable, or a low-integrity launcher is rejected.
/// </summary>
internal static class ElevatedMacroPeer
{
    private const uint ProcessQueryLimitedInformation = 0x1000;
    private const uint TokenQuery = 0x0008;
    private const int TokenIntegrityLevel = 25;
    private const int MaximumImagePathLength = 32_768;
    private const uint FileReadAttributes = 0x0080;
    private const uint FileShareReadWriteDelete = 0x0007;
    private const uint OpenExisting = 3;
    private const int FileIdInfoClass = 18;

    internal static bool IsTrustedClient(NamedPipeServerStream pipe)
    {
        if (!GetNamedPipeClientProcessId(pipe.SafePipeHandle, out var processId) ||
            processId == 0)
        {
            return false;
        }

        return IsSameExecutable(
            processId,
            minimumIntegrity: ProcessIntegrityLevel.Medium,
            allowUnknownIntegrity: false);
    }

    internal static bool IsTrustedServer(NamedPipeClientStream pipe)
    {
        if (!GetNamedPipeServerProcessId(pipe.SafePipeHandle, out var processId) ||
            processId == 0)
        {
            return false;
        }

        // A medium-integrity client may be denied a token query on the
        // high-integrity agent. The image path check still rejects a
        // same-name pipe from any other executable.
        return IsSameExecutable(
            processId,
            minimumIntegrity: ProcessIntegrityLevel.High,
            allowUnknownIntegrity: true);
    }

    private static bool IsSameExecutable(
        uint processId,
        int minimumIntegrity,
        bool allowUnknownIntegrity)
    {
        var process = OpenProcess(
            ProcessQueryLimitedInformation,
            inheritHandle: false,
            processId);
        if (process == IntPtr.Zero)
        {
            return false;
        }

        try
        {
            if (!TryGetImagePath(process, out var imagePath) ||
                !TryGetOwnImagePath(out var ownImagePath) ||
                !IsSameImage(imagePath, ownImagePath))
            {
                return false;
            }

            var integrity = GetIntegrityLevel(process);
            return integrity == 0
                ? allowUnknownIntegrity
                : integrity >= minimumIntegrity;
        }
        catch (Exception exception) when (
            exception is ArgumentException or IOException or UnauthorizedAccessException or
                NotSupportedException or Win32Exception or InvalidOperationException or
                OverflowException)
        {
            return false;
        }
        finally
        {
            _ = CloseHandle(process);
        }
    }

    private static bool TryGetImagePath(IntPtr process, out string imagePath)
    {
        var buffer = new StringBuilder(MaximumImagePathLength);
        var length = (uint)buffer.Capacity;
        if (!QueryFullProcessImageName(process, 0, buffer, ref length) || length == 0)
        {
            imagePath = string.Empty;
            return false;
        }

        imagePath = buffer.ToString(0, (int)length);
        return imagePath.Length > 0;
    }

    private static bool TryGetOwnImagePath(out string imagePath)
    {
        using var process = Process.GetCurrentProcess();
        imagePath = process.MainModule?.FileName ?? Environment.ProcessPath ?? string.Empty;
        return imagePath.Length > 0;
    }

    private static bool IsSameImage(string imagePath, string ownImagePath)
    {
        if (string.Equals(
                Path.GetFullPath(imagePath),
                Path.GetFullPath(ownImagePath),
                StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        // A junction or update directory can change the textual path while
        // still pointing at the same executable. File identity keeps that
        // normal case working and still rejects a copied executable.
        return TryGetFileId(imagePath, out var imageId) &&
            TryGetFileId(ownImagePath, out var ownId) &&
            imageId.VolumeSerialNumber == ownId.VolumeSerialNumber &&
            imageId.FileId.LowPart == ownId.FileId.LowPart &&
            imageId.FileId.HighPart == ownId.FileId.HighPart;
    }

    private static bool TryGetFileId(string path, out FileIdInfo fileId)
    {
        using var file = CreateFile(
            path,
            FileReadAttributes,
            FileShareReadWriteDelete,
            IntPtr.Zero,
            OpenExisting,
            0,
            IntPtr.Zero);
        if (file.IsInvalid)
        {
            fileId = default;
            return false;
        }

        return GetFileInformationByHandleEx(
            file,
            FileIdInfoClass,
            out fileId,
            (uint)Marshal.SizeOf<FileIdInfo>());
    }

    private static int GetIntegrityLevel(IntPtr process)
    {
        if (!OpenProcessToken(process, TokenQuery, out var token))
        {
            return 0;
        }

        try
        {
            _ = GetTokenInformation(token, TokenIntegrityLevel, IntPtr.Zero, 0, out var length);
            if (length == 0)
            {
                return 0;
            }

            var pointer = Marshal.AllocHGlobal(length);
            try
            {
                if (!GetTokenInformation(token, TokenIntegrityLevel, pointer, length, out _))
                {
                    return 0;
                }

                var sid = Marshal.ReadIntPtr(pointer);
                var subAuthorityCount = Marshal.ReadByte(sid, 1);
                return Marshal.ReadInt32(sid, 8 + (subAuthorityCount - 1) * 4);
            }
            finally
            {
                Marshal.FreeHGlobal(pointer);
            }
        }
        finally
        {
            _ = CloseHandle(token);
        }
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetNamedPipeClientProcessId(
        SafePipeHandle pipe,
        out uint clientProcessId);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetNamedPipeServerProcessId(
        SafePipeHandle pipe,
        out uint serverProcessId);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(
        uint desiredAccess,
        [MarshalAs(UnmanagedType.Bool)] bool inheritHandle,
        uint processId);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool QueryFullProcessImageName(
        IntPtr process,
        uint flags,
        StringBuilder imagePath,
        ref uint size);

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool OpenProcessToken(
        IntPtr process,
        uint desiredAccess,
        out IntPtr token);

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetTokenInformation(
        IntPtr token,
        int tokenInformationClass,
        IntPtr tokenInformation,
        int tokenInformationLength,
        out int returnLength);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(IntPtr handle);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern SafeFileHandle CreateFile(
        string fileName,
        uint desiredAccess,
        uint shareMode,
        IntPtr securityAttributes,
        uint creationDisposition,
        uint flagsAndAttributes,
        IntPtr templateFile);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetFileInformationByHandleEx(
        SafeFileHandle file,
        int fileInformationClass,
        out FileIdInfo fileInformation,
        uint bufferSize);

    [StructLayout(LayoutKind.Sequential)]
    private struct FileIdInfo
    {
        internal ulong VolumeSerialNumber;
        internal FileId128 FileId;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct FileId128
    {
        internal ulong LowPart;
        internal ulong HighPart;
    }
}
