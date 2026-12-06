using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using OpenSynapse.Core.Displays;

namespace OpenSynapse.Windows.Displays;

internal sealed class WindowsDisplayColorProfiles(WindowsInternalDisplayController display)
{
    internal bool? IsHdrEnabled()
    {
        var identity = display.ResolveIdentity();
        var info = new AdvancedColorInfo
        {
            Type = 15, Size = (uint)Marshal.SizeOf<AdvancedColorInfo>(),
            AdapterLow = identity.TargetAdapterId.LowPart, AdapterHigh = identity.TargetAdapterId.HighPart,
            TargetId = identity.TargetId,
        };
        var result = DisplayConfigGetDeviceInfo(ref info);
        if (result == 0) return info.ActiveColorMode == 2;
        // Windows 10 has the older packet; wideColorEnforced distinguishes SDR WCG from HDR.
        info.Type = 9;
        info.Size = 32;
        return DisplayConfigGetDeviceInfo(ref info) == 0 ? (info.Flags & 6) == 2 : null;
    }

    internal string ResolveDeviceKey()
    {
        var monitor = new DisplayDevice { Size = Marshal.SizeOf<DisplayDevice>() };
        if (!EnumDisplayDevices(display.ResolveSourceName(), 0, ref monitor, 1) ||
            string.IsNullOrWhiteSpace(monitor.DeviceKey))
            throw new Win32Exception(Marshal.GetLastWin32Error(), "Windows could not identify the internal monitor.");
        return monitor.DeviceKey;
    }

    internal (IReadOnlyList<DisplayColorProfile> Profiles, string? Current) Read(string deviceKey)
    {
        Check(WcsGetUsePerUserProfiles(deviceKey, 0x6D6E7472, out var perUser));
        var scope = perUser ? 1u : 0u;
        var query = new EnumType
        {
            Size = (uint)Marshal.SizeOf<EnumType>(), Version = 0x300,
            Fields = 1, DeviceName = deviceKey,
        };
        if (!WcsEnumColorProfilesSize(scope, ref query, out var bytes))
        {
            if (!IsMissingProfile(Marshal.GetLastWin32Error())) Check(false);
            return ([], null);
        }
        if (bytes > 1024 * 1024) throw new InvalidDataException("Windows returned an oversized ICC profile list.");
        var profiles = new List<DisplayColorProfile>();
        if (bytes > 0)
        {
            var buffer = new byte[bytes];
            Check(WcsEnumColorProfiles(scope, ref query, buffer, bytes, out _));
            foreach (var path in Encoding.Unicode.GetString(buffer).Split('\0', StringSplitOptions.RemoveEmptyEntries))
            {
                var file = Path.GetFileName(path);
                if (!profiles.Any(item => item.Id.Equals("icc:" + file, StringComparison.OrdinalIgnoreCase)))
                    profiles.Add(new DisplayColorProfile("icc:" + file, Path.GetFileNameWithoutExtension(file), false, file));
            }
        }
        return (profiles, GetDefault(deviceKey, scope) is { } current ? "icc:" + Path.GetFileName(current) : null);
    }

    internal void Apply(string deviceKey, string profileId)
    {
        var before = Read(deviceKey);
        var selected = before.Profiles.FirstOrDefault(item => item.Id.Equals(profileId, StringComparison.OrdinalIgnoreCase))
            ?? throw new InvalidOperationException("The ICC profile is no longer associated with this internal panel.");
        if (ResolveDeviceKey() != deviceKey) throw new InvalidOperationException("The internal display changed; refresh its color profiles.");
        var restore = CaptureRollback(deviceKey);
        Check(WcsSetUsePerUserProfiles(deviceKey, 0x6D6E7472, true));
        try
        {
            Check(WcsSetDefaultColorProfile(1, deviceKey, 0, 0, 0, selected.Id[4..]));
            if (ResolveDeviceKey() != deviceKey ||
                !string.Equals(Read(deviceKey).Current, selected.Id, StringComparison.OrdinalIgnoreCase))
                throw new IOException("Windows did not confirm the requested ICC profile.");
        }
        catch (Exception failure)
        {
            try { restore(); }
            catch (Exception rollback) when (BladeDisplayColorHelper.IsExpected(rollback))
            { throw new IOException("The ICC change failed; restoring the previous association also failed.", new AggregateException(failure, rollback)); }
            throw;
        }
    }

