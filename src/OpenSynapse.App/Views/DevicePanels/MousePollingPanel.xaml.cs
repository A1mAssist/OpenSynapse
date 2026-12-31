using Microsoft.UI.Xaml.Controls;

namespace OpenSynapse.App.Views.DevicePanels;

public sealed partial class MousePollingPanel : UserControl
{
    public MousePollingPanel() => InitializeComponent();
    internal ComboBox Input => Rate;
}
