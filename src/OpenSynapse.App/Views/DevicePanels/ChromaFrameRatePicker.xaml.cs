using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using OpenSynapse.App.ViewModels;

namespace OpenSynapse.App.Views.DevicePanels;

public sealed partial class ChromaFrameRatePicker : UserControl
{
    private SettingAutoApply _apply = null!;
    private RazerHidDeviceViewModel? Device => DataContext as RazerHidDeviceViewModel;

    public ChromaFrameRatePicker() => InitializeComponent();

    internal void Attach(SettingApplyQueue queue, Func<CancellationToken> lifetime) =>
        _apply = SettingAutoApply.Attach(HidChromaFrameRateAutoApply, queue,
            () => Device?.KeyboardAutoApplyContext, () => Device?.PrepareChromaFrameRateAutoApply(lifetime()));

    private void ChromaFrameRatePresetsClick(object sender, RoutedEventArgs args)
    {
        if (Device is not { } device) return;
        var menu = new MenuFlyout();
        foreach (var fps in new[] { 10, 15, 20, 25, 30, 40, 50, 60 })
        {
            var item = new RadioMenuFlyoutItem { Text = $"{fps} FPS", IsChecked = device.ChromaFrameRateLimit == fps };
            item.Click += (_, _) =>
            {
                if (!ChromaFrameRateInput.IsEnabled || Device != device) return;
                ChromaFrameRateInput.Value = fps;
                _apply.CommitEdit();
            };
            menu.Items.Add(item);
        }
        menu.ShowAt(ChromaFrameRateInput);
    }
}
