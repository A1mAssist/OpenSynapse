using System.Runtime.InteropServices;
using OpenSynapse.Core.Displays;

namespace OpenSynapse.Windows.Displays;

internal sealed record DisplayColorTarget(DisplayPathIdentity Identity, string SourceName, string MonitorKey)
{
    // The monitor can keep its registry key across a GPU route change.
    internal string Key => FormattableString.Invariant(
        $"{MonitorKey}|{SourceName}|{Identity.SourceAdapterId.HighPart}:{Identity.SourceAdapterId.LowPart}:{Identity.SourceId}|{Identity.TargetAdapterId.HighPart}:{Identity.TargetAdapterId.LowPart}:{Identity.TargetId}");
}

internal sealed class WindowsDisplayColorProfiles
{
    private readonly Func<DisplayColorTarget> _resolve;
    private readonly Func<DisplayPathIdentity, bool?> _hdr;
    private readonly IWindowsColorProfileApi _api;

    internal WindowsDisplayColorProfiles(WindowsInternalDisplayController display)
        : this(() => Resolve(display), new WindowsColorProfileApi(), ReadHdr) { }

    internal WindowsDisplayColorProfiles(Func<DisplayColorTarget> resolve, IWindowsColorProfileApi api,
        Func<DisplayPathIdentity, bool?> hdr)
    {
        _resolve = resolve;
        _api = api;
        _hdr = hdr;
    }

    internal string ResolveDeviceKey() => _resolve().Key;

    internal DisplayColorTarget RequireCurrent(string key)
    {
        var target = _resolve();
        if (!string.Equals(target.Key, key, StringComparison.Ordinal))
            throw new InvalidOperationException(
                "The internal panel or GPU route changed. Refresh its color profiles before retrying.");
        return target;
    }

    internal bool IsHdrEnabled(string key)
    {
        var target = RequireCurrent(key);
        var hdr = _hdr(target.Identity);
        RequireCurrent(key);
        return hdr ?? throw new InvalidOperationException(
            "Windows could not confirm the panel's HDR state. Refresh before changing SDR color profiles.");
    }

