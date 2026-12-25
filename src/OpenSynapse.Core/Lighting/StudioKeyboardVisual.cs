using System.Text.RegularExpressions;

namespace OpenSynapse.Core.Lighting;

/// <summary>A key shape that a mapping canvas can hit-test and select.</summary>
public sealed record StudioKeyboardKey(
    string KeyName,
    string PathId,
    string Data,
    string? SelectionGroup);

/// <summary>Renderable keyboard artwork plus the keys it exposes for mapping.</summary>
public sealed record StudioKeyboardVisual(
    double Width,
    double Height,
    IReadOnlyList<StudioSvgPath> Paths,
    IReadOnlyList<StudioKeyboardKey> Keys)
{
    /// <summary>True when the keys came from numbered keypad selection paths.</summary>
    public bool IsKeypad { get; init; }
}

/// <summary>
/// Builds a keyboard visual from a Chroma studio SVG. Product shell, lettering
/// and logo paths stay in <see cref="StudioKeyboardVisual.Paths"/>; only the
/// hit-testable <see cref="StudioKeyboardVisual.Keys"/> list is filtered.
/// </summary>
public static class StudioKeyboardVisualBuilder
{
    private static readonly Regex KeypadSelectionRegex = new(
        """^selection-(?<index>\d+)$""",
        RegexOptions.CultureInvariant);

    public static StudioKeyboardVisual Build(string svg)
    {
        var layout = StudioSvgLayoutParser.Parse(svg);
        return BuildVisual(layout, 0);
    }

    public static StudioKeyboardVisual? Build(StudioManifestDevice manifest)
        => Build(manifest, null);

