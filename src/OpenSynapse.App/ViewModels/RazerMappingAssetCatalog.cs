namespace OpenSynapse.App.ViewModels;

using OpenSynapse.Core.Devices;
using OpenSynapse.Core.Lighting;

/// <summary>One button hotspot in source-image pixels.</summary>
public readonly record struct RazerMappingPoint(double X, double Y, bool IsLeft);

/// <summary>
/// A device image plus the hotspot map from that product's own Razer UI bundle.
/// Models without an evidenced image and hotspot map keep the table-only fallback.
/// </summary>
public sealed record RazerMappingImageLayout(
    Uri ImageUri,
    double SourceWidth,
    double SourceHeight,
    IReadOnlyDictionary<byte, RazerMappingPoint> Hotspots)
{
    public IReadOnlyDictionary<byte, string>? ButtonNames { get; init; }
}

/// <summary>A keyboard SVG plus the firmware key id resolved for each key name.</summary>
public sealed record RazerMappingKeyboardLayout(
    StudioKeyboardVisual Visual,
    IReadOnlyDictionary<string, byte> ButtonIdsByKeyName)
{
    /// <summary>Official product photo drawn under the key paths; null for a Chroma SVG.</summary>
    public Uri? BackgroundImage { get; init; }

    /// <summary>Embedded Synapse 2 photo used when Razer's product CDN has no page.</summary>
    public string? BackgroundImageData { get; init; }

    /// <summary>Official wheel widget art, base64 PNG; null when the product has no wheel widget.</summary>
    public string? ScrollImageData { get; init; }

    /// <summary>Official D-pad centre art, base64 PNG; null when the product has no D-pad widget.</summary>
    public string? DpadImageData { get; init; }
}

/// <summary>Optional device art. Null members mean the table-only fallback is used.</summary>
public sealed record RazerMappingVisual(
    RazerMappingImageLayout? Mouse,
    RazerMappingKeyboardLayout? Keyboard,
    string? Error)
{
    public static RazerMappingVisual Empty { get; } = new(null, null, null);
    public bool HasVisual => Mouse is not null || Keyboard is not null;
}

/// <summary>
/// Hotspots that the product bundle itself does not expose. Coordinates are
/// source-image pixels, taken from the official mapping page's drawLines().
/// </summary>
internal static class RazerMappingKnownHotspots
{
    // Basilisk V4 Pro (00E2/00E3): products/226/ui/static/js/165.b1a7ebe7.chunk.js.
    // li[] coordinates in the 310x340 canvas, converted to the 200x320 prd.svg
    // placed at (55, 10) by 165.461e42c1.chunk.css.
    internal static IReadOnlyDictionary<byte, RazerMappingPoint> BasiliskV4Pro { get; } =
        new Dictionary<byte, RazerMappingPoint>
        {
            [0x01] = new(87.5, 46.5, true),
            [0x02] = new(151.5, 51.5, false),
            [0x03] = new(112.5, 87.5, true),
            [0x09] = new(112.5, 66.5, false),
            [0x34] = new(95.5, 94.5, true),
            [0x35] = new(127.5, 94.5, false),
            [0x39] = new(48.5, 103.5, true),
            [0x0A] = new(112.5, 120.5, false),
            [0x04] = new(50.5, 190.5, true),
            [0x05] = new(47.5, 160.5, true),
            [0x6A] = new(112.5, 130.5, false),
            [0x60] = new(112.5, 146.5, false),
            [0x0E] = new(66.5, 65.5, true),
            [0x80] = new(45.5, 129.5, true),
        };

    // Razer Viper (0078): products/120/ui/static/js/main.90154a92.js.
    // drawLines() authors a 310x340 canvas; the 3x product image is 900x1024.
    // 0x04/0x05 are the left side buttons; 0x06/0x07 are the right side buttons.
    // 0x0E is the DPI button under the wheel.
    internal static IReadOnlyDictionary<byte, RazerMappingPoint> Viper { get; } =
        new Dictionary<byte, RazerMappingPoint>
        {
            [0x01] = new(349.5, 166.5, true),
            [0x02] = new(550.5, 166.5, false),
            [0x03] = new(451.5, 259.5, true),
            [0x04] = new(271.5, 541.5, true),
            [0x05] = new(265.5, 427.5, true),
            [0x06] = new(631.5, 541.5, false),
            [0x07] = new(637.5, 427.5, false),
            [0x09] = new(451.5, 208.5, false),
            [0x0A] = new(451.5, 313.5, false),
            [0x0E] = new(451.5, 751.5, true),
        };

    internal static RazerMappingImageLayout Apply(ushort productId, RazerMappingImageLayout layout)
    {
        var basilisk = RazerProductAliases.Canonical(productId) == 0x00E2 && layout.Hotspots.Count == 0;
        if (!basilisk && productId is not (0x0078 or 0x007A or 0x0091))
        {
            return layout;
        }

        var scaleX = layout.SourceWidth / (basilisk ? 200.0 : 900.0);
        var scaleY = layout.SourceHeight / (basilisk ? 320.0 : 1024.0);
        var hotspots = (basilisk ? BasiliskV4Pro : Viper).ToDictionary(
            pair => pair.Key,
            pair => new RazerMappingPoint(
                pair.Value.X * scaleX,
                pair.Value.Y * scaleY,
                pair.Value.IsLeft));
        return layout with { Hotspots = hotspots };
    }
}