    internal Action CaptureRollback(string deviceKey)
    {
        Check(WcsGetUsePerUserProfiles(deviceKey, 0x6D6E7472, out var perUser));
        var previous = GetDefault(deviceKey, perUser ? 1u : 0u);
        return () =>
        {
            Check(WcsSetUsePerUserProfiles(deviceKey, 0x6D6E7472, perUser));
            if (perUser)
                Check(WcsSetDefaultColorProfile(1, deviceKey, 0, 0, 0, previous));
            var restored = GetDefault(deviceKey, perUser ? 1u : 0u);
            if (!string.Equals(restored, previous, StringComparison.OrdinalIgnoreCase))
                throw new IOException("Windows could not restore the previous ICC association.");
        };
    }

    private static string? GetDefault(string deviceKey, uint scope)
    {
        if (!WcsGetDefaultColorProfileSize(scope, deviceKey, 0, 0, 0, out var bytes))
        {
            if (!IsMissingProfile(Marshal.GetLastWin32Error())) Check(false);
            return null;
        }
        if (bytes is 0 or > 65536) throw new InvalidDataException("Invalid default ICC profile name length.");
        var name = new StringBuilder((int)(bytes / 2 + 1));
        Check(WcsGetDefaultColorProfile(scope, deviceKey, 0, 0, 0, bytes, name));
        return name.ToString();
    }

    private static void Check(bool success)
    {
        if (!success) throw new Win32Exception(Marshal.GetLastWin32Error(), "Windows color management failed.");
    }

    private static bool IsMissingProfile(int error) => error is 2 or 1168 or 2015 or 2016;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DisplayDevice
    {
        public int Size;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string DeviceName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Description;
        public uint StateFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceId;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceKey;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct AdvancedColorInfo
    {
        public uint Type, Size, AdapterLow;
        public int AdapterHigh;
        public uint TargetId, Flags, ColorEncoding, BitsPerColorChannel, ActiveColorMode;
    }

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern int DisplayConfigGetDeviceInfo(ref AdvancedColorInfo packet);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct EnumType
    {
        public uint Size, Version, Fields;
        [MarshalAs(UnmanagedType.LPWStr)] public string DeviceName;
        public uint MediaType, DitheringMode, ResolutionX, ResolutionY, CmmType, Class, DataColorSpace,
            ConnectionSpace, Signature, Platform, ProfileFlags, Manufacturer, Model,
            Attributes1, Attributes2, RenderingIntent, Creator, DeviceClass;
    }

    [DllImport("user32.dll", EntryPoint = "EnumDisplayDevicesW", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumDisplayDevices(string device, uint index, ref DisplayDevice monitor, uint flags);

    [DllImport("mscms.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool WcsGetUsePerUserProfiles(string device, uint deviceClass, [MarshalAs(UnmanagedType.Bool)] out bool perUser);
    [DllImport("mscms.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool WcsSetUsePerUserProfiles(string device, uint deviceClass, [MarshalAs(UnmanagedType.Bool)] bool perUser);
    [DllImport("mscms.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool WcsEnumColorProfilesSize(uint scope, ref EnumType query, out uint bytes);
    [DllImport("mscms.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool WcsEnumColorProfiles(uint scope, ref EnumType query, [Out] byte[] buffer, uint bytes, out uint count);
    [DllImport("mscms.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool WcsGetDefaultColorProfileSize(uint scope, string device, uint type, uint subtype, uint id, out uint bytes);
    [DllImport("mscms.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool WcsGetDefaultColorProfile(uint scope, string device, uint type, uint subtype, uint id, uint bytes, StringBuilder name);
    [DllImport("mscms.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool WcsSetDefaultColorProfile(uint scope, string device, uint type, uint subtype, uint id, string? profile);
}
