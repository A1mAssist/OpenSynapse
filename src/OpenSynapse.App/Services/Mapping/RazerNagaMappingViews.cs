using OpenSynapse.Core.Devices;
using OpenSynapse.Windows.Input;

namespace OpenSynapse.App.ViewModels;

internal sealed record NagaMappingKey(byte ButtonId, string Label, double X, double Y, double Width, double Height);
internal sealed record NagaMappingView(string Id, string NameKey, string ImageFile, IReadOnlyList<NagaMappingKey> Keys);

internal static class RazerNagaMappingViews
{
    internal const double SourceWidth = 300;
    internal const double SourceHeight = 340;

    internal static bool IsNaga(ushort productId) => RazerNagaSideButtons.IsNaga(0x1532, productId, null);

    // Coordinates come from the matching Razer bundle: drawLine dots minus the 5px
    // canvas offset, or inset bounds of its side-panel SVG hit paths (300 x 340).
    // Pin each verified image filename so changed CDN art falls back to the list.
    internal static IReadOnlyList<NagaMappingView> ForProduct(ushort productId) =>
        RazerProductAliases.Canonical(productId) switch
        {
        0x0067 or 0x0093 =>
        [
            new("top", "RazerMappingViewTop", "prd-3x.9ea03634.avif", TrinityTop),
            new("side2", "RazerMappingViewSide2", "prd-sideview-1-3x.db5337f9.avif", TrinitySide2),
            new("side7", "RazerMappingViewSide7", "prd-sideview-2-3x.8fbf1a71.avif", TrinitySide7),
            new("side12", "RazerMappingViewSide12", "prd-sideview-3-3x.b48663df.avif", TrinitySide12),
        ],
        0x008D =>
        [
            new("top", "RazerMappingViewTop", "prd-3x.5ccbbea3.avif", LeftHandedTop),
            new("side12", "RazerMappingViewSide12", "prd-sideview-3-3x.74f6871a.avif", LeftHandedSide12),
        ],
        0x008F =>
        [
            new("top", "RazerMappingViewTop", "prd-3x.29c77251.avif", TrinityTop),
            new("side2", "RazerMappingViewSide2", "prd-sideview-1-3x.438707e7.avif", TrinitySide2),
            new("side6", "RazerMappingViewSide6", "prd-sideview-2-3x.1f383ec1.avif", ProSide6),
            new("side12", "RazerMappingViewSide12", "prd-sideview-3-3x.4fcb3b97.avif", TrinitySide12),
        ],
        0x0096 =>
        [
            new("top", "RazerMappingViewTop", "prd-3x.cb4e0910.avif", XTop),
            new("side12", "RazerMappingViewSide12", "prd-sideview-3-3x.32bbc665.avif", TrinitySide12),
        ],
        0x00A7 =>
        [
            new("top", "RazerMappingViewTop", "prd-3x.008d69d4.avif", V2ProTop),
            new("side2", "RazerMappingViewSide2", "prd-sideview-1-3x.6bd83794.avif", TrinitySide2),
            new("side6", "RazerMappingViewSide6", "prd-sideview-2-3x.efccd531.avif", ProSide6),
            new("side12", "RazerMappingViewSide12", "prd-sideview-3-3x.6ed39ad6.avif", TrinitySide12),
        ],
        0x00B4 =>
        [
            new("top", "RazerMappingViewTop", "prd-3x.93226919.avif", V2HyperSpeedTop),
            new("side12", "RazerMappingViewSide12", "prd-sideview-3-3x.e21ef887.avif", V2HyperSpeedSide12),
        ],
        _ => [],
    };

    private static readonly NagaMappingKey[] TrinityTop =
    [
        new(0x02, "2", 176.5, 55.5, 14, 12),
        new(0x09, "↑", 143.5, 75.5, 14, 12),
        new(0x35, "→", 159.5, 95.5, 14, 12),
        new(0x0A, "↓", 143.5, 117.5, 14, 12),
        new(0x0B, "DPI+", 143.5, 133.5, 14, 12),
        new(0x0C, "DPI−", 143.5, 153.5, 14, 12),
        new(0x01, "1", 109.5, 53.5, 14, 12),
        new(0x03, "3", 143.5, 95.5, 14, 12),
        new(0x34, "←", 127.5, 95.5, 14, 12),
    ];

    private static readonly NagaMappingKey[] TrinitySide2 =
    [
        new(0x05, "5", 169.5, 146.5, 22, 22),
        new(0x04, "4", 171.5, 176.5, 22, 22),
    ];

    private static readonly NagaMappingKey[] TrinitySide7 =
    [
        new(0x50, "1", 145.4, 147.2, 16.2, 9.6),
        new(0x51, "2", 170.2, 149.4, 12.6, 13.2),
        new(0x52, "3", 180.6, 169.4, 7.8, 16.2),
        new(0x53, "4", 131, 156.8, 12, 14.4),
        new(0x54, "5", 131, 182.8, 12, 14.4),
        new(0x55, "6", 145.4, 197.3, 16.2, 9.6),
        new(0x56, "7", 170.2, 191.4, 12.6, 13.2),
    ];

    private static readonly NagaMappingKey[] TrinitySide12 =
    [
        new(0x40, "1", 134.44, 149.66, 10.92, 10.98),
        new(0x41, "2", 152.4, 145.6, 10.2, 10.8),
        new(0x42, "3", 169.38, 142.06, 10.44, 10.38),
        new(0x43, "4", 136.52, 169.28, 10.86, 9.84),
        new(0x44, "5", 154.3, 165.2, 9.9, 9.6),
        new(0x45, "6", 171.94, 160.96, 11.52, 9.78),
        new(0x46, "7", 138.52, 186.24, 10.86, 9.72),
        new(0x47, "8", 156.4, 182.2, 10.2, 9.6),
        new(0x48, "9", 173.8, 177.96, 11.4, 9.78),
        new(0x49, "10", 140.52, 203.28, 10.86, 9.84),
        new(0x4A, "11", 158.4, 199.2, 10.2, 9.6),
        new(0x4B, "12", 175.4, 194.94, 10.2, 9.72),
    ];

