using System.Globalization;
using System.Text.RegularExpressions;
using OpenSynapse.Core.Lighting;
using OpenSynapse.Windows.Devices;

namespace OpenSynapse.App.ViewModels;

public sealed partial class RazerMappingAssetService
{
    private RazerMappingKeyboardLayout? LoadHostKeyboard(ushort productId, int editionId)
    {
        var inputs = RazerHostKeyboardCatalog.GetButtonIds(productId);
        // Missing manifests (0235/0237) and zone-only SVGs need a matching ANSI
        // template: full, tenkeyless or tenkeyless with media keys above Insert.
        ushort template = productId switch
        {
            0x02A3 => 0x0296,
            0x028F or 0x02A1 => 0x025D, // Ornata with dedicated media controls
            _ => inputs.Contains((byte)83) ? (ushort)0x021E : (ushort)0x0A24,
        };
        StudioKeyboardVisual? ornata = null;
        foreach (var (source, edition) in new[] { (productId, editionId), (productId, 0), (template, 0) }.Distinct())
        {
            if (_studio.TryGetOfflineCatalog(source, edition)?.Manifest is not { } manifest ||
                StudioKeyboardVisualBuilder.Build(manifest, _studio.TryReadSvgAsset) is not { } visual)
                continue;
            if (visual.Keys.Count == 0)
            {
                if (source is 0x028F or 0x02A1 or 0x02A3 && edition == 0) ornata = visual;
                continue;
            }

            // Resolve against the actual device, never the template's firmware table.
            var ids = RazerKeyboardKeyCatalog.Resolve(productId, visual.Keys);
            if (ids.Count != inputs.Count || !ids.Values.ToHashSet().SetEquals(inputs) ||
                !visual.Keys.Any(key => key.KeyName == "Function")) continue;

            // The mapping canvas hit-tests every named LED, including logos, macro
            // keys and underglow. Only keep the ordinary keys and the Fn legend.
            bool IsKey(string? name) => name is not null && (name == "Function" || ids.ContainsKey(name));
            var keys = visual.Keys.Where(key => IsKey(key.KeyName)).ToArray();
            var paths = visual.Paths.Where(path => path.Role is StudioSvgRole.Led or StudioSvgRole.Selection
                ? IsKey(path.KeyName) : source == productId).ToList();
            if (source != productId)
            {
                if (ornata is not null && keys.Where(k => k.KeyName != "Function").Select(k => ids[k.KeyName]).SequenceEqual(inputs) &&
                    OrnataKeyOutlines(ornata, keys) is { } original) return new(original, ids);

                // The ANSI templates have a single compound key legend (separate
                // from branding and media icons). Keep it readable in light mode.
                var legend = visual.Paths.Where(p => p.Role == StudioSvgRole.Lettering).MaxBy(p => p.Data.Length);
                var body = visual.Paths.FirstOrDefault(p => p.Role == StudioSvgRole.Product);
                if (legend is null || body is null) continue;
                paths.Add(body);
                paths.Add(legend);
            }
            return new(visual with { Paths = paths, Keys = keys }, ids);
        }

        return null;
    }

    // Ornata V3's LEDs identify zones. Its US outline instead contains one closed
    // path per key in KeyInput order (plus five case paths on the full size).
    // Keep the actual Fn legends, notably Delete/mute on the wired 02A3.
    private static StudioKeyboardVisual? OrnataKeyOutlines(StudioKeyboardVisual visual, StudioKeyboardKey[] keys)
    {
        if (keys.Length is not (84 or 104)) return null;
        var count = keys.Length == 84 ? 84 : 109;
        var outline = visual.Paths.FirstOrDefault(p => p.Role == StudioSvgRole.Product &&
            p.Stroke is not null && p.Data.Count(c => c == 'Z') == count);
        if (outline is null) return null;

        var shapes = outline.Data.Split('Z');
        var paths = visual.Paths.Where(p => p.Role is not (StudioSvgRole.Led or StudioSvgRole.Selection)).ToList();
        var targets = new StudioKeyboardKey[keys.Length];
        double x = 0, y = 0;
        for (var i = 0; i < keys.Length; i++)
        {
            // Z resets the pen to the preceding moveto. Make the next m absolute
            // so each key can be hit-tested independently of its neighbours.
            var move = Regex.Match(shapes[i], @"^[mM](-?[\d.]+)(?:,|(?=-))(-?[\d.]+)(?=[vhc])");
            if (!move.Success || !double.TryParse(move.Groups[1].Value, CultureInfo.InvariantCulture, out var dx) ||
                !double.TryParse(move.Groups[2].Value, CultureInfo.InvariantCulture, out var dy)) return null;
            x = shapes[i][0] == 'm' ? x + dx : dx;
            y = shapes[i][0] == 'm' ? y + dy : dy;
            var data = FormattableString.Invariant($"M{x:F2},{y:F2}{shapes[i][move.Length..]}Z");
            var key = targets[i] = keys[i] with { Data = data };
            paths.Add(outline with { Id = key.PathId, Data = data, Role = StudioSvgRole.Selection, KeyName = key.KeyName });
        }
        return visual with { Paths = paths, Keys = targets };
    }
}
