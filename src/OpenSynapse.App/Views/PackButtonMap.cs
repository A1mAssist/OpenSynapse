using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using OpenSynapse.App.ViewModels;
using OpenSynapse.Core.DevicePacks;

namespace OpenSynapse.App.Views;

public sealed class PackButtonMap : UserControl
{
    private readonly ComboBox _views = new();
    private readonly MappingDeviceDiagram _diagram = new();
    private readonly TextBlock _detail = new() { TextWrapping = TextWrapping.Wrap };
    private DevicePack? _pack;

    public PackButtonMap()
    {
        Visibility = Visibility.Collapsed;
        Content = new Border
        {
            Style = (Style)Application.Current.Resources["CardStyle"], Padding = new(16),
            Child = new StackPanel { Spacing = 8, Children = { _views, _diagram, _detail } },
        };
        DataContextChanged += (_, e) => Show((e.NewValue as PackMouseViewModel)?.Editor.Pack ?? e.NewValue as DevicePack);
        _views.SelectionChanged += (_, _) => SelectView();
        _diagram.HotspotSelected += id => SelectButton(id);
        AutomationProperties.SetLiveSetting(_detail, Microsoft.UI.Xaml.Automation.Peers.AutomationLiveSetting.Polite);
    }

    private void Show(DevicePack? pack)
    {
        _pack = null;
        _views.Items.Clear();
        _diagram.SelectedId = null;
        _diagram.Hotspots = null;
        _diagram.DeviceImage = null;
        Visibility = pack?.Views.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (Visibility == Visibility.Collapsed) return;
        _pack = pack;
        var title = AppStrings.Text("RazerMappingTitle");
        AutomationProperties.SetName(_views, title);
        foreach (var view in pack!.Views) _views.Items.Add(AppStrings.Text(view.View switch
        {
            "top" => "RazerMappingViewTop", "left" => "RazerHidZoneLeftSide", _ => "RazerHidZoneRightSide",
        }));
        _views.SelectedIndex = 0;
    }

    private PackView? Current => _pack is not null && _views.SelectedIndex >= 0 ? _pack.Views[_views.SelectedIndex] : null;
    private string Label(PackButton button) => _pack!.Presentation.Translate(AppLanguageSettings.Effective, "label." + button.Id, button.Label);
    private void SelectView()
    {
        if (Current is not { } view) return;
        var scale = Math.Min(360d / view.Width, 320d / view.Height);
        _diagram.SourceWidth = view.Width * scale;
        _diagram.SourceHeight = view.Height * scale;
        _diagram.DeviceImage = PackMouseViewModel.Image(_pack!, view.View, 640) ??
            (view.View == "top" ? PackMouseViewModel.Image(_pack!, "deviceImage", 640) : null);
        _diagram.Hotspots = view.Buttons.Select(button => new MappingDiagramHotspot(button.Id, Label(button),
            button.X * scale, button.Y * scale, button.Width * scale, button.Height * scale,
            button.Reserved ? AppStrings.Text("PackReservedButton") : null)).ToArray();
        SelectButton(view.Buttons.FirstOrDefault(b => b.Id == _diagram.SelectedId)?.Id ?? view.Buttons[0].Id);
    }

    private void SelectButton(string id)
    {
        if (Current?.Buttons.FirstOrDefault(b => b.Id == id) is not { } button) return;
        _diagram.SelectedId = id;
        _detail.Text = $"{Label(button)} · {id} · " + AppStrings.Text(button.Reserved ? "PackReservedButton" : "PackReadOnly");
    }
}
