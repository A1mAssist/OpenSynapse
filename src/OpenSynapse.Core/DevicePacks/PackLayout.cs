namespace OpenSynapse.Core.DevicePacks;

public sealed record PackButton(string Id, string Label, bool Reserved, int X, int Y, int Width, int Height);
public sealed record PackView(string View, int Width, int Height, IReadOnlyList<PackButton> Buttons)
{
    internal static IReadOnlyList<PackView> Read(PackJson layout)
    {
        var views = new List<PackView>();
        var identities = new Dictionary<string, (string, bool)>();
        foreach (var view in layout.Object("views")["views"].Array(1, 3))
        {
            view.Object("view", "width", "height", "buttons");
            var name = view["view"].Text();
            if (name is not ("top" or "left" or "right") || views.Any(v => v.View == name)) throw view.Error("invalid-view");
            var width = view["width"].Integer(1, 4096);
            var height = view["height"].Integer(1, 4096);
            var buttons = new List<PackButton>();
            foreach (var item in view["buttons"].Array(1, 32))
            {
                item.Object("id", "label", "reserved", "x", "y", "width", "height");
                var id = item["id"].Identifier();
                var label = item["label"].Text();
                var reserved = item.Has("reserved") && item["reserved"].Boolean();
                if (buttons.Any(b => b.Id == id) || identities.TryGetValue(id, out var prior) && prior != (label, reserved))
                    throw item.Error("inconsistent-button");
                identities[id] = (label, reserved);
                var x = item["x"].Integer(0, width - 1);
                var y = item["y"].Integer(0, height - 1);
                buttons.Add(new(id, label, reserved, x, y, item["width"].Integer(1, width - x), item["height"].Integer(1, height - y)));
            }
            views.Add(new(name, width, height, buttons.AsReadOnly()));
        }
        return views.AsReadOnly();
    }
}
