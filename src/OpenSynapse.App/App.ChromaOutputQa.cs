#if DEBUG
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using OpenSynapse.App.Views;

namespace OpenSynapse.App;

public partial class App
{
    private bool TryLaunchChromaOutputQa()
    {
        if (Environment.GetEnvironmentVariable("OPENSSYNAPSE_CHROMA_OUTPUT_QA") != "1") return false;
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("OPENSSYNAPSE_UI_TEST_INSTANCE")))
            throw new InvalidOperationException("Chroma QA requires an isolated instance.");
        _settingAutoApplyQaWindow = new Window { Title = "OpenSynapse Chroma Output QA", Content = new ScrollViewer
        {
            Content = DevicesPage.CreateChromaOutputPreview(), Background = (Brush)Resources["CanvasBrush"],
        }};
        _settingAutoApplyQaWindow.AppWindow.Resize(new global::Windows.Graphics.SizeInt32(860, 550));
        _settingAutoApplyQaWindow.Activate();
        return true;
    }
}
#endif