    private static readonly NagaMappingKey[] LeftHandedTop =
    [
        new(0x02, "2", 117.5, 54.5, 14, 12),
        new(0x09, "↑", 143.5, 75.5, 14, 12),
        new(0x35, "→", 126.5, 96.5, 14, 12),
        new(0x0A, "↓", 143.5, 117.5, 14, 12),
        new(0x0B, "DPI+", 143.5, 133.5, 14, 12),
        new(0x0C, "DPI−", 143.5, 153.5, 14, 12),
        new(0x01, "1", 175.5, 56.5, 14, 12),
        new(0x03, "3", 143.5, 96.5, 14, 12),
        new(0x34, "←", 159.5, 96.5, 14, 12),
    ];

    private static readonly NagaMappingKey[] LeftHandedSide12 =
    [
        new(0x40, "1", 118.88, 156.5, 13.14, 13.8),
        new(0x41, "2", 140.72, 162.32, 12.36, 13.56),
        new(0x42, "3", 160.78, 167.7, 12.54, 12.9),
        new(0x43, "4", 115.4, 175.96, 14.1, 13.38),
        new(0x44, "5", 138.34, 183.58, 11.82, 11.94),
        new(0x45, "6", 157.86, 189, 12.78, 11.4),
        new(0x46, "7", 113.68, 194.06, 13.74, 13.68),
        new(0x47, "8", 135.76, 202.14, 11.58, 12.12),
        new(0x48, "9", 155.66, 207.62, 12.48, 11.46),
        new(0x49, "10", 113.48, 212.76, 11.94, 13.08),
        new(0x4A, "11", 133.4, 220.38, 11.7, 11.64),
        new(0x4B, "12", 153.04, 226.26, 12.42, 10.68),
    ];

    private static readonly NagaMappingKey[] ProSide6 =
    [
        // Fallback bounds; interactive hit areas use the matching factory SVG outlines.
        new(0x50, "1", 170.275, 144.55, 11.55, 13.9),
        new(0x51, "2", 178.05, 170.025, 7.9, 13.25),
        new(0x52, "3", 175.425, 196.3, 9.65, 13.6),
        new(0x55, "6", 159.525, 147.525, 9.85, 13.25),
        new(0x54, "5", 164.475, 171.425, 7.95, 12.05),
        new(0x53, "4", 165.175, 195.65, 7.35, 13.1),
    ];

    private static readonly NagaMappingKey[] XTop =
    [
        new(0x02, "2", 176.5, 55.5, 14, 12),
        new(0x09, "↑", 143.5, 75.5, 14, 12),
        new(0x0A, "↓", 143.5, 117.5, 14, 12),
        new(0x60, "DPI", 143.5, 138.5, 14, 12),
        new(0x01, "1", 109.5, 53.5, 14, 12),
        new(0x03, "3", 143.5, 95.5, 14, 12),
    ];

    private static readonly NagaMappingKey[] V2ProTop =
    [
        new(0x02, "2", 176.5, 55.5, 14, 12),
        new(0x09, "↑", 143.5, 75.5, 14, 12),
        new(0x35, "→", 159.5, 95.5, 14, 12),
        new(0x0A, "↓", 143.5, 117.5, 14, 12),
        new(0x01, "1", 109.5, 53.5, 14, 12),
        new(0x03, "3", 143.5, 95.5, 14, 12),
        new(0x34, "←", 127.5, 95.5, 14, 12),
        new(0x6D, "↕", 143.5, 138.5, 14, 12),
        new(0x60, "DPI", 143.5, 156.5, 14, 12),
    ];

    private static readonly NagaMappingKey[] V2HyperSpeedTop =
    [
        new(0x01, "1", 109.5, 53.5, 14, 12),
        new(0x0B, "DPI+", 82.5, 71.5, 14, 12),
        new(0x0C, "DPI−", 82.5, 96.5, 14, 12),
        new(0x34, "←", 123.5, 99.5, 14, 12),
        new(0x02, "2", 176.5, 55.5, 14, 12),
        new(0x09, "↑", 143.5, 75.5, 14, 12),
        new(0x03, "3", 143.5, 91.5, 14, 12),
        new(0x35, "→", 159.5, 101.5, 14, 12),
        new(0x0A, "↓", 143.5, 116.5, 14, 12),
    ];

    private static readonly NagaMappingKey[] V2HyperSpeedSide12 =
    [
        new(0x40, "1", 130.63, 139.252, 11.52, 11.586),
        new(0x41, "2", 149.586, 134.968, 10.758, 11.394),
        new(0x42, "3", 167.492, 131.232, 11.016, 10.956),
        new(0x43, "4", 132.82, 160.95, 11.46, 10.38),
        new(0x44, "5", 151.582, 156.646, 10.446, 10.128),
        new(0x45, "6", 170.192, 152.17, 12.156, 10.32),
        new(0x46, "7", 134.93, 179.848, 11.46, 10.254),
        new(0x47, "8", 153.796, 175.586, 10.758, 10.128),
        new(0x48, "9", 172.158, 171.11, 12.024, 10.32),
        new(0x49, "10", 137.04, 197.82, 11.46, 10.38),
        new(0x4A, "11", 155.906, 193.516, 10.758, 10.128),
        new(0x4B, "12", 173.838, 189.02, 10.764, 10.26),
    ];
}
