using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;

namespace OpenSynapse.Windows.Displays;

internal sealed class WindowsColorProfileApi : IWindowsColorProfileApi
{
    private const uint CurrentUser = 1;
    private const int ErrorFileNotFound = unchecked((int)0x80070002);

    public IReadOnlyList<string> EnumerateDisplayProfiles()
    {
        var directory = new StringBuilder(32768);
        var size = checked((uint)directory.Capacity * sizeof(char));
        if (!NativeMethods.GetColorDirectory(null, directory, ref size))
            throw new Win32Exception(Marshal.GetLastWin32Error());
        return Directory.EnumerateFiles(directory.ToString())
            .Where(path => Path.GetExtension(path).Equals(".icc", StringComparison.OrdinalIgnoreCase) ||
                Path.GetExtension(path).Equals(".icm", StringComparison.OrdinalIgnoreCase))
            .Where(IsValidRgbDisplayProfile)
            .Select(path => Path.GetFileName(path))
            .ToArray();
    }

    public IReadOnlyList<string> GetAssociatedProfiles(DisplayPathIdentity display)
    {
        RequireSupportedWindows();
        var buffer = IntPtr.Zero;
        try
        {
            var result = NativeMethods.ColorProfileGetDisplayList(
                CurrentUser, display.TargetAdapterId, display.SourceId, out buffer, out var count);
            if (result == ErrorFileNotFound) return Array.Empty<string>();
            ThrowForResult(result);
            var names = new string[checked((int)count)];
            for (var index = 0; index < names.Length; index++)
                names[index] = Marshal.PtrToStringUni(Marshal.ReadIntPtr(buffer, index * IntPtr.Size))
                    ?? throw new InvalidDataException("Windows returned an empty color profile name.");
            return names;
        }
        finally
        {
            if (buffer != IntPtr.Zero) NativeMethods.LocalFree(buffer);
        }
    }

    public string? GetDefaultProfile(DisplayPathIdentity display)
    {
        RequireSupportedWindows();
        ThrowForResult(NativeMethods.ColorProfileGetDisplayUserScope(
            display.TargetAdapterId, display.SourceId, out var scope));
        return GetDefaultProfile(display, scope);
    }

    private static string? GetDefaultProfile(DisplayPathIdentity display, uint scope)
    {
        var buffer = IntPtr.Zero;
        try
        {
            var result = NativeMethods.ColorProfileGetDisplayDefault(
                scope, display.TargetAdapterId, display.SourceId,
                0 /* CPT_ICC */, 7 /* CPST_STANDARD_DISPLAY_COLOR_MODE */, out buffer);
            if (result == ErrorFileNotFound) return null;
            ThrowForResult(result);
            return Marshal.PtrToStringUni(buffer);
        }
        finally
        {
            if (buffer != IntPtr.Zero) NativeMethods.LocalFree(buffer);
        }
    }

    public void AssociateProfile(DisplayPathIdentity display, string fileName)
    {
        RequireSupportedWindows();
        // Request a current-user SDR association; default selection is a separate operation.
        ThrowForResult(NativeMethods.ColorProfileAddDisplayAssociation(
            CurrentUser, fileName, display.TargetAdapterId, display.SourceId,
            setAsDefault: false, associateAsAdvancedColor: false));
    }

    public DisplayColorSelection CaptureSelection(DisplayPathIdentity display)
    {
        RequireSupportedWindows();
        ThrowForResult(NativeMethods.ColorProfileGetDisplayUserScope(
            display.TargetAdapterId, display.SourceId, out var scope));
        return new(scope == CurrentUser, GetDefaultProfile(display, CurrentUser));
    }

    public void SetDefaultProfile(DisplayPathIdentity display, string sourceName, string fileName)
    {
        RequireSupportedWindows();
        var deviceName = GetColorDeviceName(sourceName);
        SetUserScope(deviceName, true);
        ThrowForResult(NativeMethods.ColorProfileSetDisplayDefaultAssociation(
            CurrentUser, fileName, 0, 7, display.TargetAdapterId, display.SourceId));
    }

    public void RestoreSelection(DisplayPathIdentity display, string sourceName, DisplayColorSelection selection)
    {
        var deviceName = GetColorDeviceName(sourceName);
        if (selection.UserDefaultProfile is { } fileName)
            ThrowForResult(NativeMethods.ColorProfileSetDisplayDefaultAssociation(
                CurrentUser, fileName, 0, 7, display.TargetAdapterId, display.SourceId));
        else if (!NativeMethods.WcsSetDefaultColorProfile(CurrentUser, deviceName, 0, 7, 0, null))
            throw new Win32Exception(Marshal.GetLastWin32Error());
        SetUserScope(deviceName, selection.UsePerUserProfiles);
        if (CaptureSelection(display) != selection)
            throw new InvalidOperationException(
                "Windows did not confirm restoration of the previous display color selection.");
    }

    private static void SetUserScope(string deviceName, bool usePerUserProfiles)
    {
        if (!NativeMethods.WcsSetUsePerUserProfiles(deviceName, 0x6D6E7472 /* CLASS_MONITOR */, usePerUserProfiles))
            throw new Win32Exception(Marshal.GetLastWin32Error());
    }