    internal (IReadOnlyList<DisplayColorProfile> Profiles, string? Current) Read(string key)
    {
        var target = RequireCurrent(key);
        var profiles = _api.EnumerateDisplayProfiles()
            .Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase)
            .Select(file => new DisplayColorProfile("icc:" + file, Path.GetFileNameWithoutExtension(file), false, file)).ToArray();
        var current = _api.GetDefaultProfile(target.Identity);
        RequireCurrent(key);
        return (profiles, current is null ? null : "icc:" + Path.GetFileName(current));
    }

    internal void Apply(string key, string profileId)
    {
        var selected = Read(key).Profiles.FirstOrDefault(item =>
            item.Id.Equals(profileId, StringComparison.OrdinalIgnoreCase))
            ?? throw new FileNotFoundException("The selected local display ICC/ICM profile is no longer available.");
        if (IsHdrEnabled(key))
            throw new InvalidOperationException("Turn off HDR in Windows before changing SDR color profiles.");
        var restore = CaptureRollback(key);
        try
        {
            var target = RequireCurrent(key);
            if (!_api.GetAssociatedProfiles(target.Identity).Any(name =>
                    string.Equals(Path.GetFileName(name), selected.FileName, StringComparison.OrdinalIgnoreCase)))
            {
                RequireCurrent(key);
                _api.AssociateProfile(target.Identity, selected.FileName!);
            }
            RequireCurrent(key);
            _api.SetDefaultProfile(target.Identity, target.SourceName, selected.FileName!);
            var after = Read(key);
            if (!string.Equals(after.Current, selected.Id, StringComparison.OrdinalIgnoreCase) ||
                !_api.GetAssociatedProfiles(target.Identity).Any(name =>
                    string.Equals(Path.GetFileName(name), selected.FileName, StringComparison.OrdinalIgnoreCase)))
                throw new IOException("Windows did not confirm the selected ICC profile as this panel's SDR default.");
            RequireCurrent(key);
        }
        catch (Exception failure) when (failure is not OutOfMemoryException)
        {
            RestoreAfterFailure(restore, failure);
            throw;
        }
    }

    internal Action CaptureRollback(string key)
    {
        var target = RequireCurrent(key);
        var previous = _api.CaptureSelection(target.Identity);
        RequireCurrent(key);
        return () =>
        {
            RequireCurrent(key);
            if (_api.CaptureSelection(target.Identity) != previous)
                _api.RestoreSelection(target.Identity, target.SourceName, previous);
            RequireCurrent(key);
        };
    }

    internal async Task<T> PreserveSelectionAsync<T>(string key, Func<Task<T>> operation)
    {
        var restore = CaptureRollback(key);
        T result;
        try
        {
            result = await operation().ConfigureAwait(false);
        }
        catch (Exception failure) when (failure is not OutOfMemoryException)
        {
            RestoreAfterFailure(restore, failure);
            throw;
        }
        restore();
        return result;
    }

    internal static void RestoreAfterFailure(Action restore, Exception failure)
    {
        try { restore(); }
        catch (Exception rollback) when (rollback is not OutOfMemoryException)
        {
            throw new IOException($"{failure.Message} Previous display color selection could not be restored: {rollback.Message}",
                new AggregateException(failure, rollback));
        }
    }

    private static DisplayColorTarget Resolve(WindowsInternalDisplayController display)
    {
        var identity = display.ResolveIdentity();
        var source = display.ResolveSourceName();
        string? key = null;
        for (uint index = 0; ; index++)
        {
            var monitor = new DisplayDevice { Size = Marshal.SizeOf<DisplayDevice>() };
            if (!EnumDisplayDevices(source, index, ref monitor, 0)) break;
            if ((monitor.StateFlags & 1) == 0) continue;
            if (key is not null || string.IsNullOrWhiteSpace(monitor.DeviceId) ||
                string.IsNullOrWhiteSpace(monitor.DeviceKey))
                throw new InvalidOperationException("Windows did not uniquely identify the active internal monitor.");
            key = monitor.DeviceKey;
        }
        if (key is null) throw new InvalidOperationException("Windows did not identify the internal monitor.");
        if (display.ResolveIdentity() != identity)
            throw new InvalidOperationException("The internal display route changed during color enumeration.");
        return new(identity, source, key);
    }

    private static bool? ReadHdr(DisplayPathIdentity identity)
    {
        var info = new AdvancedColorInfo
        {
            Type = 15, Size = (uint)Marshal.SizeOf<AdvancedColorInfo>(),
            AdapterLow = identity.TargetAdapterId.LowPart, AdapterHigh = identity.TargetAdapterId.HighPart,
            TargetId = identity.TargetId,
        };
        if (DisplayConfigGetDeviceInfo(ref info) == 0) return info.ActiveColorMode == 2;
        info.Type = 9;
        info.Size = 32;
        return DisplayConfigGetDeviceInfo(ref info) == 0 ? (info.Flags & 6) == 2 : null;
    }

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
    [DllImport("user32.dll", EntryPoint = "EnumDisplayDevicesW", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumDisplayDevices(string device, uint index, ref DisplayDevice monitor, uint flags);
}

internal interface IWindowsColorProfileApi
{
    IReadOnlyList<string> EnumerateDisplayProfiles();
    IReadOnlyList<string> GetAssociatedProfiles(DisplayPathIdentity display);
    string? GetDefaultProfile(DisplayPathIdentity display);
    void AssociateProfile(DisplayPathIdentity display, string fileName);
    DisplayColorSelection CaptureSelection(DisplayPathIdentity display);
    void SetDefaultProfile(DisplayPathIdentity display, string sourceName, string fileName);
    void RestoreSelection(DisplayPathIdentity display, string sourceName, DisplayColorSelection selection);
}

internal sealed record DisplayColorSelection(bool UsePerUserProfiles, string? UserDefaultProfile);
