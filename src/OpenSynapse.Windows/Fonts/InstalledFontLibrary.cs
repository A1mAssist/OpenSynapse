using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security;
using Microsoft.Win32;

namespace OpenSynapse.Windows.Fonts;

public enum FontImportStatus
{
    Imported,
    AlreadyRegistered,
    UnsupportedFormat,
    FileTooLarge,
    InvalidFont,
    Failed,
}

/// <summary>
/// Shared installed-font library for native and XAML surfaces. Enumeration uses
/// GDI so the taskbar picker and the UI font picker see the same family names.
/// Imported fonts are added to the current user's Windows font library because
/// unpackaged WinUI can only resolve XAML font URIs inside the executable folder.
/// </summary>
public static class InstalledFontLibrary
{
    private const string UserFontsRegistryPath = @"Software\Microsoft\Windows NT\CurrentVersion\Fonts";
    private const long MaximumFontBytes = 64L * 1024 * 1024;
    private const uint WmFontChange = 0x001D;
    private const uint SmtoAbortIfHung = 0x0002;
    private const uint HwndBroadcast = 0xFFFF;
    private static readonly string[] SupportedExtensions = [".ttf", ".otf", ".ttc"];
    private static readonly HashSet<string> NonTextFamilies = new(StringComparer.OrdinalIgnoreCase)
    {
        "HoloLens MDL2 Assets",
        "Segoe Fluent Icons",
        "Segoe MDL2 Assets",
        "Segoe UI Emoji",
        "Segoe UI Historic",
        "Segoe UI Symbol",
    };
    private static readonly object CacheGate = new();
    private static readonly object ImportGate = new();
    private static readonly HashSet<string> LoadedPaths = new(StringComparer.OrdinalIgnoreCase);
    private static IReadOnlyList<string>? _families;

    public static IReadOnlyList<string> GetFontFamilies()
    {
        lock (CacheGate)
        {
            if (_families is not null) return _families;
        }

        var families = EnumerateFontFamilies();
        lock (CacheGate) return _families ??= families;
    }

    public static IReadOnlyList<string> RefreshFontFamilies()
    {
        var families = EnumerateFontFamilies();
        lock (CacheGate) _families = families;
        return families;
    }

    /// <summary>
    /// Notifies other top-level windows after the session font table changes,
    /// then repopulates the cached list used by the pickers.
    /// </summary>
    public static IReadOnlyList<string> RefreshAfterImport()
    {
        try
        {
            SendMessageTimeoutW(
                new IntPtr(unchecked((int)HwndBroadcast)),
                WmFontChange,
                IntPtr.Zero,
                IntPtr.Zero,
                SmtoAbortIfHung,
                1000,
                out _);
        }
        catch (Exception exception) when (
            exception is EntryPointNotFoundException or DllNotFoundException)
        {
        }

        return RefreshFontFamilies();
    }

