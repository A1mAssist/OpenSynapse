using Microsoft.UI.Xaml.Controls;

namespace OpenSynapse.App.Views.DevicePanels;

public sealed partial class KeyboardGameModePanel : UserControl
{
    internal StackPanel MainEditor => GameMode;
    internal StackPanel OptionsEditor => GameModeOptions;

    public KeyboardGameModePanel() => InitializeComponent();
}
