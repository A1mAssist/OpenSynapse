using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace OpenSynapse.App.Views;

/// <summary>Project the existing JSON tree into small, keyboard-editable field groups.</summary>
internal static class PackAuthorForm
{
    public static Dictionary<string, JsonObject> Sections(JsonObject root)
    {
        var sections = new Dictionary<string, JsonObject>();
        void Visit(JsonNode node, string path)
        {
            if (node is JsonObject obj)
            {
                if (obj.Any(pair => IsField(pair.Value))) sections.Add(path.Length == 0 ? "/" : path, obj);
                foreach (var (key, value) in obj)
                    if (value is not null && !IsField(value)) Visit(value, path.Length == 0 ? key : path + "." + key);
            }
            if (node is JsonArray array)
                for (int i = 0; i < array.Count; i++) Visit(array[i]!, $"{path}[{i}]");
        }
        Visit(root, "");
        return sections;
    }

    private static bool IsField(JsonNode? node) => node is JsonValue || node is JsonArray array && array.All(IsField);

    public static void Render(StackPanel host, JsonObject section, Action changed)
    {
        void Field(string label, JsonNode node, Action<JsonNode> set)
        {
            if (node is JsonArray array)
            {
                for (int i = 0; i < array.Count; i++)
                {
                    int index = i;
                    Field($"{label}[{index}]", array[index]!, value => array[index] = value);
                }
                return;
            }

            Control input;
            if (node.GetValueKind() is JsonValueKind.True or JsonValueKind.False)
            {
                var toggle = new ToggleSwitch { IsOn = node.GetValue<bool>(), OnContent = "", OffContent = "", MinWidth = 44 };
                toggle.Toggled += (_, _) => { set(toggle.IsOn); changed(); };
                input = toggle;
            }
            else
            {
                var number = node.GetValueKind() == JsonValueKind.Number;
                var text = number && node.GetValue<int>() == -1 ? "" : node.ToString();
                var box = new TextBox { Text = text, MaxLength = number ? 10 : Math.Max(text.Length, 1040), IsSpellCheckEnabled = false };
                if (number) box.BeforeTextChanging += (sender, args) => args.Cancel = args.NewText.Length != 0 &&
                    !int.TryParse(args.NewText, NumberStyles.None, CultureInfo.InvariantCulture, out _);
                box.TextChanging += (_, _) =>
                {
                    if (text == box.Text) return;
                    text = box.Text;
                    // Empty integer fields must fail validation, never silently turn into zero.
                    if (number) set(text.Length == 0 ? -1 : int.Parse(text, CultureInfo.InvariantCulture));
                    else set(text);
                    changed();
                };
                input = box;
            }
            AutomationProperties.SetName(input, label);
            AutomationProperties.SetAutomationId(input, "PackField." + label);
            var grid = new Grid { ColumnSpacing = 12 };
            grid.ColumnDefinitions.Add(new() { Width = new GridLength(2, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new() { Width = new GridLength(3, GridUnitType.Star) });
            grid.Children.Add(new TextBlock { Text = label, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center });
            Grid.SetColumn(input, 1);
            grid.Children.Add(input);
            host.Children.Add(grid);
        }
        foreach (var (name, value) in section)
            if (IsField(value)) Field(name, value!, edited => section[name] = edited);
        if (section.Parent is JsonArray { Parent: JsonObject view } buttons && view["buttons"] == buttons && !section.ContainsKey("reserved"))
            Field("reserved", false, edited => section["reserved"] = edited);
    }
}