    public static StudioKeyboardVisual? Build(
        StudioManifestDevice manifest,
        Func<string, string?>? svgFileResolver)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        var layout = StudioSvgParts.Select(manifest, svgFileResolver);
        return layout is null ? null : BuildVisual(layout, manifest.ProductId);
    }

    /// <summary>
    /// Keypads have numbered selection paths instead of keyboard key names.
    /// Their first N paths map to the keypad counters in bundle order.
    /// </summary>
    public static StudioKeyboardVisual? BuildKeypad(StudioManifestDevice manifest)
        => BuildKeypad(manifest, null);

    public static StudioKeyboardVisual? BuildKeypad(
        StudioManifestDevice manifest,
        Func<string, string?>? svgFileResolver)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        var layout = StudioSvgParts.Select(manifest, svgFileResolver);
        return layout is null ? null : BuildKeypad(layout);
    }

    private static StudioKeyboardVisual BuildVisual(StudioSvgLayout layout, ushort productId)
    {
        var paths = ResolveKeyNames(layout.Paths);
        var keys = ReadKeys(paths);
        // 02CD's packaged SVG paints all US key LEDs as one compound path. Split it
        // only when its geometry matches the six US rows exactly; never guess labels.
        if (keys.Count == 0 && productId == 0x02CD && TryBuildJoroKeyboard(layout) is { } joro)
        {
            return joro;
        }
        // 0244 ships no category, so its keypad must be recognised from the SVG itself:
        // 21 numbered selection paths, one of them the scroll click.
        if (keys.Count == 0 && LooksLikeKeypad(layout.Paths) && BuildKeypad(layout) is { } keypad)
        {
            return keypad;
        }

        return new StudioKeyboardVisual(layout.Width, layout.Height, paths, keys);
    }

    private static IReadOnlyList<StudioSvgPath> ResolveKeyNames(IReadOnlyList<StudioSvgPath> paths)
    {
        // Some keyboard SVGs identify a key only by paired keyW/selW IDs at the same grid cell.
        StudioSvgPath[]? resolved = null;
        foreach (var cell in paths.Select((path, index) => (path, index))
                     .Where(item => item.path.Role is StudioSvgRole.Led or StudioSvgRole.Selection &&
                         item.path.Row.HasValue && item.path.Col.HasValue)
                     .GroupBy(item => (item.path.Row, item.path.Col)))
        {
            if (cell.Count() != 2) continue;
            var (led, i) = cell.First();
            var (selection, j) = cell.Last();
            if (led.Role == StudioSvgRole.Selection) (led, i, selection, j) = (selection, j, led, i);
            if (led.Role != StudioSvgRole.Led || selection.Role != StudioSvgRole.Selection) continue;
            string name;
            if (led.KeyName == "Balkspace" && selection.KeyName == "Backspace") name = "Backspace";
            // HE TKL reuses the navigation LED names above Insert/Home/PageUp.
            else if (led.Row == 0 && led.KeyName is null && selection.KeyName is null &&
                (led.Id, selection.Id) is ("keyInsert-2", "selPrintScreen") or
                    ("keyHome-2", "selScrollLock") or ("keyPageUp-2", "selPause"))
                name = selection.Id == "selPause" ? "PauseBreak" : selection.Id[3..];
            else if (led.KeyName is null && selection.KeyName is null && led.Id.Length > 3 &&
                led.Id.StartsWith("key", StringComparison.Ordinal) && selection.Id == "sel" + led.Id[3..]) name = led.Id[3..];
            else continue;
            resolved ??= paths.ToArray();
            resolved[i] = led with { KeyName = name };
            resolved[j] = selection with { KeyName = name };
        }
        return resolved ?? paths;
    }

    private static readonly string?[] JoroKeyNames =
    [
        "Esc", "F1", "F2", "F3", "F4", "F5", "F6", "F7", "F8", "F9", "F10", "F11",
        "PrintScreen", "Insert", "Delete", "ScrollLock",
        "Tilde", "1", "2", "3", "4", "5", "6", "7", "8", "9", "0", "Dash", "Equal",
        "Backspace", "PageUp",
        "Tab", "Q", "W", "E", "R", "T", "Y", "U", "I", "O", "P",
        "StartSquareBracket", "EndSquareBracket", "Backslash", "PageDown",
        "Caps", "A", "S", "D", "F", "G", "H", "J", "K", "L", "SemiColon", "Apostrophe",
        "Enter", "Home",
        "LeftShift", "Z", "X", "C", "V", "B", "N", "M", "Comma", "Dot", "ForwardSlash",
        "RightShift", "UpArrow", "End",
        "LeftCtrl", null, null, "LeftAlt", "Space", "RightAlt", null, null, "RightCtrl",
        "LeftArrow", "DownArrow", "RightArrow",
    ];

    private static StudioKeyboardVisual? TryBuildJoroKeyboard(StudioSvgLayout layout)
    {
        var leds = layout.Paths.Where(path => path.Role == StudioSvgRole.Led).Take(2).ToArray();
        if (leds is not [var led] || led.Data.Contains('m')) return null;

        var pieces = new List<string>();
        for (var start = led.Data.IndexOf('M'); start >= 0;)
        {
            var next = led.Data.IndexOf('M', start + 1);
            var piece = led.Data[start..(next < 0 ? led.Data.Length : next)].Trim();
            if (piece.Length > 0) pieces.Add(piece);
            start = next;
        }
        if (pieces.Count != JoroKeyNames.Length) return null;

        var shapes = new List<(string Data, double X, double Y)>(pieces.Count);
        foreach (var piece in pieces)
        {
            if (!SvgPathData.TryGetBounds(piece, out var minX, out var minY, out var maxX, out var maxY))
                return null;
            shapes.Add((piece, (minX + maxX) / 2, (minY + maxY) / 2));
        }

        var rows = new List<List<(string Data, double X, double Y)>>();
        foreach (var shape in shapes.OrderBy(shape => shape.Y))
        {
            if (rows.Count == 0 || shape.Y - rows[^1][0].Y > 25) rows.Add([]);
            rows[^1].Add(shape);
        }
        int[] expectedRows = [16, 15, 15, 14, 14, 12];
        if (rows.Count != expectedRows.Length ||
            rows.Where((row, index) => row.Count != expectedRows[index]).Any())
        {
            return null;
        }

        var splitPaths = new List<StudioSvgPath>(JoroKeyNames.Length);
        var keys = new List<StudioKeyboardKey>(JoroKeyNames.Count(name => name is not null));
        var nameIndex = 0;
        foreach (var shape in rows.SelectMany(row => row.OrderBy(shape => shape.X)))
        {
            var keyName = JoroKeyNames[nameIndex];
            var pathId = FormattableString.Invariant($"{led.Id}-{nameIndex:D2}");
            splitPaths.Add(led with
            {
                Id = pathId,
                Data = shape.Data,
                Role = StudioSvgRole.Led,
                Row = null,
                Col = null,
                KeyName = keyName,
            });
            if (keyName is not null)
            {
                keys.Add(new StudioKeyboardKey(keyName, pathId, shape.Data, led.SelectionGroup));
            }
            nameIndex++;
        }

        var paths = new List<StudioSvgPath>(layout.Paths.Count + splitPaths.Count - 1);
        foreach (var path in layout.Paths)
        {
            if (ReferenceEquals(path, led)) paths.AddRange(splitPaths);
            else paths.Add(path);
        }
        return new StudioKeyboardVisual(layout.Width, layout.Height, paths, keys);
    }

    private static bool LooksLikeKeypad(IReadOnlyList<StudioSvgPath> paths)
    {
        var numbered = 0;
        var hasScroll = false;
        foreach (var path in paths)
        {
            if (path.Role != StudioSvgRole.Selection ||
                !KeypadSelectionRegex.IsMatch(path.Id))
            {
                continue;
            }

            numbered++;
            hasScroll |= path.SelectionGroup?.Contains("scroll", StringComparison.OrdinalIgnoreCase) == true ||
                path.Id.Contains("scroll", StringComparison.OrdinalIgnoreCase);
        }

        return numbered == 21 && hasScroll;
    }

    private static StudioKeyboardVisual? BuildKeypad(StudioSvgLayout layout)
    {
        var keys = new List<StudioKeyboardKey>();
        var keyNames = new Dictionary<string, string>(StringComparer.Ordinal);
        var keyIndex = 0;
        foreach (var path in layout.Paths)
        {
            if (path.Role != StudioSvgRole.Selection ||
                !KeypadSelectionRegex.IsMatch(path.Id))
            {
                continue;
            }

            var isScroll = path.SelectionGroup?.Contains("scroll", StringComparison.OrdinalIgnoreCase) == true ||
                path.Id.Contains("scroll", StringComparison.OrdinalIgnoreCase);
            var keyName = isScroll ? "scroll" : $"key{++keyIndex}";
            keyNames[path.Id] = keyName;
            keys.Add(new StudioKeyboardKey(keyName, path.Id, path.Data, path.SelectionGroup));
        }

        if (keys.Count == 0)
        {
            return null;
        }

        var paths = layout.Paths
            .Select(path => keyNames.TryGetValue(path.Id, out var keyName)
                ? path with { KeyName = keyName }
                : path)
            .ToArray();
        return new StudioKeyboardVisual(layout.Width, layout.Height, paths, keys) { IsKeypad = true };
    }

    private static IReadOnlyList<StudioKeyboardKey> ReadKeys(IReadOnlyList<StudioSvgPath> paths)
    {
        var keys = new List<StudioKeyboardKey>();
        var indexByName = new Dictionary<string, int>(StringComparer.Ordinal);
        var ledNames = new HashSet<string>(StringComparer.Ordinal);

        foreach (var path in paths)
        {
            if (path.Role is not (StudioSvgRole.Led or StudioSvgRole.Selection)) continue;
            if (string.IsNullOrWhiteSpace(path.KeyName)) continue;
            if (IsLogo(path.KeyName, path.SelectionGroup)) continue;

            var key = new StudioKeyboardKey(path.KeyName, path.Id, path.Data, path.SelectionGroup);
            if (!indexByName.TryGetValue(path.KeyName, out var index))
            {
                indexByName[path.KeyName] = keys.Count;
                keys.Add(key);
                if (path.Role == StudioSvgRole.Led) ledNames.Add(path.KeyName);
            }
            else if (path.Role == StudioSvgRole.Led && !ledNames.Contains(path.KeyName))
            {
                keys[index] = key;
                ledNames.Add(path.KeyName);
            }
        }

        return keys;
    }

    private static bool IsLogo(string keyName, string? selectionGroup) =>
        keyName.Equals("Logo", StringComparison.OrdinalIgnoreCase) ||
        selectionGroup?.Contains("logo", StringComparison.OrdinalIgnoreCase) == true;
}
