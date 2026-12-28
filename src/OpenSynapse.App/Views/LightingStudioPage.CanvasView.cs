using Microsoft.UI.Xaml;

namespace OpenSynapse.App.Views;

public sealed partial class LightingStudioPage
{
    private void FitViewClick(object sender, RoutedEventArgs e)
    {
        // An explicit fit is a fresh start: automatic fitting resumes after it.
        _userAdjustedView = false;
        QueueCanvasFitOnResize();
    }
}
