using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace OpenSynapse.App;

/// <summary>
/// Shared brush instances repaint every page because all XAML references point at
/// the same brush objects. Switching theme mutates those instances instead of
/// replacing the resource dictionary, so no page reload is needed.
/// </summary>
internal static class AppThemeService
{
    private static readonly (string Key, Color Dark, Color Light)[] Palettes =
    [
        ("CanvasBrush", Color.FromArgb(255, 0x17, 0x17, 0x17), Color.FromArgb(255, 0xF3, 0xF3, 0xF3)),
        ("SurfaceBrush", Color.FromArgb(255, 0x20, 0x20, 0x20), Color.FromArgb(255, 0xFB, 0xFB, 0xFB)),
        ("SurfaceRaisedBrush", Color.FromArgb(255, 0x29, 0x29, 0x29), Color.FromArgb(255, 0xFF, 0xFF, 0xFF)),
        ("SurfaceMutedBrush", Color.FromArgb(255, 0x38, 0x38, 0x38), Color.FromArgb(255, 0xE5, 0xE5, 0xE5)),
        ("CardBrush", Color.FromArgb(255, 0x14, 0x14, 0x14), Color.FromArgb(255, 0xFF, 0xFF, 0xFF)),
        ("LineBrush", Color.FromArgb(255, 0x3A, 0x3A, 0x3A), Color.FromArgb(255, 0xD9, 0xD9, 0xD9)),
        ("LineStrongBrush", Color.FromArgb(255, 0x4C, 0x4C, 0x4C), Color.FromArgb(255, 0xC4, 0xC4, 0xC4)),
        ("DataBrush", Color.FromArgb(255, 0xF4, 0xF4, 0xF4), Color.FromArgb(255, 0x1A, 0x1A, 0x1A)),
        ("MutedBrush", Color.FromArgb(255, 0xB6, 0xB6, 0xB6), Color.FromArgb(255, 0x5D, 0x5D, 0x5D)),
    ];

    public static bool IsLightTheme { get; private set; }

    public static void Initialize(bool lightTheme)
    {
        IsLightTheme = lightTheme;
        ApplyPalette(lightTheme);
    }

    public static void SetTheme(bool lightTheme)
    {
        IsLightTheme = lightTheme;
        ApplyPalette(lightTheme);
    }

    public static Color GetCanvasColor() => IsLightTheme
        ? Color.FromArgb(255, 0xF3, 0xF3, 0xF3)
        : Color.FromArgb(255, 0x17, 0x17, 0x17);

    public static Color GetSurfaceColor() => IsLightTheme
        ? Color.FromArgb(255, 0xFB, 0xFB, 0xFB)
        : Color.FromArgb(255, 0x20, 0x20, 0x20);

    public static Color GetDataColor() => IsLightTheme
        ? Color.FromArgb(255, 0x1A, 0x1A, 0x1A)
        : Color.FromArgb(255, 0xF4, 0xF4, 0xF4);

    public static Color GetHoverColor() => IsLightTheme
        ? Color.FromArgb(255, 0xE0, 0xE0, 0xE0)
        : Color.FromArgb(255, 0x38, 0x38, 0x38);

    public static Color GetPressedColor() => IsLightTheme
        ? Color.FromArgb(255, 0xD1, 0xD1, 0xD1)
        : Color.FromArgb(255, 0x4C, 0x4C, 0x4C);

    private static void ApplyPalette(bool lightTheme)
    {
        var resources = Application.Current.Resources;
        foreach (var (key, dark, light) in Palettes)
        {
            if (resources[key] is SolidColorBrush brush)
            {
                brush.Color = lightTheme ? light : dark;
            }
        }
    }
}
