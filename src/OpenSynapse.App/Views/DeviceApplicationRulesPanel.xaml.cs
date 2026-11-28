using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using OpenSynapse.App.ViewModels;
namespace OpenSynapse.App.Views;
public sealed partial class DeviceApplicationRulesPanel : UserControl
{
    internal MainWindow? Host { get; set; }
    public DeviceApplicationRulesPanel() => InitializeComponent();
    internal void BindDeviceRules() => RulesList.ItemsSource = ((DeviceApplicationRulesWorkspace)DataContext).DeviceRules;
    private void ManageRulesClick(object sender, RoutedEventArgs e) => Host?.RequestProfileRulesNavigation();
}
