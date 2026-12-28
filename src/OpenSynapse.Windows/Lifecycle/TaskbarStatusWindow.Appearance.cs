using OpenSynapse.Core.Sensors;
using OpenSynapse.Windows.Fonts;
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
            surface.NeedsRedraw = true;
        }
        EnsureAttached();
    }

    private double ContentScale(StatusSurface surface) => surface.Dpi / 96.0 * surface.SizeScale;

    internal static uint ToColorRef(uint rgb) =>
        Rgb((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);

    private static IReadOnlyList<string> EnumerateFontFamilies()
    {
        EnsureDisplayFonts();
        var families = new HashSet<string>(
            InstalledFontLibrary.GetFontFamilies(), StringComparer.CurrentCultureIgnoreCase)
        {
            TaskbarStatusAppearance.DefaultFontFamily,
            "Segoe UI",
        };
        return families.Order(StringComparer.CurrentCultureIgnoreCase).ToArray();
    }
}