    public static bool IsSupportedExtension(string? extension) =>
        !string.IsNullOrWhiteSpace(extension) &&
        SupportedExtensions.Contains(extension, StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Copies a font to the per-user Windows Fonts folder and registers it for
    /// the current user. The operation is idempotent for the same file content.
    /// </summary>
    public static FontImportStatus ImportForCurrentUser(string fontFilePath) =>
        ImportForCurrentUser(fontFilePath, out _);

    /// <summary>Returns verified family names and localized aliases from this file only.</summary>
    public static FontImportStatus ImportForCurrentUser(string fontFilePath, out IReadOnlyList<string> families)
    {
        families = Array.Empty<string>();
        if (string.IsNullOrWhiteSpace(fontFilePath)) return FontImportStatus.Failed;

        string sourcePath;
        try
        {
            sourcePath = Path.GetFullPath(fontFilePath);
        }
        catch (Exception exception) when (
            exception is ArgumentException or NotSupportedException or PathTooLongException or SecurityException)
        {
            return FontImportStatus.Failed;
        }

        var extension = Path.GetExtension(sourcePath).ToLowerInvariant();
        if (!IsSupportedExtension(extension)) return FontImportStatus.UnsupportedFormat;

        string hash;
        IReadOnlyList<string> fileFamilies;
        try
        {
            var info = new FileInfo(sourcePath);
            if (!info.Exists || info.Length <= 0) return FontImportStatus.InvalidFont;
            if (info.Length > MaximumFontBytes) return FontImportStatus.FileTooLarge;
            if (!HasSupportedSfntSignature(sourcePath)) return FontImportStatus.InvalidFont;
            using var stream = new FileStream(
                sourcePath, FileMode.Open, FileAccess.Read, FileShare.Read, 65536, FileOptions.SequentialScan);
            hash = Convert.ToHexString(SHA256.HashData(stream));
            fileFamilies = DirectWriteFontMetadata.ReadFamilies(sourcePath);
            if (fileFamilies.Count == 0) return FontImportStatus.InvalidFont;
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException or SecurityException)
        {
            return FontImportStatus.Failed;
        }

        lock (ImportGate)
        {
            var prefix = hash[..20].ToLowerInvariant();
            var userFonts = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Microsoft", "Windows", "Fonts");
            var destination = Path.Combine(userFonts, $"OpenSynapse-{prefix}{extension}");
            var kind = extension == ".otf" ? "OpenType" : "TrueType";
            var valueName = $"OpenSynapse Imported {prefix} ({kind})";
            var createdFile = false;
            var resourceAdded = false;
            var registryChanged = false;
            var invalidFont = false;
            var hadPreviousValue = false;
            string? previousValue = null;
            try
            {
                Directory.CreateDirectory(userFonts);
                if (!File.Exists(destination))
                {
                    var temporary = $"{destination}.tmp-{Guid.NewGuid():N}";
                    try
                    {
                        File.Copy(sourcePath, temporary, overwrite: false);
                        File.Move(temporary, destination, overwrite: false);
                        createdFile = true;
                    }
                    finally
                    {
                        try { File.Delete(temporary); }
                        catch (Exception exception) when (
                            exception is IOException or UnauthorizedAccessException)
                        {
                        }
                    }
                }
                else if (!HashMatches(destination, hash))
                {
                    return FontImportStatus.Failed;
                }

                using var key = Registry.CurrentUser.CreateSubKey(UserFontsRegistryPath, writable: true);
                if (key is null) throw new InvalidOperationException("The current-user font registry key is unavailable.");
                var registeredPath = key.GetValue(valueName) as string;
                var alreadyRegistered = !string.IsNullOrEmpty(registeredPath) && PathsEqual(registeredPath, destination);
                if (!alreadyRegistered)
                {
                    hadPreviousValue = registeredPath is not null;
                    previousValue = registeredPath;
                    key.SetValue(valueName, destination, RegistryValueKind.String);
                    registryChanged = true;
                }

                if (!LoadedPaths.Contains(destination))
                {
                    if (AddFontResourceW(destination) == 0)
                    {
                        invalidFont = true;
                        throw new InvalidDataException("Windows could not load the font file.");
                    }
                    resourceAdded = true;
                    LoadedPaths.Add(destination);
                }
                families = fileFamilies;
                return alreadyRegistered && !createdFile ? FontImportStatus.AlreadyRegistered : FontImportStatus.Imported;
            }
            catch (Exception exception) when (
                exception is IOException or UnauthorizedAccessException or SecurityException or
                    InvalidDataException or InvalidOperationException or ArgumentException or NotSupportedException)
            {
                try
                {
                    if (resourceAdded)
                    {
                        _ = RemoveFontResourceW(destination);
                        LoadedPaths.Remove(destination);
                    }
                }
                catch (Exception cleanupException) when (
                    cleanupException is EntryPointNotFoundException or DllNotFoundException)
                {
                }

                if (registryChanged)
                {
                    try
                    {
                        using var key = Registry.CurrentUser.OpenSubKey(UserFontsRegistryPath, writable: true);
                        if (key is not null)
                        {
                            if (hadPreviousValue) key.SetValue(valueName, previousValue ?? string.Empty);
                            else key.DeleteValue(valueName, throwOnMissingValue: false);
                        }
                    }
                    catch (Exception cleanupException) when (
                        cleanupException is IOException or UnauthorizedAccessException or SecurityException)
                    {
                    }
                }

                if (createdFile)
                {
                    try { File.Delete(destination); }
                    catch (Exception cleanupException) when (
                        cleanupException is IOException or UnauthorizedAccessException)
                    {
                    }
                }

                return invalidFont ? FontImportStatus.InvalidFont : FontImportStatus.Failed;
            }
        }
    }

    private static bool HashMatches(string path, string expectedHash)
    {
        try
        {
            using var stream = new FileStream(
                path, FileMode.Open, FileAccess.Read, FileShare.Read, 65536, FileOptions.SequentialScan);
            return string.Equals(Convert.ToHexString(SHA256.HashData(stream)), expectedHash, StringComparison.Ordinal);
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException or SecurityException)
        {
            return false;
        }
    }

    private static bool HasSupportedSfntSignature(string path)
    {
        Span<byte> header = stackalloc byte[4];
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (stream.Read(header) != header.Length) return false;
        var signature = ((uint)header[0] << 24) | ((uint)header[1] << 16) | ((uint)header[2] << 8) | header[3];
        return signature is 0x00010000 or 0x4F54544F or 0x74727565 or 0x74746366;
    }

    private static bool PathsEqual(string first, string second) =>
        string.Equals(
            Path.GetFullPath(first).TrimEnd(Path.DirectorySeparatorChar),
            Path.GetFullPath(second).TrimEnd(Path.DirectorySeparatorChar),
            StringComparison.OrdinalIgnoreCase);

    private static IReadOnlyList<string> EnumerateFontFamilies()
    {
        var families = new HashSet<string>(StringComparer.CurrentCultureIgnoreCase);
        var dc = GetDC(IntPtr.Zero);
        if (dc == IntPtr.Zero) return Array.Empty<string>();
        try
        {
            var query = new LogFont { CharSetByte = (byte)FontDefaultCharset, FaceName = string.Empty };
            FontEnumProc callback = (font, _, fontType, _) =>
            {
                if ((fontType & (TrueTypeFontType | DeviceFontType)) == 0) return 1;
                var logFont = Marshal.PtrToStructure<LogFont>(font);
                if (logFont.CharSetByte == SymbolCharset || NonTextFamilies.Contains(logFont.FaceName)) return 1;
                var name = logFont.FaceName;
                if (!string.IsNullOrWhiteSpace(name) && !name.StartsWith('@')) families.Add(name);
                return 1;
            };
            EnumFontFamiliesExW(dc, ref query, callback, IntPtr.Zero, 0);
            GC.KeepAlive(callback);
        }
        finally
        {
            ReleaseDC(IntPtr.Zero, dc);
        }

        return families.Order(StringComparer.CurrentCultureIgnoreCase).ToArray();
    }

    private const byte FontDefaultCharset = 1;
    private const byte SymbolCharset = 2;
    private const uint DeviceFontType = 0x0002;
    private const uint TrueTypeFontType = 0x0004;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct LogFont
    {
        public int Height, Width, Escapement, Orientation, Weight;
        public byte Italic, Underline, StrikeOut, CharSetByte, OutPrecision, ClipPrecision, Quality, PitchAndFamily;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string FaceName;
    }

    private delegate int FontEnumProc(IntPtr font, IntPtr metrics, uint fontType, IntPtr parameter);

    [DllImport("gdi32.dll", CharSet = CharSet.Unicode)]
    private static extern int EnumFontFamiliesExW(
        IntPtr dc, ref LogFont font, FontEnumProc callback, IntPtr parameter, uint flags);

    [DllImport("user32.dll")]
    private static extern IntPtr GetDC(IntPtr window);

    [DllImport("user32.dll")]
    private static extern int ReleaseDC(IntPtr window, IntPtr dc);

    [DllImport("gdi32.dll", CharSet = CharSet.Unicode)]
    private static extern int AddFontResourceW(string fileName);

    [DllImport("gdi32.dll", CharSet = CharSet.Unicode)]
    private static extern int RemoveFontResourceW(string fileName);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr SendMessageTimeoutW(
        IntPtr window, uint message, IntPtr wParam, IntPtr lParam, uint flags, uint timeout, out IntPtr result);
}
