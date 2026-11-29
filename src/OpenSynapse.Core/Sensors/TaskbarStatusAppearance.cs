using System.Globalization;

namespace OpenSynapse.Core.Sensors;

public sealed record TaskbarStatusAppearance
{
    public const string DefaultFontFamily = "Titillium Web SemiBold";
    public string FontFamily { get; init; } = DefaultFontFamily;
    public double FontSize { get; init; } = 14;
    public string? TextColor { get; init; }
    public string? AccentColor { get; init; }

    public TaskbarStatusAppearance Normalize() => this with
    {
        FontFamily = string.IsNullOrWhiteSpace(FontFamily) || FontFamily.Length > 31 || FontFamily.Any(char.IsControl)
            ? DefaultFontFamily : FontFamily.Trim(),
        FontSize = double.IsFinite(FontSize) ? Math.Clamp(FontSize, 10, 22) : 14,
        TextColor = NormalizeColor(TextColor),
        AccentColor = NormalizeColor(AccentColor),
    };

    public uint ResolveTextColor(bool dark) => ParseColor(TextColor) ?? (dark ? 0xFFFFFFu : 0x010101u);
    public uint ResolveAccentColor(bool dark) => ParseColor(AccentColor) ?? (dark ? 0x44D62Cu : 0x1B5E20u);
    public uint ResolveChargingColor(bool dark = true) => ParseColor(AccentColor) ?? (dark ? 0x44D62Cu : 0x1B5E20u);

    public uint ResolveAccentBackground(bool dark)
    {
        if (ParseColor(AccentColor) is not { } accent) return dark ? 0x1B3621u : 0xE2F4DEu;
        var background = dark ? 32 : 243;
        uint Blend(int shift) => (uint)Math.Round(background * 0.82 + ((accent >> shift) & 255) * 0.18);
        return (Blend(16) << 16) | (Blend(8) << 8) | Blend(0);
    }

    private static string? NormalizeColor(string? value) => ParseColor(value) is { } rgb ? $"#{rgb:X6}" : null;
    private static uint? ParseColor(string? value) => value is { Length: 7 } && value[0] == '#' &&
        uint.TryParse(value.AsSpan(1), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var rgb) ? rgb : null;
}
