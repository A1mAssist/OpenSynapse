using System.Runtime.InteropServices;
using OpenSynapse.Core.Sensors;
using static OpenSynapse.Windows.Lifecycle.TaskbarStatusNative;

namespace OpenSynapse.Windows.Lifecycle;

public sealed partial class TaskbarStatusWindow
{
    private TaskbarStatusAppearance _appearance = new();
    private static readonly Lazy<IReadOnlyList<string>> FontFamilies = new(EnumerateFontFamilies);

    public static IReadOnlyList<string> GetFontFamilies() => FontFamilies.Value;

    public void SetAppearance(TaskbarStatusAppearance appearance)
    {
        appearance = appearance.Normalize();
        if (_disposed || _appearance == appearance) return;
        var fontChanged = _appearance.FontFamily != appearance.FontFamily || _appearance.FontSize != appearance.FontSize;
        _appearance = appearance;
        foreach (var surface in _surfaces)
        {
            if (fontChanged) CreateFonts(surface);
            surface.LastRect = default;
        }
        EnsureAttached();
        InvalidateAll();
    }

    private double ContentScale(StatusSurface surface) => surface.Dpi / 96.0 * surface.SizeScale;

    // Black is the window's transparent color key; requested black must stay visible.
    internal static uint ToColorRef(uint rgb) => rgb == 0 ? Rgb(1, 1, 1) :
        Rgb((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);

    private static IReadOnlyList<string> EnumerateFontFamilies()
    {
        EnsureDisplayFonts();
        var families = new HashSet<string>(StringComparer.CurrentCultureIgnoreCase)
            { TaskbarStatusAppearance.DefaultFontFamily, "Segoe UI" };
        var dc = GetDC(IntPtr.Zero);
        if (dc == IntPtr.Zero) return families.ToArray();
        try
        {
            var query = new LogFont { CharSet = (byte)DefaultCharset, FaceName = string.Empty };
            FontEnumProc callback = (font, _, _, _) =>
            {
                var name = Marshal.PtrToStructure<LogFont>(font).FaceName;
                if (!string.IsNullOrWhiteSpace(name) && !name.StartsWith('@')) families.Add(name);
                return 1;
            };
            EnumFontFamiliesExW(dc, ref query, callback, IntPtr.Zero, 0);
        }
        finally { ReleaseDC(IntPtr.Zero, dc); }
        return families.Order(StringComparer.CurrentCultureIgnoreCase).ToArray();
    }

    [StructLayout(LayoutKind.Sequential, CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    private struct LogFont
    {
        public int Height, Width, Escapement, Orientation, Weight;
        public byte Italic, Underline, StrikeOut, CharSet, OutPrecision, ClipPrecision, Quality, PitchAndFamily;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string FaceName;
    }
    private delegate int FontEnumProc(IntPtr font, IntPtr metrics, uint fontType, IntPtr parameter);
    [DllImport("gdi32.dll", CharSet = CharSet.Unicode)]
    private static extern int EnumFontFamiliesExW(IntPtr dc, ref LogFont font, FontEnumProc callback, IntPtr parameter, uint flags);
}