    private static string GetColorDeviceName(string sourceName)
    {
        string? result = null;
        for (uint index = 0; ; index++)
        {
            var device = new ColorDisplayDevice { Size = Marshal.SizeOf<ColorDisplayDevice>() };
            if (!NativeMethods.EnumDisplayDevices(sourceName, index, ref device, 0)) break;
            if ((device.Flags & 1) == 0) continue;
            if (result is not null || string.IsNullOrWhiteSpace(device.Id))
                throw new InvalidOperationException("Windows did not uniquely identify the panel for per-user color profiles.");
            result = device.Id;
        }
        // WCS accepts the monitor's device ID; a GDI source name silently selects another scope.
        return result ?? throw new InvalidOperationException("Windows did not identify the panel's color device.");
    }

    private static bool IsValidRgbDisplayProfile(string path)
    {
        using (var stream = File.OpenRead(path))
        {
            Span<byte> header = stackalloc byte[40];
            if (stream.Length < header.Length) return false;
            stream.ReadExactly(header);
            if (!header.Slice(12, 4).SequenceEqual("mntr"u8) ||
                !header.Slice(16, 4).SequenceEqual("RGB "u8) ||
                !header.Slice(36, 4).SequenceEqual("acsp"u8)) return false;
        }

        var fileName = Marshal.StringToHGlobalUni(path);
        try
        {
            var profile = new NativeProfile
            {
                Type = 1, // PROFILE_FILENAME
                Data = fileName,
                Size = checked((uint)(path.Length + 1) * sizeof(char)),
            };
            var handle = NativeMethods.OpenColorProfile(ref profile, 1, 1, 3);
            if (handle == IntPtr.Zero) return false;
            try
            {
                return NativeMethods.IsColorProfileValid(handle, out var valid) && valid;
            }
            finally
            {
                NativeMethods.CloseColorProfile(handle);
            }
        }
        finally
        {
            Marshal.FreeHGlobal(fileName);
        }
    }

    private static void RequireSupportedWindows()
    {
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 20348))
            throw new PlatformNotSupportedException(
                "Display color profile associations require Windows 10 build 20348 or later. Use Windows Color Management on this version.");
    }

    private static void ThrowForResult(int result)
    {
        if (result < 0) throw new Win32Exception(result, Marshal.GetExceptionForHR(result)?.Message);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeProfile
    {
        public uint Type;
        public IntPtr Data;
        public uint Size;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ColorDisplayDevice
    {
        public int Size;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string Name;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Description;
        public uint Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Id;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Key;
    }

    private static class NativeMethods
    {
        [DllImport("user32.dll", EntryPoint = "EnumDisplayDevicesW", CharSet = CharSet.Unicode)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool EnumDisplayDevices(
            string source, uint index, ref ColorDisplayDevice device, uint flags);

        [DllImport("mscms.dll", EntryPoint = "GetColorDirectoryW", CharSet = CharSet.Unicode, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool GetColorDirectory(string? machine, StringBuilder directory, ref uint size);

        [DllImport("mscms.dll", EntryPoint = "OpenColorProfileW", SetLastError = true)]
        internal static extern IntPtr OpenColorProfile(ref NativeProfile profile, uint access, uint share, uint creation);

        [DllImport("mscms.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool IsColorProfileValid(IntPtr profile, [MarshalAs(UnmanagedType.Bool)] out bool valid);

        [DllImport("mscms.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool CloseColorProfile(IntPtr profile);

        [DllImport("mscms.dll")]
        internal static extern int ColorProfileGetDisplayList(
            uint scope, DisplayAdapterId adapter, uint sourceId, out IntPtr profiles, out uint count);

        [DllImport("mscms.dll")]
        internal static extern int ColorProfileGetDisplayUserScope(
            DisplayAdapterId adapter, uint sourceId, out uint scope);

        [DllImport("mscms.dll")]
        internal static extern int ColorProfileGetDisplayDefault(
            uint scope, DisplayAdapterId adapter, uint sourceId, uint type, uint subtype, out IntPtr profile);

        [DllImport("mscms.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        internal static extern int ColorProfileAddDisplayAssociation(
            uint scope, string profile, DisplayAdapterId adapter, uint sourceId,
            [MarshalAs(UnmanagedType.Bool)] bool setAsDefault,
            [MarshalAs(UnmanagedType.Bool)] bool associateAsAdvancedColor);

        [DllImport("mscms.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        internal static extern int ColorProfileSetDisplayDefaultAssociation(
            uint scope, string profile, uint type, uint subtype, DisplayAdapterId adapter, uint sourceId);

        [DllImport("mscms.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool WcsSetUsePerUserProfiles(
            string device, uint deviceClass, [MarshalAs(UnmanagedType.Bool)] bool usePerUserProfiles);

        [DllImport("mscms.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool WcsSetDefaultColorProfile(
            uint scope, string device, uint type, uint subtype, uint profileId, string? profileName);

        [DllImport("kernel32.dll")]
        internal static extern IntPtr LocalFree(IntPtr memory);
    }
}
