#if DEBUG
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using OpenSynapse.App.Views;

namespace OpenSynapse.App;

public partial class App
{
    private bool TryLaunchDynamicSensitivityQa()
    {
        if (Environment.GetEnvironmentVariable("OPENSSYNAPSE_DYNAMIC_SENSITIVITY_QA") != "1") return false;
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("OPENSSYNAPSE_UI_TEST_INSTANCE")))
            throw new InvalidOperationException("Dynamic sensitivity QA requires an isolated instance.");
        var content = new ContentControl();
        _settingAutoApplyQaWindow = new Window
        {
            Title = "OpenSynapse Dynamic Sensitivity QA",
            Content = new ScrollViewer { Content = content, Background = (Brush)Resources["CanvasBrush"] },
        };
        _settingAutoApplyQaWindow.AppWindow.Resize(new global::Windows.Graphics.SizeInt32(920, 680));
        _settingAutoApplyQaWindow.Activate();
        _ = LoadAsync();
        return true;

        async Task LoadAsync()
        {
            try { content.Content = await DevicesPage.CreateDynamicSensitivityQaAsync(); }
            catch (Exception error) { content.Content = new TextBlock { Text = "FAIL " + error, TextWrapping = TextWrapping.Wrap }; }
        }
    }
}
#endif
