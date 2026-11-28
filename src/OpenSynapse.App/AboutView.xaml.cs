using Microsoft.UI.Xaml.Controls;
using System.Reflection;

namespace OpenSynapse.App;

public sealed partial class AboutView : UserControl
{
    public AboutView()
    {
        InitializeComponent();
        Loaded += (_, _) => RefreshLocalization();
    }

    internal void RefreshLocalization()
    {
        Localized.RefreshTree(RootLayout);
        var version = Assembly.GetExecutingAssembly()
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
            ?? Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "--";
        VersionText.Text = AppStrings.FormatText("AboutVersion", version);
    }
}
