using System.Text.Json.Nodes;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using OpenSynapse.Core.DevicePacks;

namespace OpenSynapse.App.Views;

internal static class PackAuthorLayout
{
    private static JsonObject? ContainingView(JsonObject? selected) => selected?["buttons"] is JsonArray ? selected :
        selected?.Parent?.Parent is JsonObject view && view["buttons"] is JsonArray ? view : null;

    public static JsonObject AddButton(PackAuthorDraft draft, JsonObject? selected, bool newView)
    {
        var views = draft.GetOrAddLayout()["views"]!.AsArray();
        var view = newView ? null : ContainingView(selected) ?? views.FirstOrDefault()?.AsObject();
        if (view is null)
        {
            if (views.Count >= 3) throw new InvalidDataException("layout.json.views: array-size");
            var name = new[] { "top", "left", "right" }.First(key => views.All(v => v!["view"]!.ToString() != key));
            view = new JsonObject { ["view"] = name, ["width"] = 400, ["height"] = 600, ["buttons"] = new JsonArray() };
            views.Add(view);
        }
        var buttons = view["buttons"]!.AsArray();
        if (buttons.Count >= 32) throw new InvalidDataException("layout.json.buttons: array-size");
        var all = views.SelectMany(v => v!["buttons"]!.AsArray());
        var id = FreeId(all, "button");
        var w = Math.Max(1, view["width"]!.GetValue<int>() / 4);
        var h = Math.Max(1, view["height"]!.GetValue<int>() / 8);
        var button = new JsonObject
        {
            ["id"] = id, ["label"] = id, ["reserved"] = false, ["x"] = buttons.Count % 4 * w,
            ["y"] = buttons.Count / 4 * h, ["width"] = w, ["height"] = h,
        };
        buttons.Add(button);
        return button;
    }

    private static string FreeId(IEnumerable<JsonNode?> items, string prefix)
    {
        var ids = items.Select(item => item!["id"]!.ToString()).ToHashSet();
        int next = 1;
        while (ids.Contains($"{prefix}-{next}")) next++;
        return $"{prefix}-{next}";
    }

    public static JsonObject AddLed(PackAuthorDraft draft)
    {
        var lighting = draft.GetOrAddLighting();
        var leds = lighting["leds"]!.AsArray();
        if (leds.Count >= 128) throw new InvalidDataException("lighting.json.leds: array-size");
        var rows = lighting["rows"]!.GetValue<int>();
        var columns = lighting["columns"]!.GetValue<int>();
        if (rows is < 1 or > 64 || columns is < 1 or > 64) throw new InvalidDataException("lighting.json: integer-range");
        var cells = leds.Select(l => (l!["x"]!.GetValue<int>(), l["y"]!.GetValue<int>())).ToHashSet();
        int index = 0;
        while (cells.Contains((index % columns, index / columns))) index++;
        if (index >= rows * columns)
        {
            if (rows < 64) lighting["rows"] = rows + 1;
            else
            {
                lighting["columns"] = ++columns;
                index = columns - 1;
            }
        }
        var led = new JsonObject { ["id"] = FreeId(leds, "led"), ["x"] = index % columns, ["y"] = index / columns,
            ["zone"] = 0, ["index"] = leds.Count };
        leds.Add(led);
        return led;
    }

    public static void Remove(PackAuthorDraft draft, string document, JsonObject selected)
    {
        if (document.StartsWith("fixtures/", StringComparison.Ordinal)) { draft.Remove(document); return; }
        if (selected.Parent is not JsonArray entries) return;
        entries.Remove(selected);
        if (document == "lighting.json" && entries.Count > 0)
        {
            var oldIndex = selected["index"]!.GetValue<int>();
            foreach (var led in entries)
            {
                var index = led!["index"]!.GetValue<int>();
                if (index > oldIndex) led["index"] = index - 1;
            }
        }
        if (entries.Count != 0) return;
        if (entries.Parent is JsonObject { Parent: JsonArray views } view)
        {
            views.Remove(view);
            if (views.Count != 0) return;
        }
        draft.Remove(document);
    }

    public static Grid Map(PackLighting lighting, Action<int> focus)
    {
        var height = lighting.Layout.MatrixRows;
        var width = lighting.Layout.MatrixColumns;
        var grid = new Grid { Width = width * 40, Height = height * 40, BorderThickness = new(1),
            BorderBrush = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["LineBrush"] };
        for (int i = 0; i < width; i++) grid.ColumnDefinitions.Add(new());
        for (int i = 0; i < height; i++) grid.RowDefinitions.Add(new());
        foreach (var led in lighting.Leds)
        {
            var item = new Button { Content = led.Index.ToString(), MinWidth = 34, Padding = new(2), Margin = new(2), CornerRadius = new(16) };
            item.Click += (_, _) => focus(led.Index);
            var label = $"{led.Id} · ({led.X}, {led.Y}) · zone {led.Zone} · #{led.Index}";
            AutomationProperties.SetName(item, label);
            ToolTipService.SetToolTip(item, label);
            Grid.SetRow(item, led.Y);
            Grid.SetColumn(item, led.X);
            grid.Children.Add(item);
        }
        return grid;
    }
}
