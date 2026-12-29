using System.Globalization;
using OpenSynapse.Core.Lighting;
using OpenSynapse.Core.Profiles;

namespace OpenSynapse.Core.DevicePacks;

public sealed record PackLed(string Id, int X, int Y, int Zone, int Index);
public sealed record PackLighting(bool Static, string Order, int Fps, IReadOnlyList<PackLed> Leds, StudioLedLayout Layout)
{
    internal static PackLighting Read(PackJson json)
    {
        json.Object("static", "order", "maxFps", "rows", "columns", "leds");
        var rows = json["rows"].Integer(1, 64);
        var cols = json["columns"].Integer(1, 64);
        var order = json["order"].Text();
        if (order is not ("RGB" or "BGR" or "GRB")) throw json["order"].Error("channel-order");
        var entries = json["leds"].Array(1, 128);
        var leds = new List<PackLed>();
        foreach (var item in entries)
        {
            item.Object("id", "x", "y", "zone", "index");
            var led = new PackLed(item["id"].Identifier(), item["x"].Integer(0, cols - 1), item["y"].Integer(0, rows - 1),
                item["zone"].Integer(0, 31), item["index"].Integer(0, entries.Length - 1));
            if (leds.Any(l => l.Id == led.Id || l.Index == led.Index || l.X == led.X && l.Y == led.Y)) throw item.Error("duplicate-led");
            leds.Add(led);
        }
        var layout = StudioLedLayout.Create(rows, cols, 1, entries.Length,
            leds.Select(l => new StudioLedMap(l.Y, l.X, 0, l.Index, l.Zone, l.Index)).ToArray());
        return new(json["static"].Boolean(), order, json["maxFps"].Integer(0, 60), leds.AsReadOnly(), layout);
    }
}

public readonly record struct PackStaticColor(byte R, byte G, byte B, byte Brightness)
{
    public LightingProfile Profile() => new()
    {
        Effect = "static", Parameters = { ["color"] = $"#{R:X2}{G:X2}{B:X2}", ["brightness"] = Brightness.ToString(CultureInfo.InvariantCulture) },
    };

    public static PackStaticColor? From(LightingProfile profile) => profile.Effect == "static" &&
        profile.Parameters.GetValueOrDefault("color") is { Length: 7 } value && value[0] == '#' &&
        int.TryParse(value.AsSpan(1), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out int rgb) &&
        byte.TryParse(profile.Parameters.GetValueOrDefault("brightness"), NumberStyles.None, CultureInfo.InvariantCulture, out var brightness)
        ? new((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb, brightness) : null;
}
