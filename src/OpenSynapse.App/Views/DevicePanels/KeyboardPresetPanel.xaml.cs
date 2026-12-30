using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using OpenSynapse.App.Controls;
using OpenSynapse.App.ViewModels;

namespace OpenSynapse.App.Views.DevicePanels;

public sealed partial class KeyboardPresetPanel : UserControl
{
    internal SegmentedControl PresetSelector => Selector;
    internal Func<CancellationToken>? GetLifetime { get; set; }

    public KeyboardPresetPanel()
    {
        InitializeComponent();
        AutomationProperties.SetLabeledBy(Selector, Label);
        Selector.SelectionRequested += SelectPreset;
    }

    private async void SelectPreset(object? sender, int index)
    {
        if (DataContext is RazerKeyboardViewModel keyboard && GetLifetime is { } getLifetime)
            await keyboard.SelectPresetProfileAsync(index, getLifetime());
    }
}
